using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        AuthorGarmentFitBuild.PartReport reportPart;
        int reportPose;
        LocalPatchTrial localPatch;
        string localPatchMessage;

        void BeginVisibleSkinPatch() => StartVisibleSkinPatch(false);

        void BeginForefootSkinPatch() => StartVisibleSkinPatch(true);

        void StartVisibleSkinPatch(bool forefoot)
        {
            var viewport = new Rect(Vector2.zero, drawnViewport);
            if (mode != 0 || reportGrip != 0 || comparison == null || !preview.ReadyAt(viewport) ||
                (forefoot ? comparison.shoeSides == 0 : comparison.nearSkin <= 0))
                throw new InvalidOperationException("请在完整穿搭中重新比较当前框选的身体遮挡。");
            StartLocalPatch(new PatchView(viewport, comparison.region, preview, comparison.originalRegion, comparison.confirmedPixels,
                forefoot ? comparison.shoeSides : (byte)0));
        }

        sealed class PatchView
        {
            internal readonly Rect Viewport;
            internal readonly RectInt Region;
            internal readonly Color32[] Expected;
            internal readonly IReadOnlyList<bool> ConfirmedPixels;
            internal readonly byte ShoeSides;
            readonly Vector3 pivot;
            readonly float yaw, pitch, distance;

            internal PatchView(Rect viewport, RectInt region, AuthorFootwearCamera camera, Color32[] expected,
                IReadOnlyList<bool> confirmedPixels, byte shoeSides)
            {
                Viewport = viewport;
                Region = region;
                Expected = expected;
                ConfirmedPixels = confirmedPixels;
                ShoeSides = shoeSides;
                pivot = camera.Pivot;
                yaw = camera.Yaw;
                pitch = camera.Pitch;
                distance = camera.Distance;
            }

            internal void SetCamera(AuthorFootwearCamera camera)
            {
                camera.Pivot = pivot;
                camera.Yaw = yaw;
                camera.Pitch = pitch;
                camera.Distance = distance;
                camera.Dirty = true;
            }
        }

        void BeginLocalPatch() => StartLocalPatch(null);

        void StartLocalPatch(PatchView view)
        {
            if (!ReviewingReport || !fitReport.builtMenuVerified || !Shown(reportOpponent))
                throw new InvalidOperationException("请从验过穿脱的报告打开两层当前可见的网格。");
            AuthorGarmentFitBuild.OriginalLayerContact originalLayer = null;
            if (reportOpponent != reportBody)
            {
                if (view?.ShoeSides > 0)
                    throw new InvalidOperationException("闭合鞋头试修需要使用身体作为对照。");
                if (view != null && !(reportOpponent is SkinnedMeshRenderer))
                    throw new InvalidOperationException("框选试修需要可取样的蒙皮部件作为对照。");
                originalLayer = AuthorGarmentFitReportReview.DescribeOriginalLayer(copy.transform, reportOpponent);
                if (string.IsNullOrEmpty(originalLayer.meshId))
                    throw new InvalidOperationException("这个构建网格无法通过原资产确认。请在候选中手动调整。");
            }
            StopLocalPatch(null);
            AuthorSurfaceIntersectionWindow.PreviewChanging(copy);
            localPatch = new LocalPatchTrial(reportCandidate, reportCandidateHash, fitReport, reportPart, reportPose, view, originalLayer);
            Repaint();
        }

        void UpdateLocalPatch()
        {
            if (localPatch == null || localPatch.Finished) return;
            try { localPatch.Advance(); }
            catch (Exception failure) { StopLocalPatch(failure.GetBaseException().Message); }
            Repaint();
        }

        void StopLocalPatch(string message)
        {
            localPatch?.Dispose();
            localPatch = null;
            localPatchMessage = message;
        }

        GameObject SaveLocalPatch()
        {
            if (localPatch?.Ready != true) throw new InvalidOperationException("请先完成局部修形试测。");
            return localPatch.Save();
        }

        internal GameObject TakeOverLocalPatch()
        {
            if (localPatch?.CanTakeOver != true)
                throw new InvalidOperationException("当前没有可接手的局部修形候选。");
            var draft = localPatch.Save(true);
            StopLocalPatch("已另存待手动调整候选。请打开对应报告查看失败帧。");
            return draft;
        }

        void DrawLocalPatch()
        {
            if (localPatch == null)
            {
                bool body = reportOpponent == reportBody;
                bool canSample = !body || !AuthorGarmentFitReportReview.HasPoseCounts(reportPart) || reportPart.builtAfter[reportPose] > 0;
                if (fitReport.builtMenuVerified && Shown(reportOpponent) && canSample &&
                    GUILayout.Button(body ? "试算这处穿模的局部修形" : "试算这两层的局部修形"))
                {
                    try { BeginLocalPatch(); }
                    catch (InvalidOperationException e) { StopLocalPatch(e.Message); }
                }
                if (!string.IsNullOrEmpty(localPatchMessage))
                    EditorGUILayout.LabelField(localPatchMessage, EditorStyles.wordWrappedMiniLabel);
                return;
            }
            EditorGUILayout.LabelField(localPatch.Status, EditorStyles.wordWrappedLabel);
            if (localPatch.Ready)
            {
                try
                {
                    if (GUILayout.Button(localPatch.Saved ? "定位已另存的修形候选" : "另存局部修形候选"))
                        EditorGUIUtility.PingObject(SaveLocalPatch());
                }
                catch (Exception e) { StopLocalPatch(e.GetBaseException().Message); }
            }
            else
            {
                if (localPatch.CanTakeOver && GUILayout.Button("结束试算并另存待调整候选"))
                {
                    try { EditorGUIUtility.PingObject(TakeOverLocalPatch()); }
                    catch (Exception e) { StopLocalPatch(e.GetBaseException().Message); }
                }
                if (localPatch != null && GUILayout.Button("取消局部修形试算"))
                    StopLocalPatch("已取消修形试算。当前穿搭保持原样。");
            }
        }

        sealed class LocalPatchTrial : IDisposable
        {
            readonly GameObject source;
            readonly Hash128 hash;
            readonly AuthorGarmentFitBuild.FitReport report;
            readonly string garmentPath, partPath;
            readonly AuthorFootwearReview worker;
            readonly SkinnedMeshRenderer cloth;
            readonly SkinnedMeshRenderer[] ownedParts;
            readonly Renderer[] layers;
            readonly Renderer[] originalLayers;
            readonly int bodyLayer;
            readonly string comparison;
            readonly float[] weights;
            readonly Mesh original;
            readonly Action<int> pose;
            readonly AuthorFitLocalPatch search;
            readonly int[] motionPoses;
            readonly int anchor;
            readonly Texture2D visibleBuffer;
            readonly Func<long> readAppearance;
            readonly long beforeAppearance;
            readonly bool fittingForefoot;
            AuthorGarmentFitBuild.HandCheck[] winningGrips;
            Mesh patched;
            readonly Bounds initialBounds;
            Bounds bounds;
            readonly AuthorSurfaceMotion[] replays;
            readonly List<FailedMotionFrame> failedFrames = new List<FailedMotionFrame>();
            readonly HashSet<(Renderer Layer, int Motion)> inspectedContactLayers = new HashSet<(Renderer, int)>();
            readonly List<string> contactDriverNotes = new List<string>();
            int motionBuilt, motionSample, failuresAtStart;
            string motionIssue, fxStatus, motionRollbackProgress;
            IEnumerator<(Vector3[] Points, int Restored)> motionRollback;
            IEnumerator fxReview;
            int checkedFxStates, checkedFxMotion;

            sealed class FxShape
            {
                internal float[] Input, Weights;
                internal AuthorFitFxColliderPose.Snapshot Colliders;
            }

            sealed class FailedMotionFrame
            {
                internal int Pose, Sample, State;
                internal AuthorSurfaceIntersection.EditedContactFrame Self;
            }
            Vector3[] handoffVertices;
            long[][] handoffCounts;
            Bounds handoffBounds;
            string handoffIssue, ended;
            internal bool CanTakeOver => handoffVertices != null && !Ready;
            internal bool Ready { get; private set; }
            internal bool Finished => Ready || ended != null;
            internal GameObject Saved { get; private set; }
            static long[] PoseCounts(long[][] counts, int layer)
                => counts?.Take(AuthorFitBuiltReview.PoseNames.Length).Select(row => row[layer]).ToArray();
            internal long[] Before => PoseCounts(search.Before, 0);
            internal long[] After => PoseCounts(search.After, 0);
            internal int ComparedFrames { get; private set; }
            int MotionChecks => motionPoses.Length * AuthorSurfaceMotion.FrameCount * search.ShapeStateCount;
            string Coverage => fittingForefoot
                ? $" 框选露肤像素（{search.ShapeStateCount} 种形态合计）{search.AppearanceBefore} → {search.AppearanceAfter}。保护了 {search.ProtectedShoeVertices} 个动骨或约束关联顶点。"
                : search.VisibleBefore.Length > 0
                    ? $" 同机位跟随框选衣片的遮挡像素（{string.Join(" / ", AuthorFitBuiltReview.PoseNames)}）" +
                      $"{VisibleCounts(search.VisibleBefore)} → {VisibleCounts(search.VisibleAfter)}。"
                    : "";
            static string VisibleCounts(int[] counts) =>
                string.Join(" / ", counts.Select(count => count < 0 ? "移出画面" : count.ToString()));

            string FxCoverage => checkedFxStates == 0 ? "" :
                $" 构建后 {checkedFxStates} 组实际档位各核对四姿势，另作 {checkedFxMotion} 次形态与动作逐帧对照。";
            string RetainedFrames => search.PreservedCollapsedFrames == 0 ? "" :
                $" 保留了 {search.PreservedCollapsedFrames} 个收起衣片的形态帧。";
            string MotionRollbackSummary => search.RestoredMotionVertices > 0
                ? $" 按失败帧局部回退了 {search.RestoredMotionVertices} 个顶点。" : "";
            string AxialSummary => search.UsingAxialFallback ? " 按接触处蒙皮骨段的方向避让邻层。" : "";
            internal string Status => (ended ?? (Ready
                ? $"{comparison}交面 {string.Join(" / ", Before)} → {string.Join(" / ", After)}。{(search.UsedSectionFit ? " 已按骨段截面调整衣片。" : "")}{AxialSummary}{Coverage}{FxCoverage}{RetainedFrames}{MotionRollbackSummary} 可另存后检查原材质覆盖。{(ComparedFrames > 0 ? $" 已复核 {ComparedFrames} 帧动骨。" : "")}"
                : motionRollbackProgress ?? fxStatus ?? (!search.Finished
                    ? (search.Retrying
                        ? $"按 {failedFrames.Count} 个失败帧{(search.UsingAxialFallback ? "试算沿骨段的局部避让" : "筛选其他修形")} · {search.Attempt} / {search.Total}"
                        : $"正在试算{(fittingForefoot ? "闭合鞋头" : "局部修形")} {search.Attempt} / {search.Total}")
                    : $"{(motionIssue == null ? "正在复测同一组动骨姿势" : "正在收集其他动作失败帧")} · {motionSample} / {MotionChecks} 次"))) +
                (contactDriverNotes.Count == 0 ? "" : " " + contactDriverNotes[0]);

            internal LocalPatchTrial(GameObject candidate, Hash128 expected, AuthorGarmentFitBuild.FitReport report,
                AuthorGarmentFitBuild.PartReport part, int anchor, PatchView view, AuthorGarmentFitBuild.OriginalLayerContact originalLayer)
            {
                this.anchor = anchor;
                fittingForefoot = view != null && view.ShoeSides != 0;
                source = candidate;
                hash = expected;
                this.report = report;
                partPath = part.path;
                EnsureSource();
                var binding = AuthorGarmentFitReportReview.Resolve(source, report, part);
                garmentPath = AnimationUtility.CalculateTransformPath(binding.garment.transform, source.transform);
                worker = CreateInstance<AuthorFootwearReview>();
                try
                {
                    worker.Open(candidate, null, "局部修形试算");
                    if (!worker.copy) throw new InvalidOperationException(worker.error ?? "无法建立试修副本。");
                    var built = AuthorGarmentFitReportReview.ResolveBuilt(source.transform, binding.outfit, binding.body, worker.copy.transform);
                    ownedParts = built.owned;
                    var body = built.body;
                    built.parts.TryGetValue(binding.garment, out cloth);
                    if (!cloth || !body || !AuthorMeshFold.SameGeometry(AuthorMeshFold.Capture(binding.garment.sharedMesh), cloth.sharedMesh))
                        throw new InvalidOperationException("构建改变了衣片网格，无法把试修结果唯一对应回候选。");

                    int switchIndex = AuthorGarmentFitReportReview.MenuIndex(worker.toggleNames ?? Array.Empty<string>(), report.menuLabel);
                    worker.SampleToggle(switchIndex, 2);
                    if (!Shown(cloth) || !Shown(body)) throw new InvalidOperationException("当前穿衣菜单未显示所选衣片和身体。");
                    originalLayers = VisibleOriginalLayers(worker.parts, built.outfit, body, built.owned);
                    var opponent = originalLayer == null ? body :
                        AuthorGarmentFitReportReview.ResolveOriginalLayer(worker.copy.transform,
                            worker.parts.Where(r => r != cloth && Shown(r)).ToArray(), originalLayer);
                    comparison = originalLayer == null ? "身体" : opponent.name + " 的";
                    var leading = opponent == body ? new[] { opponent } : new[] { opponent, body };
                    bodyLayer = Array.IndexOf(leading, body);
                    layers = leading.Concat(worker.parts.Where(r => r != cloth && !leading.Contains(r) && Shown(r))).ToArray();
                    var builtRig = worker.copy.GetComponent<Animator>();
                    var authored = source.GetComponent<Animator>();
                    if (!builtRig || !authored || !builtRig.isHuman || !authored.isHuman)
                        throw new InvalidOperationException("试修需要原报告中的人形骨架。");

                    var rest = worker.copy.GetComponentsInChildren<Transform>(true).Select(t =>
                        (Bone: t, Position: t.localPosition, Rotation: t.localRotation)).ToArray();
                    var parents = new AuthorParentFollow(worker.copy.transform);
                    if (parents.HasUnsampledParentFor(body) || parents.HasUnsampledParentFor(cloth) ||
                        (opponent != body && parents.HasUnsampledParentFor(opponent)))
                        throw new InvalidOperationException("衣片或对照部件有暂时无法求解的父约束，请先核对绑定。");
                    pose = index =>
                    {
                        foreach (var joint in rest) joint.Bone.SetLocalPositionAndRotation(joint.Position, joint.Rotation);
                        AuthorFitBuiltReview.SetPose(builtRig, authored, index, parents);
                    };

                    original = cloth.sharedMesh;
                    weights = AuthorFitLimbClearance.ShapeWeights(cloth);
                    initialBounds = bounds = cloth.localBounds;
                    var physics = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
                    bool moving = physics != null && worker.copy.GetComponentsInChildren(physics).OfType<Behaviour>().Any(p => p.isActiveAndEnabled);
                    motionPoses = moving
                        ? (fittingForefoot ? new[] { 1, 3, anchor } : new[] { 1, anchor }).Distinct().ToArray()
                        : Array.Empty<int>();
                    replays = new AuthorSurfaceMotion[motionPoses.Length];
                    AuthorFitVisibleSkin[] visibility = null;
                    Func<bool> checkGrips = null;
                    var shapeStates = fittingForefoot ? AuthorFitShoeForefoot.ShapeStates(original, weights) : null;
                    if (view != null)
                    {
                        pose(anchor);
                        view.SetCamera(worker.preview);
                        worker.preview.Render(view.Viewport);
                        var image = worker.preview.PixelSize;
                        visibleBuffer = new Texture2D(image.x, image.y, TextureFormat.RGB24, false)
                            { hideFlags = HideFlags.HideAndDontSave };
                        Color32[] TakeRegion(RectInt area) => worker.ReadRegion(view.Viewport, area, visibleBuffer, image);
                        Color32[] TakeFrame() => TakeRegion(view.Region);
                        var full = TakeFrame();
                        bool hadSameColors = CountChanged(view.Expected, full) == 0;
                        if (fittingForefoot)
                        {
                            if (!hadSameColors)
                                throw new InvalidOperationException("保存候选的画面与框选时不同，请重开报告后复核该区域。");
                            readAppearance = TrackShoeExposure(body, builtRig, view, image, TakeRegion,
                                shapeStates, out beforeAppearance);
                        }
                        else
                        {
                            var visibleLayer = (SkinnedMeshRenderer)opponent;
                            visibility = new AuthorFitVisibleSkin[AuthorFitBuiltReview.PoseNames.Length];
                            float maxDepth = AuthorFitVisibleSkin.DepthLimit(builtRig);
                            (AuthorFitVisibleSkin Sample, long Difference) CaptureVisibility(
                                RectInt area, Color32[] shown, bool trackSelection = false)
                            {
                                var mask = new Color32[shown.Length];
                                worker.ReadGarmentVisibility(view.Viewport, area, visibleBuffer, image, visibleLayer, cloth,
                                    shown, mask, true, out var without);
                                if (CountChanged(shown, TakeRegion(area)) != 0)
                                    throw new InvalidOperationException("恢复穿搭后的区域画面仍在变化，请重新取样。");
                                var sample = new AuthorFitVisibleSkin(worker.preview, image, area, visibleLayer, cloth, mask, maxDepth, trackSelection);
                                return (sample, sample.MaterialDifference(shown, without));
                            }

                            var initial = CaptureVisibility(view.Region, full, true);
                            if (initial.Sample.Initial == 0)
                                throw new InvalidOperationException("所选层在框选区域没有可供试修的近距离遮挡。");
                            if (!hadSameColors && (view.ConfirmedPixels == null ||
                                !view.ConfirmedPixels.SequenceEqual(initial.Sample.ConfirmedPixels)))
                                throw new InvalidOperationException("重新构建后所选层的遮挡范围已改变，请在当前姿势重新框选。");
                            visibility[anchor] = initial.Sample;
                            beforeAppearance = initial.Difference;
                            for (int index = 0; index < visibility.Length; index++)
                            {
                                if (index == anchor) continue;
                                pose(index);
                                var area = initial.Sample.FollowSelection();
                                if (area.width <= 0 || area.height <= 0) continue;
                                var sampled = CaptureVisibility(area, TakeRegion(area));
                                visibility[index] = sampled.Sample;
                                beforeAppearance += sampled.Difference;
                            }
                            pose(anchor);
                            readAppearance = () =>
                            {
                                long difference = 0;
                                try
                                {
                                    for (int index = 0; index < visibility.Length; index++)
                                    {
                                        var sample = visibility[index];
                                        if (sample == null || sample.Initial == 0) continue;
                                        pose(index);
                                        var shown = TakeRegion(sample.Region);
                                        visibleLayer.enabled = false;
                                        try { difference += sample.MaterialDifference(shown, TakeRegion(sample.Region)); }
                                        finally { visibleLayer.enabled = true; }
                                    }
                                    return difference;
                                }
                                finally { pose(anchor); worker.preview.Dirty = true; }
                            };
                        }
                        if (CountChanged(full, TakeFrame()) != 0)
                            throw new InvalidOperationException("恢复穿搭后的区域画面仍在变化，请重新取样。");
                        if (part.handChecks?.Length > 0)
                        {
                            AuthorFitGripReview.GripReview Inspect() =>
                                AuthorFitGripReview.CheckCurrent(builtRig, cloth, body, layers.Skip(1).ToArray(), pose, parents.Apply, null);
                            var initial = Inspect();
                            if (initial == null) throw new InvalidOperationException("无法重放这块衣片原先的握拳检查。");
                            checkGrips = () =>
                            {
                                var after = Inspect();
                                if (after == null || !after.Protects(initial)) return false;
                                winningGrips = after.UpdateReport(part.handChecks);
                                return true;
                            };
                        }
                    }
                    bool[] sourceContacts = null;
                    if (fittingForefoot)
                    {
                        var visible = report.parts.Where(row =>
                        {
                            var raw = AuthorGarmentFitReportReview.At(binding.outfit, row.path);
                            return raw && raw != binding.garment && built.parts.TryGetValue(raw, out var layer) && layers.Contains(layer);
                        });
                        sourceContacts = AuthorFitShoeForefoot.SourceContacts(report, part, visible, original);
                    }
                    search = new AuthorFitLocalPatch(builtRig, cloth, layers, anchor, pose, visibility,
                        readAppearance, beforeAppearance, checkGrips, view?.ShoeSides ?? 0, parents, shapeStates, sourceContacts,
                        view == null && opponent == body ? body : null);
                }
                catch
                {
                    if (visibleBuffer) DestroyImmediate(visibleBuffer);
                    DestroyImmediate(worker);
                    throw;
                }
            }

            Func<long> TrackShoeExposure(SkinnedMeshRenderer body, Animator rig, PatchView view, Vector2Int image,
                Func<RectInt, Color32[]> render, (int Key, float Weight)[] states, out long initialCount)
            {
                var camera = worker.preview;
                bool[] Capture(RectInt region, bool[] footprint)
                {
                    var wearing = render(region);
                    body.enabled = false;
                    try
                    {
                        return VisibleBodyPixels(wearing, render(region), footprint);
                    }
                    finally { body.enabled = true; camera.Dirty = true; }
                }

                var front = AuthorFitVisibleSkin.BodyPixels(camera, image, view.Region, body);
                var initial = new bool[states.Length][];
                var soles = new List<(int Pose, Action Aim, RectInt Region, bool[] Footprint, int[] Before)>();
                try
                {
                    for (int i = 0; i < states.Length; i++)
                    {
                        AuthorFitShoeForefoot.ApplyShapeState(cloth, weights, states[i]);
                        initial[i] = Capture(view.Region, front);
                    }

                    // Sample each selected foot independently so new exposure on one sole cannot be offset by the other.
                    foreach (int index in new[] { 1, 3 })
                    {
                        pose(index);
                        var feet = AuthorToeCoverageGeometry.PreviewFootFrames(rig);
                        if (feet == null) throw new InvalidOperationException("当前姿势无法确认脚部方向。可取消试算并手动接手。");
                        for (int side = 0; side < feet.Length; side++)
                        {
                            if ((view.ShoeSides & (side + 1)) == 0) continue;
                            var foot = feet[side];
                            var angles = Quaternion.LookRotation(foot.Forward * .54f - foot.Up * .82f, Vector3.up).eulerAngles;
                            void Aim()
                            {
                                camera.Pivot = foot.Ankle + foot.Length * (1.13f * foot.Forward - .20f * foot.Up);
                                camera.Distance = 5.2f * foot.Length;
                                camera.Yaw = angles.y; camera.Pitch = angles.x;
                                camera.Dirty = true;
                            }

                            Aim();
                            camera.Render(view.Viewport);
                            var region = SoleRegion(camera, image, foot);
                            if (region.width <= 0 || region.height <= 0)
                                throw new InvalidOperationException("鞋底离开了复核画面。可取消试算并手动接手。");
                            var footprint = AuthorFitVisibleSkin.BodyPixels(camera, image, region, body);
                            var before = new int[states.Length];
                            for (int state = 0; state < states.Length; state++)
                            {
                                AuthorFitShoeForefoot.ApplyShapeState(cloth, weights, states[state]);
                                before[state] = Capture(region, footprint).Count(value => value);
                            }
                            soles.Add((index, Aim, region, footprint, before));
                        }
                    }
                }
                finally
                {
                    pose(anchor);
                    view.SetCamera(camera);
                    AuthorFitLimbClearance.RestoreWeights(cloth, weights);
                }
                initialCount = initial.Sum(pixels => (long)pixels.Count(value => value));
                long baseline = initialCount;
                return () =>
                {
                    long remaining = 0;
                    try
                    {
                        view.SetCamera(camera);
                        for (int state = 0; state < states.Length; state++)
                        {
                            AuthorFitShoeForefoot.ApplyShapeState(cloth, weights, states[state]);
                            var after = Capture(view.Region, front);
                            for (int i = 0; i < after.Length; i++)
                            {
                                if (!after[i]) continue;
                                if (!initial[state][i]) return long.MaxValue;
                                remaining++;
                            }
                        }
                        if (remaining >= baseline) return long.MaxValue;
                        foreach (var sole in soles)
                        {
                            pose(sole.Pose);
                            sole.Aim();
                            for (int state = 0; state < states.Length; state++)
                            {
                                AuthorFitShoeForefoot.ApplyShapeState(cloth, weights, states[state]);
                                if (Capture(sole.Region, sole.Footprint).Count(value => value) > sole.Before[state])
                                    return long.MaxValue;
                            }
                        }
                        return remaining;
                    }
                    finally
                    {
                        pose(anchor);
                        view.SetCamera(camera);
                        AuthorFitLimbClearance.RestoreWeights(cloth, weights);
                    }
                };
            }

            static RectInt SoleRegion(AuthorFootwearCamera camera, Vector2Int image, AuthorToeCoverageGeometry.Frame foot)
            {
                var view = new List<Vector3>(8);
                foreach (float x in new[] { -.66f, .66f })
                foreach (float y in new[] { -.95f, .28f })
                foreach (float z in new[] { .67f, 1.95f })
                    view.Add(camera.Project(foot.Ankle + foot.Length * (x * foot.Right + y * foot.Up + z * foot.Forward)));
                float left = view.Min(p => p.x), right = view.Max(p => p.x);
                float bottom = view.Min(p => p.y), top = view.Max(p => p.y);
                return ToReadback(new Rect(left, 1 - top, right - left, top - bottom), image.x, image.y);
            }

            void EnsureSource()
            {
                if (!AuthorGarmentFitReportReview.Matches(source, report) ||
                    AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(source)) != hash)
                    throw new InvalidOperationException("候选或依赖已经改变，请从最新报告开始试测。");
            }

            void WithMesh(Mesh mesh, Action work)
            {
                var previous = cloth.sharedMesh;
                var state = AuthorFitLimbClearance.ShapeWeights(cloth);
                cloth.sharedMesh = mesh;
                AuthorFitLimbClearance.RestoreWeights(cloth, state);
                try { work(); }
                finally
                {
                    cloth.sharedMesh = previous;
                    AuthorFitLimbClearance.RestoreWeights(cloth, state);
                }
            }

            Renderer FirstLayerRegression(Mesh candidate, bool[][] edited)
            {
                var frame = new AuthorSurfaceIntersection.EditedLayerFrame(cloth, edited);
                Renderer failed = null;
                WithMesh(candidate, () => failed = frame.FirstRegression(layers));
                return failed;
            }

            AuthorSurfaceMotion ShowSample(int motion, int frame)
            {
                var replay = replays[motion];
                replay.HoldReplayParents(true);
                try
                {
                    pose(motionPoses[motion]);
                    if (!replay.Show(frame))
                        throw new InvalidOperationException("无法重放原动作，试修结果保留为未验证。");
                    return replay;
                }
                catch
                {
                    replay.HoldReplayParents(false);
                    throw;
                }
            }

            static void ReleaseSample(AuthorSurfaceMotion replay)
            {
                try { replay.RestoreReplay(); }
                finally { replay.HoldReplayParents(false); }
            }

            bool ProtectsFailedFrames(bool[][] edited)
            {
                var candidate = cloth.sharedMesh;
                for (int i = 0; i < failedFrames.Count; i++)
                {
                    var failed = failedFrames[i];
                    var replay = ShowSample(failed.Pose, failed.Sample);
                    bool stable = false;
                    try
                    {
                        search.SetShapeState(failed.State);
                        if (failed.Self != null) stable = failed.Self.Preserves(cloth, edited);
                        else WithMesh(original, () => stable = !FirstLayerRegression(candidate, edited));
                    }
                    finally { search.SetShapeState(0); ReleaseSample(replay); }
                    if (stable) continue;
                    if (i != 0)
                    {
                        failedFrames.RemoveAt(i);
                        failedFrames.Insert(0, failed);
                    }
                    return false;
                }
                return true;
            }

            IEnumerable<(Vector3[] Points, int Restored)> PlanMotionRollback()
            {
                var basis = AuthorMeshFold.Capture(original);
                var faces = basis.Indices.SelectMany(slot => slot).ToArray();
                var rollback = new AuthorFitContactRollback(basis.Positions, basis.Indices);
                var trial = Instantiate(original);
                var points = search.Winner;
                int restored = 0;
                AuthorFitClearance.Neighbours chart = null;
                try
                {
                    for (int pass = 0; pass <= 4; pass++)
                    {
                        search.WriteTrialGeometry(trial, points);
                        var edited = AuthorSurfaceIntersection.EditedContactFrame.ChangedFaces(basis, points);
                        bool regressed = false, anchored = false;
                        int checkedFrames = 0;
                        foreach (var failed in failedFrames)
                        {
                            var replay = ShowSample(failed.Pose, failed.Sample);
                            try
                            {
                                search.SetShapeState(failed.State);
                                if (failed.Self != null)
                                {
                                    WithMesh(trial, () =>
                                    {
                                        var after = new AuthorSurfaceIntersection.EditedContactFrame(cloth, edited);
                                        long limit = failed.Self.Count(edited);
                                        if (after.Count(edited, limit + 1) <= limit) return;
                                        regressed = true;
                                        anchored |= rollback.Protect(failed.Self.ContactsByFace(edited), after.ContactsByFace(edited));
                                    });
                                }
                                var opponent = FirstLayerRegression(trial, edited);
                                if (opponent)
                                {
                                    regressed = true;
                                    var before = AuthorSurfaceIntersection.ContactCountsByFace(cloth, opponent);
                                    WithMesh(trial, () =>
                                    {
                                        var after = AuthorSurfaceIntersection.ContactCountsByFace(cloth, opponent);
                                        anchored |= rollback.Protect(before, after, face => edited[face.Slot][face.Triangle]);
                                    });
                                }
                            }
                            finally { search.SetShapeState(0); ReleaseSample(replay); }
                            motionRollbackProgress = $"核对局部回退 · 第 {pass + 1} 轮 · {++checkedFrames} / {failedFrames.Count} 个失败帧";
                            yield return default;
                        }

                        if (search.UsedSectionFit && restored > 0)
                        {
                            // Restoring a motion contact can bend the neighboring cloth faces into one another in a fixed pose.
                            var fixedPoses = search.MarkRollbackContacts(points, rollback);
                            regressed |= fixedPoses.Crosses;
                            anchored |= fixedPoses.Anchored;
                        }
                        if (!regressed)
                        {
                            if (restored > 0) yield return (points, restored);
                            yield break;
                        }
                        if (pass == 4 || !anchored) break;
                        points = rollback.Restore(search.Winner, out int removed);
                        if (removed <= restored) break;
                        restored = removed;
                        search.WriteTrialGeometry(trial, points);
                        if (search.PreservesShapeFrames(trial, points)) continue;
                        chart ??= new AuthorFitClearance.Neighbours(basis.Positions, faces, original, null);
                        points = chart.StabilizeRollback(basis, trial, faces, points, validate: proposal =>
                        {
                            search.WriteTrialGeometry(trial, proposal);
                            return search.PreservesShapeFrames(trial, proposal);
                        });
                        if (points == null) break;
                    }
                }
                finally { DestroyImmediate(trial); }
            }

            internal void Advance()
            {
                if (!search.Finished)
                {
                    search.Tick(search.Retrying ? 2 : 5);
                    return;
                }
                if (!patched)
                {
                    if (search.Winner == null)
                    {
                        if (search.BeginAxialFallback()) return;
                        if (search.Retrying)
                        {
                            ended = "当前试算没有找到同时通过固定姿势和失败帧的方案。可以另存待调整候选或取消。";
                            return;
                        }
                        throw new InvalidOperationException(search.SawSelfContactRegression
                            ? "本次试算未找到满足各姿势的方案，部分修形会增加同一网格内的穿插。原候选可继续编辑。"
                            : "本次试算未找到各姿势与相邻衣层都通过的方案。原候选可继续编辑。");
                    }
                    patched = search.MakeMesh(original);
                    WithMesh(patched, () =>
                    {
                        if (readAppearance != null)
                        {
                            pose(anchor);
                            if (readAppearance() >= beforeAppearance)
                                throw new InvalidOperationException("修形重建后，框选区域的原材质覆盖未改善。");
                        }
                        foreach (int index in Enumerable.Range(0, Before.Length))
                        {
                            pose(index);
                            for (int state = 0; state < search.ShapeStateCount; state++)
                            {
                                search.SetShapeState(state);
                                bounds.Encapsulate(AuthorSkinnedBounds.MeasurePose(cloth));
                            }
                        }
                        search.SetShapeState(0);
                    });
                }
                if (motionBuilt < motionPoses.Length)
                {
                    if (replays[motionBuilt] == null)
                    {
                        pose(motionPoses[motionBuilt]);
                        replays[motionBuilt] = new AuthorSurfaceMotion(worker.copy, cloth, -1, layers[0], -1, null);
                    }
                    var building = replays[motionBuilt];
                    building.Tick();
                    if (building.Complete)
                    {
                        building.HoldReplayParents(false);
                        motionBuilt++;
                    }
                    return;
                }

                if (motionSample == MotionChecks)
                {
                    if (motionIssue == null)
                    {
                        if (fxReview == null) fxReview = ReviewFxShapes().GetEnumerator();
                        if (!fxReview.MoveNext() && ended == null) Ready = true;
                        return;
                    }
                    if (failedFrames.Count == failuresAtStart)
                    {
                        ended = motionIssue + "可以另存待调整候选或取消。";
                        return;
                    }
                    motionRollback ??= PlanMotionRollback().GetEnumerator();
                    bool advanced = motionRollback.MoveNext();
                    var rollback = advanced ? motionRollback.Current : default;
                    if (advanced && rollback.Points == null) return;
                    motionRollback.Dispose();
                    motionRollback = null;
                    motionRollbackProgress = null;
                    DestroyImmediate(patched); patched = null;
                    bounds = initialBounds;
                    failuresAtStart = failedFrames.Count;
                    ComparedFrames = motionSample = 0;
                    motionIssue = null;
                    search.SearchAfterMotionFailure(ProtectsFailedFrames, rollback.Points, rollback.Restored);
                    return;
                }

                int stateIndex = motionSample % search.ShapeStateCount;
                int sample = motionSample / search.ShapeStateCount;
                int motionIndex = sample % motionPoses.Length;
                int frameIndex = sample / motionPoses.Length;
                var replay = ShowSample(motionIndex, frameIndex);
                try
                {
                    search.SetShapeState(stateIndex);
                    var edited = search.WinningFaces;
                    var self = new AuthorSurfaceIntersection.EditedContactFrame(cloth, edited);
                    bool inside = false;
                    WithMesh(patched, () => inside = self.Preserves(cloth, edited));
                    if (!inside)
                        RememberFailure(motionIndex, frameIndex, stateIndex, true);
                    else
                    {
                        var opponent = FirstLayerRegression(patched, edited);
                        if (opponent)
                        {
                            var path = AnimationUtility.CalculateTransformPath(opponent.transform, worker.copy.transform);
                            RememberFailure(motionIndex, frameIndex, stateIndex, false, path);
                            RecordContactDrivers(opponent, motionIndex, frameIndex);
                        }
                        else
                        {
                            WithMesh(patched, () => bounds.Encapsulate(AuthorSkinnedBounds.MeasurePose(cloth)));
                            if (stateIndex == search.ShapeStateCount - 1) ComparedFrames++;
                        }
                    }
                }
                finally { search.SetShapeState(0); ReleaseSample(replay); }
                motionSample++;
            }

            // Check the authored graph on the same built copy. The local solver can keep its
            // compact reference poses instead of storing a count frame for every FX combination.
            IEnumerable ReviewFxShapes()
            {
                if (fittingForefoot) yield break;
                var axes = DrivenNeighborTrial.FindAxes(worker, cloth);
                if (axes.Length == 0) yield break;
                if (axes.Length > 2)
                {
                    LeaveFxForReview("衣片由两条以上的一维形态驱动控制。请在构建预览中按实际档位继续核对。");
                    yield break;
                }
                var neutral = axes.Select(a => a.Default).ToArray();
                var inputs = axes.Length == 1 ? axes[0].Stops.Select(x => new[] { x }) :
                    axes[0].Stops.SelectMany(x => axes[1].Stops.Select(y => new[] { x, y }));
                var observed = new List<FxShape>();
                var edited = search.WinningFaces;
                pose(0);
                var fxPose = new AuthorFitFxColliderPose(worker.copy.transform, ownedParts, worker.parts, cloth);
                string Describe(float[] input) => string.Join(" / ", axes.Select((axis, i) => $"{axis.Name} {input[i]:g3}"));

                bool PreservesCurrent()
                {
                    var self = new AuthorSurfaceIntersection.EditedContactFrame(cloth, edited);
                    var adjacent = new AuthorSurfaceIntersection.EditedLayerFrame(cloth, edited);
                    bool safe = false;
                    WithMesh(patched, () => safe = adjacent.Preserves(layers) && self.Preserves(cloth, edited));
                    return safe;
                }

                void SetInput(float[] input)
                {
                    pose(0);
                    for (int i = 0; i < axes.Length; i++) worker.WriteParameter(axes[i].Name, input[i]);
                    for (int i = 0; i < 45; i++) worker.graph.Evaluate(1f / 30f);
                }

                try
                {
                    foreach (var input in new[] { neutral }.Concat(inputs))
                    {
                        fxStatus = $"检查构建后的实际形态 · {Describe(input)}。";
                        SetInput(input);
                        var colliders = fxPose.Read();
                        if (!Shown(cloth) || colliders == null)
                        {
                            LeaveFxForReview($"{Describe(input)} 同时改变骨骼、其他形态或可见性。请在构建预览中核对。");
                            yield break;
                        }
                        var state = AuthorFitLimbClearance.ShapeWeights(cloth);
                        if (!observed.Any(s => s.Colliders.Matches(colliders) && AuthorFitFxColliderPose.SameWeights(s.Weights, state)))
                        {
                            for (int p = 0; p < AuthorFitBuiltReview.PoseNames.Length; p++)
                            {
                                pose(p);
                                colliders.Apply();
                                if (PreservesCurrent()) continue;
                                LeaveFxForReview($"{Describe(input)} · {AuthorFitBuiltReview.PoseNames[p]}。修形增加了衣片穿插。");
                                yield break;
                            }
                            observed.Add(new FxShape { Input = input, Weights = state, Colliders = colliders });
                            checkedFxStates++;
                        }
                        yield return null;
                    }
                    SetInput(neutral);
                    var returned = fxPose.Read();
                    if (returned == null || !returned.Matches(observed[0].Colliders) ||
                        !AuthorFitFxColliderPose.SameWeights(weights, AuthorFitLimbClearance.ShapeWeights(cloth)))
                    {
                        LeaveFxForReview("FX 参数回到默认后未恢复原衣型。请先核对形态回位。");
                        yield break;
                    }

                    if (motionPoses.Length == 0 || observed.Count < 2) yield break;
                    float Distance(FxShape sample) => sample.Input.Select((value, i) => Mathf.Abs(value - neutral[i])).Sum();
                    var extreme = observed.OrderByDescending(Distance).First();
                    var witnesses = new List<FxShape> { extreme };
                    for (int axis = 0; axis < axes.Length; axis++)
                    {
                        int index = axis;
                        var mixed = observed.Skip(1).Where(s => s.Input[index] != extreme.Input[index] && !witnesses.Contains(s))
                            .OrderByDescending(Distance).FirstOrDefault();
                        if (mixed != null) witnesses.Add(mixed);
                    }
                    witnesses.AddRange(observed.Where(s => !witnesses.Contains(s) && s.Colliders.ChangesMotion(observed[0].Colliders)).ToArray());
                    foreach (var sample in witnesses.Where(s => s != observed[0]))
                    for (int m = 0; m < motionPoses.Length; m++)
                    {
                        AuthorSurfaceMotion CaptureColliderMotion()
                        {
                            if (!sample.Colliders.ChangesMotion(observed[0].Colliders)) return null;
                            pose(motionPoses[m]);
                            sample.Colliders.Apply();
                            AuthorFitLimbClearance.RestoreWeights(cloth, sample.Weights);
                            return new AuthorSurfaceMotion(worker.copy, cloth, -1, layers[0], -1, null);
                        }

                        using var live = CaptureColliderMotion();
                        if (live == null) observed[0].Colliders.Apply();
                        if (live != null)
                            while (!live.Complete)
                            {
                                fxStatus = $"按当前碰撞器采集动骨 · {Describe(sample.Input)} · {live.Frames.Count}/{AuthorSurfaceMotion.FrameCount}。";
                                live.Tick();
                                yield return null;
                            }
                        var playback = live ?? replays[m];
                        for (int frame = 0; frame < playback.Frames.Count; frame++)
                        {
                            var replay = live ?? ShowSample(m, frame);
                            if (live != null && !live.Show(frame))
                                throw new InvalidOperationException("无法按当前碰撞器状态重放原动作。");
                            bool safe;
                            try
                            {
                                AuthorFitLimbClearance.RestoreWeights(cloth, sample.Weights);
                                safe = PreservesCurrent();
                            }
                            finally
                            {
                                if (live != null) live.RestoreReplay();
                                else
                                {
                                    AuthorFitLimbClearance.RestoreWeights(cloth, weights);
                                    ReleaseSample(replay);
                                }
                            }
                            if (!safe)
                            {
                                LeaveFxForReview($"{Describe(sample.Input)} · {AuthorFitBuiltReview.PoseNames[motionPoses[m]]} · 第 {frame + 1} 帧。修形增加了衣片穿插。");
                                yield break;
                            }
                            fxStatus = $"按实际形态复核动骨 · {Describe(sample.Input)} · 已核对 {++checkedFxMotion} 帧。";
                            yield return null;
                        }
                    }
                }
                finally
                {
                    SetInput(neutral);
                    AuthorFitLimbClearance.RestoreWeights(cloth, weights);
                    pose(anchor);
                    if (observed.Count > 0) observed[0].Colliders.Apply();
                }
            }

            void LeaveFxForReview(string finding)
            {
                handoffVertices = search.Winner;
                handoffCounts = search.After;
                handoffBounds = bounds;
                handoffIssue = finding;
                ended = finding + "可另存待调整候选或取消。";
            }

            void RememberFailure(int motion, int frame, int state, bool inside, string opponent = null)
            {
                string detail = inside ? "增加了同一网格内的穿插" : $"增加了与「{opponent}」的交面";
                motionIssue ??= $"{AuthorFitBuiltReview.PoseNames[motionPoses[motion]]}动作。 试修在第 {frame + 1} 帧{detail}。";
                if (handoffVertices == null)
                {
                    handoffVertices = search.Winner;
                    handoffCounts = search.After;
                    handoffBounds = bounds;
                    handoffIssue = motionIssue;
                }
                if (failedFrames.Any(f => f.Pose == motion && f.Sample == frame && f.State == state && (f.Self != null) == inside)) return;
                failedFrames.Add(new FailedMotionFrame
                {
                    Pose = motion,
                    Sample = frame,
                    State = state,
                    Self = inside ? new AuthorSurfaceIntersection.EditedContactFrame(cloth) : null
                });
            }

            void RecordContactDrivers(Renderer opponent, int motion, int frame)
            {
                if (!(opponent is SkinnedMeshRenderer layer) || !inspectedContactLayers.Add((opponent, motion))) return;
                var before = AuthorSurfaceIntersection.ContactCountsByFace(layer, cloth);
                Dictionary<(int Slot, int Triangle), long> after = null;
                WithMesh(patched, () => after = AuthorSurfaceIntersection.ContactCountsByFace(layer, cloth));
                var drivers = AuthorFitContactCollider.AddedContactDrivers(worker.copy, layer, before, after);
                if (drivers.Length == 0) return;
                var paths = drivers.Select(root => AnimationUtility.CalculateTransformPath(root, worker.copy.transform));
                contactDriverNotes.Add($"{AuthorFitBuiltReview.PoseNames[motionPoses[motion]]}第 {frame + 1} 帧，" +
                    $"「{layer.name}」新增交面涉及动骨 {string.Join("、", paths)}。");
            }

            internal GameObject Save(bool manual = false)
            {
                EnsureSource();
                if (Saved) return Saved;
                var after = manual ? handoffCounts : search.After;
                string finding = $"局部修形 · {partPath} · 固定姿势{comparison}交面 {string.Join(" / ", Before)} → {string.Join(" / ", PoseCounts(after, 0))}。";
                string note = manual
                    ? "待手动调整。" + handoffIssue + finding
                    : finding + AxialSummary + Coverage + FxCoverage + RetainedFrames + MotionRollbackSummary + (ComparedFrames > 0 ? $" 另测 {ComparedFrames} 帧{(fittingForefoot ? $"（{MotionChecks} 次对比）" : "")}，其他衣层及网格内部均未增加交面。" :
                        " 当前穿搭无启用的动骨。") + "请核对原材质覆盖。";
                return Saved = AuthorFitVariant.SaveGeometry(source, report, manual ? "LocalPatchManual" : "LocalPatchTrial", (clone, folder, next) =>
                {
                    var target = AuthorGarmentFitReportReview.At(clone.transform, garmentPath);
                    if (!target) throw new InvalidOperationException("另存时无法定位原衣片。");
                    var mesh = search.MakeMesh(target.sharedMesh, manual ? handoffVertices : null);
                    var meshPath = folder + "/LocalPatch.asset";
                    try { AssetDatabase.CreateAsset(mesh, meshPath); }
                    catch { DestroyImmediate(mesh); throw; }
                    var shape = AuthorFitLimbClearance.ShapeWeights(target);
                    target.sharedMesh = mesh;
                    AuthorFitLimbClearance.RestoreWeights(target, shape);
                    target.localBounds = manual ? handoffBounds : bounds;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(target);

                    var record = next.parts.Single(p => p.path == partPath);
                    record.meshAsset = meshPath;
                    record.candidateMeshId = AuthorAssets.ObjectId(mesh);
                    record.summary = record.recheckPose ? note : record.summary + " " + note;
                    record.recheckPose = false;
                    record.builtBefore = PoseCounts(search.Before, bodyLayer);
                    record.builtAfter = PoseCounts(after, bodyLayer);
                    record.originalLayerContacts = OriginalContacts(after);
                    record.builtCorrection = !manual;
                    if (manual) record.needsReview = true;
                    else if (winningGrips != null) record.handChecks = winningGrips;
                    next.notes.AddRange(contactDriverNotes);
                    next.status = "NeedsReview";
                }, note);
            }

            AuthorGarmentFitBuild.OriginalLayerContact[] OriginalContacts(long[][] counts)
            {
                var contacts = new List<AuthorGarmentFitBuild.OriginalLayerContact>();
                foreach (var layer in originalLayers)
                {
                    var crossings = PoseCounts(counts, Array.IndexOf(layers, layer));
                    if (crossings.Any(count => count > 0))
                        contacts.Add(AuthorGarmentFitReportReview.DescribeOriginalLayer(worker.copy.transform, layer, crossings));
                }
                return contacts.OrderByDescending(contact => contact.crossings.Max())
                    .ThenBy(contact => contact.path, StringComparer.Ordinal).ToArray();
            }

            public void Dispose()
            {
                motionRollback?.Dispose();
                (fxReview as IDisposable)?.Dispose();
                foreach (var replay in replays) replay?.Dispose();
                search.Dispose();
                if (patched) DestroyImmediate(patched);
                if (visibleBuffer) DestroyImmediate(visibleBuffer);
                if (worker) DestroyImmediate(worker);
            }
        }
    }
}
