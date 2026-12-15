using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorSurfaceIntersectionWindow
    {
        internal Action<Bounds> FrameMotionSurface;
        static AuthorSurfaceIntersectionWindow motionOwner;
        AuthorSurfaceMotion motion;
        sealed class FitColliderContext
        {
            internal GameObject Source;
            internal Hash128 SourceHash;
            internal AuthorGarmentFitBuild.FitReport Report;
            internal Transform Outfit;
            internal SkinnedMeshRenderer Cloth, Body;
        }
        sealed class ColliderTrial
        {
            internal AuthorFitContactCollider Plan;
            internal long[] Original, WholeGarment, WithinGarment;
            internal (long Self, long[] Neighbors)?[] Nearby;
            internal string[] NearbyLabels;
            internal bool CaptureOriginal;
            internal int MovedJoints;
            internal GameObject Saved;
        }
        FitColliderContext fitColliderContext;
        ColliderTrial colliderTrial;
        Transform motionChain, accessoryRoot, optionsForChain;
        Transform[] accessoryOptions = Array.Empty<Transform>();
        string[] accessoryLabels = Array.Empty<string>();
        AuthorSurfaceIntersection.ContactSet contactSet;
        static readonly string[] ContactLabels = { "全部", "附件范围外", "附件内部及连接面" };
        int groupFirst, groupWorst, crossedFrames, aboveBeforeMotion;
        bool showingBeforeMotion;
        bool checkVisibleLayers, showVisibleLayerResults;
        SkinnedMeshRenderer chainRenderer;
        Mesh chainMesh;
        Transform[] chainChoices = Array.Empty<Transform>();
        string[] chainLabels = { "完整部件" };
        string[] frameLabels;
        int chosenFrame, sampleShape = -1, viewWeight = -1, peakWeight, peakFrame;
        long peakShapePairs;
        SkinnedMeshRenderer shapeOwner;
        Mesh choiceMesh;
        internal AuthorShapeLinks ShapeLinks;
        bool followBindings = true;
        AuthorShapeLinks lastLinks;
        SkinnedMeshRenderer lastOwner;
        int lastShape = -1;
        string linkHint, linkProblem;
        string[] shapeChoices = Array.Empty<string>(), weightLabels;

        internal static void PreviewChanging(GameObject root)
        {
            if (root && motionOwner && motionOwner.previewRoot == root)
                motionOwner.StopMotion("构建预览已改变。可在新穿搭或姿势下重新检查。");
        }

        void DisposeMotion()
        {
            EndContactArea();
            var previous = motion;
            motion = null; frameLabels = null;
            showingBeforeMotion = false;
            colliderTrial = null;
            if (motionOwner == this) motionOwner = null;
            previous?.Dispose();
        }

        void StopMotion(string status)
        {
            Clear();
            message = status;
            Repaint();
        }

        internal void BeginMotion(Renderer a, int slotA, Renderer b, int slotB, Transform chain)
            => CaptureMotion(a, slotA, b, slotB, chain, null);

        void CaptureMotion(Renderer a, int slotA, Renderer b, int slotB, Transform chain, ColliderTrial trial)
        {
            Clear();
            first = a; firstSlot = slotA; second = b; secondSlot = slotB; motionChain = chain;
            try
            {
                if (!previewRoot || previewParts == null || !previewParts.Contains(a) || !previewParts.Contains(b) || !a || !b)
                    throw new InvalidOperationException("从构建预览选择需要检查的两层网格。");
                if (!a.enabled || !b.enabled || a.forceRenderingOff || b.forceRenderingOff ||
                    !a.gameObject.activeInHierarchy || !b.gameObject.activeInHierarchy)
                    throw new InvalidOperationException("所选部件当前未显示，请先穿上目标衣装。");
                if (!chain && a == b && (slotA < 0 || slotB < 0 || slotA == slotB))
                    throw new InvalidOperationException("同一网格请选两个不同的材质槽，或在第一层选一条蒙皮骨链。");
                leftPose = new PoseStamp(a); rightPose = new PoseStamp(b);
                bool selectedLayer = shapeOwner && (shapeOwner == a || shapeOwner == b);
                int shape = selectedLayer && choiceMesh == shapeOwner.sharedMesh ? sampleShape : -1;
                Action<GameObject> configure = trial == null || trial.CaptureOriginal ? null : (Action<GameObject>)trial.Plan.Apply;
                var garmentDriver = trial == null ? null : trial.Plan.Driver(previewRoot);
                motion = new AuthorSurfaceMotion(previewRoot, a, slotA, b, slotB, chain, accessoryRoot, shape,
                    followBindings ? ShapeLinks : null, configure, FitColliderTarget(a, slotA, b, slotB), garmentDriver,
                    shapeOnSecondLayer: shapeOwner == b);
                if (trial == null) motion.CheckBeforeMotion();
                if (trial?.Plan.CheckNearbyLayers == true || (trial == null && checkVisibleLayers && motion.Weights.Length == 0))
                    motion.CheckNearbyLayers();
                colliderTrial = trial;
                viewWeight = motion.OriginalWeightIndex;
                contactSet = AuthorSurfaceIntersection.ContactSet.All;
                motionOwner = this;
                capturedAt = DateTime.Now.ToString("HH:mm:ss");
                chosenFrame = 0;
            }
            catch (Exception ex) { StopMotion(ex.GetBaseException().Message); }
            Repaint();
        }

        bool MotionCurrent() => motion != null && previewRoot && leftPose != null && rightPose != null &&
            leftPose.Current() && rightPose.Current() && motion.Current();

        internal void BindFitCollider(GameObject source, AuthorGarmentFitBuild.FitReport report, Transform outfit,
            SkinnedMeshRenderer cloth, SkinnedMeshRenderer body, Hash128 sourceHash)
        {
            if (!previewRoot || !cloth.transform.IsChildOf(previewRoot.transform)) return;
            fitColliderContext = new FitColliderContext { Source = source, Report = report, Outfit = outfit, Cloth = cloth, Body = body,
                SourceHash = sourceHash };
        }

        internal void ClearFitCollider(GameObject root)
        {
            if (previewRoot == root) fitColliderContext = null;
        }

        bool FitColliderTarget(Renderer a, int slotA, Renderer b, int slotB) =>
            fitColliderContext != null && fitColliderContext.Source && fitColliderContext.Outfit &&
            a == fitColliderContext.Cloth && b == fitColliderContext.Body && slotA == -1 && slotB == -1;

        bool CanReviewCollider => FitColliderTarget(first, firstSlot, second, secondSlot) &&
            motion?.Complete == true && motion.Weights.Length == 0;

        long[] MotionCounts() => motion.Frames.Select(f => f.Result.CrossingPairs).ToArray();

        long[] WholeMotionCounts() => motion.Frames.Select(f => f.WholeGarmentPairs).ToArray();

        long[] WithinGarmentCounts() => motion.Frames.Select(f => f.WithinGarmentPairs).ToArray();

        bool ColliderBodyImproved => colliderTrial != null && !colliderTrial.CaptureOriginal &&
            AuthorFitContactCollider.Improved(colliderTrial.Original, MotionCounts(),
                colliderTrial.MovedJoints, motion.FirstEvidence.MovedJoints) &&
            AuthorFitContactCollider.Preserves(colliderTrial.WholeGarment, WholeMotionCounts());

        bool ColliderImproved => ColliderBodyImproved &&
            AuthorFitContactCollider.Preserves(colliderTrial.WithinGarment, WithinGarmentCounts()) &&
            NearbyRegression().detail == null;

        (int frame, string detail) NearbyRegression()
        {
            if (colliderTrial?.Plan.CheckNearbyLayers != true) return (-1, null);
            if (colliderTrial.NearbyLabels == null || !colliderTrial.NearbyLabels.SequenceEqual(motion.NearbyLabels))
                return (-1, "两次试测的可见邻层不同，请重新试测。");
            for (int i = 0; i < motion.Frames.Count; i++)
            {
                var old = colliderTrial.Nearby[i];
                var current = motion.Frames[i].Nearby;
                if (!old.HasValue || !current.HasValue) return (-1, "逐帧邻层记录不完整，请重新试测。");
                if (current.Value.Self > old.Value.Self)
                    return (i, $"第 {i + 1} 帧整片内部交面 {old.Value.Self} → {current.Value.Self} 对。");
                for (int j = 0; j < current.Value.Neighbors.Length; j++)
                    if (current.Value.Neighbors[j] > old.Value.Neighbors[j])
                        return (i, $"第 {i + 1} 帧与 {motion.NearbyLabels[j]} 的交面 {old.Value.Neighbors[j]} → {current.Value.Neighbors[j]} 对。");
            }
            return (-1, null);
        }

        internal void BeginFitColliderTrial()
        {
            if (!CanReviewCollider || colliderTrial != null || !MotionCurrent() || crossedFrames == 0)
                throw new InvalidOperationException("请先从报告完成衣片或衣装骨链对身体的动骨复核。");
            if (!ShowMotionFrame(groupWorst)) return;
            ColliderTrial trial;
            var scope = motionChain;
            try
            {
                var context = fitColliderContext;
                var plan = AuthorFitContactCollider.Propose(previewRoot, context.Source, context.Outfit, context.Cloth, context.Body,
                    motion.Frames[groupWorst].Result, motion.Frames.Select(f => f.Result), scope, motion.ParentSource);
                trial = new ColliderTrial { Plan = plan, CaptureOriginal = true };
            }
            finally { LeaveMotionFrame(); }
            if (motion != null) CaptureMotion(first, firstSlot, second, secondSlot, scope, trial);
        }

        internal GameObject SaveFitColliderTrial()
            => SaveCollider(draft: false);

        internal GameObject SaveFitColliderDraft()
            => SaveCollider(draft: true);

        GameObject SaveCollider(bool draft)
        {
            if (!CanReviewCollider || !MotionCurrent() || (draft ? !ColliderBodyImproved : !ColliderImproved))
                throw new InvalidOperationException("贴体胶囊未通过本组逐帧对照，原候选可以继续使用。");
            var context = fitColliderContext;
            if (AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(context.Source)) != context.SourceHash)
                throw new InvalidOperationException("候选或依赖已改变，请从报告重新试测。");
            string summary = ColliderComparison;
            if (draft)
                summary += "。待调整 " + (NearbyRegression().detail ?? ColliderRefusal(FirstWithinGarmentRegression()));
            return colliderTrial.Saved ? colliderTrial.Saved :
                (colliderTrial.Saved = colliderTrial.Plan.SaveVariant(context.Source, context.Report, summary, draft));
        }

        string ColliderComparison
        {
            get
            {
                var summary = $"36 帧峰值 {colliderTrial.Original.Max()} → {motion.Frames.Max(f => f.Result.CrossingPairs)} 对";
                if (motionChain)
                    summary += $"，整片峰值 {colliderTrial.WholeGarment.Max()} → {motion.Frames.Max(f => f.WholeGarmentPairs)} 对";
                return summary + (colliderTrial.Nearby != null && colliderTrial.Nearby.All(v => v.HasValue) && motion.Frames.All(f => f.Nearby.HasValue)
                    ? $"，整片内部峰值 {colliderTrial.Nearby.Max(v => v.Value.Self)} → {motion.Frames.Max(f => f.Nearby.Value.Self)} 对"
                    : $"，同片骨链与邻面峰值 {colliderTrial.WithinGarment.Max()} → {motion.Frames.Max(f => f.WithinGarmentPairs)} 对");
            }
        }

        void DrawFitCollider()
        {
            if (!CanReviewCollider) return;
            try
            {
                if (colliderTrial == null)
                {
                    if (crossedFrames > 0 && motion.FirstEvidence.MovedJoints > 0 &&
                        GUILayout.Button("试测衣装专属碰撞体")) BeginFitColliderTrial();
                    return;
                }
                EditorGUILayout.LabelField(colliderTrial.Plan.Description, EditorStyles.wordWrappedLabel);
                EditorGUILayout.LabelField(ColliderComparison);
                if (ColliderImproved)
                {
                    if (GUILayout.Button("另存碰撞体候选")) EditorGUIUtility.PingObject(SaveFitColliderTrial());
                }
                else
                {
                    int frame = FirstWithinGarmentRegression();
                    var nearby = NearbyRegression();
                    EditorGUILayout.HelpBox(nearby.detail ?? ColliderRefusal(frame), MessageType.Info);
                    if (nearby.frame >= 0 && GUILayout.Button($"查看修正后的第 {nearby.frame + 1} 帧"))
                        ShowMotionFrame(nearby.frame);
                    else if (frame >= 0 && GUILayout.Button($"在原预览定位第 {frame + 1} 帧"))
                        ShowColliderFailureFrame(frame);
                    if (ColliderBodyImproved && GUILayout.Button("另存待调整碰撞体候选"))
                        EditorGUIUtility.PingObject(SaveFitColliderDraft());
                }
            }
            catch (InvalidOperationException ex) { message = ex.Message; }
        }

        int FirstWithinGarmentRegression()
        {
            for (int i = 0; i < motion.Frames.Count; i++)
                if (motion.Frames[i].WithinGarmentPairs > colliderTrial.WithinGarment[i]) return i;
            return -1;
        }

        string ColliderRefusal(int frame) => frame >= 0
            ? $"第 {frame + 1} 帧衣片内部交面 {colliderTrial.WithinGarment[frame]} → {motion.Frames[frame].WithinGarmentPairs} 对。可继续查看原候选并手动调整。"
            : "骨链与整片对身体的交面须逐帧通过对照，并保持随动。可继续查看原候选并手动调整。";

        internal bool ShowColliderFailureFrame(int frame)
        {
            if (colliderTrial == null || colliderTrial.CaptureOriginal || !motion.Complete ||
                frame < 0 || frame >= motion.Frames.Count) return false;
            var contact = motion.Frames[frame].WithinGarment;
            if (contact == null || contact.Samples.Count == 0 || !ShowMotionFrame(frame)) return false;
            focusPreview?.Invoke(contact.Samples[0]);
            return true;
        }

        void UpdateMotion()
        {
            if (motion.Complete && EditorApplication.timeSinceStartup < nextPoseCheck) return;
            if (!MotionCurrent()) { StopMotion("部件、形态或姿势已改变，旧动作位置已清除。可重新检查。"); return; }
            if (motion.Complete) { nextPoseCheck = EditorApplication.timeSinceStartup + .25; return; }
            try
            {
                int completed = motion.CompletedSamples;
                motion.Tick();
                if (motion.Complete)
                {
                    if (colliderTrial?.CaptureOriginal == true)
                    {
                        var trial = colliderTrial;
                        trial.Original = MotionCounts();
                        trial.WholeGarment = WholeMotionCounts();
                        trial.WithinGarment = WithinGarmentCounts();
                        if (trial.Plan.CheckNearbyLayers)
                        {
                            trial.Nearby = motion.Frames.Select(frame => frame.Nearby).ToArray();
                            trial.NearbyLabels = motion.NearbyLabels;
                        }
                        trial.MovedJoints = motion.FirstEvidence.MovedJoints;
                        trial.CaptureOriginal = false;
                        CaptureMotion(first, firstSlot, second, secondSlot, motionChain, trial);
                        return;
                    }
                    RebuildWeights();
                    RebuildFrameList();
                }
                if (completed != motion.CompletedSamples || motion.Warmed < AuthorSurfaceMotion.WarmupSteps) Repaint();
            }
            catch (Exception ex) { StopMotion("本次动作检查已结束：" + ex.GetBaseException().Message); }
        }

        internal bool ShowMotionFrame(int frame)
        {
            if (!MotionCurrent()) { if (motion != null) StopMotion("动作取样已过期，请重新检查。"); return false; }
            if (!motion.ShowAtWeight(frame, viewWeight)) return false;
            chosenFrame = frame;
            showingBeforeMotion = false;
            SetMotionResult(motion.Frames[frame].At(viewWeight).For(contactSet));
            return true;
        }

        internal bool ShowBeforeMotion()
        {
            if (!MotionCurrent()) { if (motion != null) StopMotion("动作取样已过期，请重新检查。"); return false; }
            if (!motion.ShowBeforeMotion(viewWeight)) return false;
            showingBeforeMotion = true;
            SetMotionResult(motion.BeforeMotionAt(viewWeight).For(contactSet));
            return true;
        }

        void SetMotionResult(AuthorSurfaceIntersection.Result sampled)
        {
            result = sampled;
            index = 0;
            leftPose = new PoseStamp(first); rightPose = new PoseStamp(second);
            focusPreview?.Invoke(null);
            if (result.Samples.Count > 0) FocusSample(0);
            else FrameMotionSurface?.Invoke(result.FirstWorldBounds);
            RefreshContactArea();
            Repaint();
        }

        void LeaveMotionFrame()
        {
            if (!MotionCurrent()) { StopMotion("动作取样已过期，请重新检查。"); return; }
            motion.RestoreReplay();
            showingBeforeMotion = false;
            leftPose = new PoseStamp(first); rightPose = new PoseStamp(second);
            result = null;
            focusPreview?.Invoke(null);
            RefreshContactArea();
            Repaint();
        }

        void RebuildFrameList()
        {
            var frames = motion.Frames;
            groupFirst = -1; groupWorst = 0; crossedFrames = 0; aboveBeforeMotion = 0;
            var before = motion.BeforeMotionAt(viewWeight)?.For(contactSet);
            long peak = -1;
            frameLabels = new string[frames.Count];
            for (int i = 0; i < frames.Count; i++)
            {
                long count = frames[i].At(viewWeight).For(contactSet).CrossingPairs;
                frameLabels[i] = "第 " + (i + 1) + " 帧 · " + count + " 对";
                if (count > 0) { if (groupFirst < 0) groupFirst = i; crossedFrames++; }
                if (before != null && count > before.CrossingPairs) aboveBeforeMotion++;
                if (count > peak) { peak = count; groupWorst = i; }
            }
            chosenFrame = motion.Displayed >= 0 ? motion.Displayed : groupWorst;
        }

        internal void SelectContactSet(AuthorSurfaceIntersection.ContactSet set)
        {
            if (!MotionCurrent() || !motion.Complete || motion.Frames[0].Result.For(set) == null || contactSet == set) return;
            contactSet = set;
            RebuildWeights(); RebuildFrameList();
            if (showingBeforeMotion) ShowBeforeMotion();
            else if (motion.Displayed >= 0) ShowMotionFrame(motion.Displayed);
            Repaint();
        }

        void PickShape()
        {
            var left = first as SkinnedMeshRenderer;
            var right = second as SkinnedMeshRenderer;
            bool leftHasShapes = left && left.sharedMesh && left.sharedMesh.blendShapeCount > 0;
            bool rightHasShapes = right && right.sharedMesh && right.sharedMesh.blendShapeCount > 0;
            var skin = leftHasShapes ? left : rightHasShapes ? right : null;
            if (leftHasShapes && rightHasShapes && left != right)
            {
                int layer = EditorGUILayout.Popup("形态所在部件", shapeOwner == right ? 1 : 0,
                    new[] { "第一层 · " + left.name, "第二层 · " + right.name });
                skin = layer == 0 ? left : right;
            }
            var mesh = skin ? skin.sharedMesh : null;
            if (skin != shapeOwner || mesh != choiceMesh)
            {
                shapeOwner = skin; choiceMesh = mesh; sampleShape = -1;
                shapeChoices = mesh ? new[] { "保持当前形态" }.Concat(
                    Enumerable.Range(0, mesh.blendShapeCount).Select(mesh.GetBlendShapeName)).ToArray() : Array.Empty<string>();
            }
            if (shapeChoices.Length <= 1) return;
            sampleShape = EditorGUILayout.Popup(skin == first ? "第一层形态复核" : "第二层形态复核", sampleShape + 1, shapeChoices) - 1;
            if (sampleShape < 0) return;
            if (skin != lastOwner || ShapeLinks != lastLinks || sampleShape != lastShape)
            {
                lastOwner = skin; lastLinks = ShapeLinks; lastShape = sampleShape;
                linkProblem = null; linkHint = null;
                var matches = ShapeLinks?.Resolve(skin, sampleShape, out linkProblem);
                if (matches != null && matches.Length != 0)
                    linkHint = string.Join("、", matches.Select(r => r.TargetLabel + " / " + r.TargetKey));
                followBindings = true;
            }
            if (linkHint != null || linkProblem != null)
            {
                followBindings = EditorGUILayout.ToggleLeft("跟随 MA 已绑定衣片", followBindings);
                if (followBindings && linkProblem != null) EditorGUILayout.HelpBox(linkProblem, MessageType.Warning);
                else if (followBindings) EditorGUILayout.LabelField("随动衣片 · " + linkHint, EditorStyles.wordWrappedMiniLabel);
            }
            if (!followBindings || (linkHint == null && linkProblem == null))
                EditorGUILayout.LabelField("在同一组动骨姿势上切换所选形态，其他形态保持当前值。", EditorStyles.wordWrappedMiniLabel);
        }

        void RebuildWeights()
        {
            weightLabels = new string[motion.Weights.Length];
            peakShapePairs = -1;
            for (int w = 0; w < weightLabels.Length; w++)
            {
                int crossed = 0;
                long worst = 0;
                for (int f = 0; f < motion.Frames.Count; f++)
                {
                    long count = motion.Frames[f].At(w).For(contactSet).CrossingPairs;
                    if (count > 0) crossed++;
                    worst = Math.Max(worst, count);
                    if (count > peakShapePairs) { peakShapePairs = count; peakWeight = w; peakFrame = f; }
                }
                string weight = motion.Weights[w].ToString("G9");
                if (w == motion.OriginalWeightIndex) weight += "（当前穿搭）";
                weightLabels[w] = weight + " · " + crossed + " 帧相交 · 峰值 " + worst + " 对";
            }
        }

        internal void SelectWeight(int value)
        {
            if (!MotionCurrent() || !motion.Complete || value < 0 || value >= motion.Weights.Length || value == viewWeight) return;
            viewWeight = value;
            RebuildFrameList();
            if (showingBeforeMotion) ShowBeforeMotion();
            else if (motion.Displayed >= 0) ShowMotionFrame(motion.Displayed);
            else RefreshContactArea();
            Repaint();
        }

        void DrawWeights()
        {
            if (motion.Weights.Length == 0) return;
            EditorGUILayout.LabelField((motion.ShapeOnSecondLayer ? "第二层形态 · " : "第一层形态 · ") +
                motion.ShapeName, EditorStyles.boldLabel);
            if (!string.IsNullOrEmpty(motion.LinkedNames))
                EditorGUILayout.LabelField("随动衣片 · " + motion.LinkedNames, EditorStyles.wordWrappedMiniLabel);
            int next = EditorGUILayout.Popup("查看形态值", viewWeight, weightLabels);
            if (next != viewWeight) SelectWeight(next);
            if (motion != null && peakShapePairs > 0 && GUILayout.Button("定位各档中最多的交线 · 值 " +
                motion.Weights[peakWeight].ToString("G9") + "，第 " + (peakFrame + 1) + " 帧"))
            {
                viewWeight = peakWeight;
                RebuildFrameList();
                ShowMotionFrame(peakFrame);
            }
        }

        void PickAccessoryRoot()
        {
            bool canGroup = motionChain && first == second && (firstSlot == secondSlot || firstSlot < 0 || secondSlot < 0);
            if (!canGroup) { optionsForChain = null; accessoryRoot = null; return; }
            var current = motionChain;
            if (current != optionsForChain)
            {
                optionsForChain = current; accessoryRoot = null;
                var options = new List<Transform>();
                for (var t = current ? current.parent : null; t && t != previewRoot.transform; t = t.parent) options.Add(t);
                accessoryOptions = options.ToArray();
                accessoryLabels = new[] { "不分组" }.Concat(options.Select(t => AnimationUtility.CalculateTransformPath(t, previewRoot.transform))).ToArray();
            }
            if (accessoryOptions.Length == 0) return;
            int previous = Array.IndexOf(accessoryOptions, accessoryRoot) + 1;
            int selected = EditorGUILayout.Popup("附件共同根（可选）", previous, accessoryLabels);
            if (selected != previous) accessoryRoot = selected == 0 ? null : accessoryOptions[selected - 1];
        }

        void PickMotionChain()
        {
            var skin = first as SkinnedMeshRenderer;
            if (skin != chainRenderer || (skin && skin.sharedMesh != chainMesh))
            {
                motionChain = null; chainRenderer = skin; chainMesh = skin ? skin.sharedMesh : null;
                var choices = new HashSet<Transform>();
                if (skin && chainMesh)
                    foreach (var bone in AuthorSurfaceIntersection.WeightedBones(skin))
                        for (var t = bone; t && t != previewRoot.transform && t.IsChildOf(previewRoot.transform); t = t.parent)
                            if (!choices.Add(t)) break;
                chainChoices = choices.OrderBy(t => AnimationUtility.CalculateTransformPath(t, previewRoot.transform), StringComparer.Ordinal).ToArray();
                chainLabels = new[] { "完整部件" }.Concat(chainChoices.Select(t => AnimationUtility.CalculateTransformPath(t, previewRoot.transform))).ToArray();
            }
            if (chainChoices.Length == 0) return;
            int old = Array.IndexOf(chainChoices, motionChain) + 1;
            int next = EditorGUILayout.Popup("第一层运动范围", old, chainLabels);
            if (next != old)
            {
                Clear();
                motionChain = next == 0 ? null : chainChoices[next - 1];
            }
            if (motionChain) EditorGUILayout.LabelField("第一层只查三点各有过半权重受该骨链驱动的面。同网格重叠槽的第二层只查三点均不受该链驱动的面，混权连接处略过。", EditorStyles.wordWrappedMiniLabel);
        }

        void DrawMotion()
        {
            if (previewParts == null || !previewRoot) return;
            if (motion == null)
            {
                PickShape();
                PickMotionChain();
                PickAccessoryRoot();
                if (sampleShape < 0)
                    checkVisibleLayers = EditorGUILayout.ToggleLeft("同时检查整片内部与其他可见层", checkVisibleLayers);
                using (new EditorGUI.DisabledScope(!first || !second))
                    if (GUILayout.Button("检查 36 帧动骨摆动")) BeginMotion(first, firstSlot, second, secondSlot, motionChain);
                return;
            }
            if (!motion.Complete)
            {
                string status = motion.CheckingBeforeMotion ? "正在检查摆动前的同姿势交面" :
                    motion.Warmed < AuthorSurfaceMotion.WarmupSteps ? "动骨预热 " + motion.Warmed + " / " + AuthorSurfaceMotion.WarmupSteps :
                        "动作取样 " + motion.Frames.Count + " / " + AuthorSurfaceMotion.FrameCount;
                if (motion.Weights.Length > 0 && motion.Warmed >= AuthorSurfaceMotion.WarmupSteps)
                    status += " · 形态取样 " + motion.CompletedSamples + " / " + (motion.Weights.Length * AuthorSurfaceMotion.FrameCount);
                if (motion.NearbyLabels != null) status += " · 同时复核整片与可见邻层";
                EditorGUILayout.LabelField(status);
                if (GUILayout.Button("取消动作检查")) StopMotion("已取消动作检查，可继续修改。");
                return;
            }
            if (motion.Frames[0].Result.Accessory != null)
            {
                EditorGUILayout.LabelField("附件共同根 · " + accessoryRoot.name, EditorStyles.wordWrappedMiniLabel);
                var set = (AuthorSurfaceIntersection.ContactSet)GUILayout.Toolbar((int)contactSet, ContactLabels);
                if (set != contactSet) SelectContactSet(set);
                if (motion == null) return;
                var faces = motion.Frames[chosenFrame].At(viewWeight).For(contactSet).OpposingFaces;
                EditorGUILayout.LabelField("本帧对照面 " + faces + " · 有附件骨权重的连接面计入附件内部。", EditorStyles.wordWrappedMiniLabel);
                if (faces == 0) EditorGUILayout.HelpBox("这帧所选范围没有可对照的三角面。请检查附件根和材质槽。", MessageType.Info);
            }
            DrawWeights();
            if (motion == null) return;
            EditorGUILayout.LabelField("动骨摆动 · " + motion.Frames.Count + " 帧，" + crossedFrames + " 帧有交线", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("角色共启用 " + motion.RegisteredChains + " 条动骨链。相对角色首帧姿势：", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField("第一层 · " + motion.FirstEvidence.Description, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField((motion.Frames[0].Result.Accessory != null ? "第二层整体 · " : "第二层 · ") + motion.SecondEvidence.Description, EditorStyles.wordWrappedMiniLabel);
            if ((motionChain && motion.FirstEvidence.MovedFrames == 0) ||
                (motion.FirstEvidence.MovedFrames == 0 && motion.SecondEvidence.MovedFrames == 0))
                EditorGUILayout.HelpBox("本次动作没有带动所选范围。请核对目标动骨是否启用、范围是否正确。", MessageType.Warning);
            if (crossedFrames > 0)
                EditorGUILayout.LabelField("首次在第 " + (groupFirst + 1) + " 帧，最多在第 " + (groupWorst + 1) +
                    " 帧（" + motion.Frames[groupWorst].At(viewWeight).For(contactSet).CrossingPairs + " 对）。", EditorStyles.wordWrappedLabel);
            var before = motion.BeforeMotionAt(viewWeight)?.For(contactSet);
            if (before != null)
            {
                EditorGUILayout.LabelField($"摆动前 {before.CrossingPairs} 对，{aboveBeforeMotion} 帧超过摆动前。", EditorStyles.wordWrappedLabel);
                if (GUILayout.Button("在原预览查看摆动前")) ShowBeforeMotion();
                if (motion == null) return;
            }
            DrawVisibleLayerResults();
            if (motion == null) return;
            DrawContactArea();
            chosenFrame = EditorGUILayout.Popup("选择动作帧", chosenFrame, frameLabels);
            if (GUILayout.Button("在原预览查看这一帧")) ShowMotionFrame(chosenFrame);
            if (motion == null) return;
            if (showingBeforeMotion || motion.Displayed >= 0)
            {
                if (FrameMotionSurface != null && result != null && result.Samples.Count > 0 &&
                    GUILayout.Button("查看当前衣片范围")) FrameMotionSurface(result.FirstWorldBounds);
                if (GUILayout.Button("恢复检查前的姿势")) LeaveMotionFrame();
            }
            if (GUILayout.Button("结束动作复查")) StopMotion("已结束动作复查。");
            else DrawFitCollider();
        }

        void DrawVisibleLayerResults()
        {
            if (colliderTrial != null || motion.NearbyLabels == null) return;
            showVisibleLayerResults = EditorGUILayout.Foldout(showVisibleLayerResults,
                $"整片内部与其他可见层 · 已测 {motion.NearbyLabels.Length} 层", true);
            if (!showVisibleLayerResults) return;
            DrawLayerPeak("整片内部", -1);
            if (motion == null) return;
            for (int i = 0; i < motion.NearbyLabels.Length; i++)
            {
                DrawLayerPeak(motion.NearbyLabels[i], i);
                if (motion == null) return;
            }
        }

        void DrawLayerPeak(string label, int layer)
        {
            long peak = 0;
            int worst = 0;
            for (int i = 0; i < motion.Frames.Count; i++)
            {
                var counts = motion.Frames[i].Nearby.Value;
                long intersections = layer < 0 ? counts.Self : counts.Neighbors[layer];
                if (intersections > peak) { peak = intersections; worst = i; }
            }
            if (peak == 0 && layer >= 0) return;
            EditorGUILayout.LabelField($"{label} · 峰值 {peak} 对", EditorStyles.wordWrappedMiniLabel);
            if (peak > 0 && GUILayout.Button($"在原预览查看第 {worst + 1} 帧")) ShowMotionFrame(worst);
        }
    }
}
