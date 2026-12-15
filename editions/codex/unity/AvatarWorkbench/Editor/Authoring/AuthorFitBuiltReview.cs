using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorFitBuiltReview
    {
        internal static readonly string[] PoseNames = { "FX 原姿势", "站立", "抬臂", "屈膝" };
        internal static void Apply(GameObject avatar, GameObject outfit, SkinnedMeshRenderer body,
            AuthorGarmentFitBuild.FitReport report, Action<string, float> progress)
        {
            if (!body) { report.status = "NeedsReview"; return; }
            var window = ScriptableObject.CreateInstance<AuthorFootwearReview>();
            try
            {
                progress?.Invoke("构建换装菜单并检查实际 FX 姿势", .905f);
                window.Open(avatar, null, "跨本体衣装适配");
                window.CheckFittedGarment(avatar, outfit, body, report, progress);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                report.status = "NeedsReview";
                report.notes.Add("构建后复核未完成，可打开候选手动接手。" + ex.GetBaseException().Message);
                foreach (var row in report.parts) if (row.builtAfter == null) row.needsReview = true;
            }
            finally { Object.DestroyImmediate(window); }
        }

        internal static void SetPose(Animator rig, Animator authored, int mode)
            => SetPose(rig, authored, mode, new AuthorParentFollow(rig.transform));

        internal static void SetPose(Animator rig, Animator authored, int mode, AuthorParentFollow parents)
        {
            ApplyHumanoidPose(rig, authored, mode);
            parents.Apply();
        }

        internal static void RecordOriginalLayerContacts(AuthorGarmentFitBuild.FitReport report, Transform root,
            IReadOnlyDictionary<AuthorGarmentFitBuild.PartReport, SkinnedMeshRenderer> pieces, Renderer[] layers,
            Action<int> pose, Action checkpoint)
        {
            if (pieces.Count == 0 || layers.Length == 0) return;
            var rows = pieces.Keys.ToArray();
            var garments = rows.Select(row => pieces[row]).ToArray();
            var evidence = new List<long[,]>(PoseNames.Length);
            try
            {
                for (int mode = 0; mode < PoseNames.Length; mode++)
                {
                    pose(mode);
                    evidence.Add(AuthorSurfaceIntersection.MeasureLayerPairs(garments, layers, root.position, checkpoint));
                }
            }
            finally { pose(0); }

            for (int piece = 0; piece < rows.Length; piece++)
            {
                var contacts = new List<AuthorGarmentFitBuild.OriginalLayerContact>();
                for (int layer = 0; layer < layers.Length; layer++)
                {
                    var crossings = evidence.Select(counts => counts[piece, layer]).ToArray();
                    if (!crossings.Any(count => count > 0)) continue;
                    contacts.Add(AuthorGarmentFitReportReview.DescribeOriginalLayer(root, layers[layer], crossings));
                }
                rows[piece].originalLayerContacts = contacts.OrderByDescending(contact => contact.crossings.Max())
                    .ThenBy(contact => contact.path, StringComparer.Ordinal).ToArray();
                if (contacts.Count == 0) continue;
                rows[piece].needsReview = true;
                report.status = "NeedsReview";
            }
        }

        static Transform BoundsBasis(SkinnedMeshRenderer skin) => skin.rootBone ? skin.rootBone : skin.transform;

        internal static bool SameBoundsBasis(SkinnedMeshRenderer authored, Transform authoredRoot,
            SkinnedMeshRenderer built, Transform builtRoot)
        {
            var source = BoundsBasis(authored);
            var sampled = BoundsBasis(built);
            if ((bool)authored.rootBone != (bool)built.rootBone || !source.IsChildOf(authoredRoot) ||
                !sampled.IsChildOf(builtRoot)) return false;
            var path = UnityEditor.AnimationUtility.CalculateTransformPath(source, authoredRoot);
            var sourceHits = AuthorReviewLocations.Find(authoredRoot, path, out var sourceMatch);
            var sampleHits = AuthorReviewLocations.Find(builtRoot, path, out var sampleMatch);
            return sourceMatch == ReviewLocationMatch.Exact && sampleMatch == ReviewLocationMatch.Exact &&
                sourceHits[0] == source && sampleHits[0] == sampled;
        }

        static void ApplyHumanoidPose(Animator rig, Animator authored, int mode)
        {
            // FX is sampled before entering. For the three authored diagnostic poses start from the source rest transforms.
            if (mode == 0) return;
            var root = rig.transform;
            for (var i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                var bone = rig.GetBoneTransform((HumanBodyBones)i);
                var rest = authored.GetBoneTransform((HumanBodyBones)i);
                if (bone && rest) bone.SetLocalPositionAndRotation(rest.localPosition, rest.localRotation);
            }
            void Aim(HumanBodyBones first, HumanBodyBones second, Vector3 direction)
            {
                var a = rig.GetBoneTransform(first); var b = rig.GetBoneTransform(second);
                if (a && b && a.position != b.position)
                    a.rotation = Quaternion.FromToRotation(b.position - a.position, root.TransformDirection(direction)) * a.rotation;
            }
            foreach (var left in new[] { true, false })
            {
                // Derive side from joint positions; avatars may use either lateral convention.
                var upper = left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm;
                var lower = left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm;
                var hand = left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand;
                var side = Mathf.Sign(root.InverseTransformPoint(rig.GetBoneTransform(upper).position).x);
                var raised = left && mode == 2;
                Aim(upper, lower, raised ? new Vector3(side * .54f, .70f, .28f) : new Vector3(side * .50f, -.84f, .04f));
                Aim(lower, hand, raised ? new Vector3(-side * .28f, .53f, .74f) : new Vector3(side * .34f, -.85f, .17f));
            }
            if (mode != 3) return;
            Aim(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, new Vector3(-.09f, -.66f, .72f));
            Aim(HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, new Vector3(-.04f, -.84f, -.54f));
            var foot = rig.GetBoneTransform(HumanBodyBones.LeftFoot);
            if (foot) foot.rotation = Quaternion.AngleAxis(-20, root.right) * foot.rotation;
        }
    }

    internal sealed partial class AuthorFootwearReview
    {
        internal void CheckFittedGarment(GameObject authoredAvatar, GameObject outfit, SkinnedMeshRenderer body,
            AuthorGarmentFitBuild.FitReport report, Action<string, float> progress)
        {
            if (!copy) throw new InvalidOperationException(error ?? "构建副本失效。");
            string Relative(Transform child, Transform root) => UnityEditor.AnimationUtility.CalculateTransformPath(child, root);
            var built = AuthorGarmentFitReportReview.ResolveBuilt(authoredAvatar.transform, outfit.transform, body, copy.transform);
            var builtOutfit = built.outfit;
            var builtBody = built.body;
            var rig = copy.GetComponent<Animator>();
            var authored = authoredAvatar.GetComponent<Animator>();
            var ownedParts = built.owned;
            bool Visible(Renderer r) => r && r.enabled && r.gameObject.activeInHierarchy && !r.forceRenderingOff;
            if (ownedParts.Length == 0) throw new InvalidOperationException("构建后的衣装根没有独立可核对的蒙皮衣片。");
            if (!builtOutfit) report.notes.Add("构建重排了衣装层级，已按唯一网格引用定位全部衣片并检查换装。");
            if (report.menuMode != "Manual" && graph.IsValid() && toggles != null && built.parts.Values.All(part => part))
            {
                var candidates = Enumerable.Range(0, toggles.Length).Where(i =>
                    string.IsNullOrEmpty(report.menuLabel) || toggles[i].Route.LastOrDefault() == report.menuLabel).ToArray();
                foreach (var i in candidates)
                {
                    progress?.Invoke("检查构建后衣装开关", .91f);
                    SampleToggle(i, 1); var off = ownedParts.Count(Visible); var bodyOff = Visible(builtBody);
                    SampleToggle(i, 2); var on = ownedParts.Count(Visible);
                    if (off == 0 && on > 0 && bodyOff && Visible(builtBody) && toggleNames.Count(n => n == toggleNames[i]) == 1)
                    {
                        report.builtMenuVerified = true;
                        report.menuLabel = toggleNames[i];
                        break;
                    }
                    SampleToggle(i, 0);
                }
            }
            if (!report.builtMenuVerified)
            {
                report.notes.Add("未核实能够关掉全部可见衣片并重新穿上的菜单开关，请在候选中手动切换复核。");
                report.status = "NeedsReview";
            }

            var parents = new AuthorParentFollow(rig.transform);
            var authoredParents = new AuthorParentFollow(authored.transform);
            bool bodyNeedsReview = parents.HasUnsampledParentFor(builtBody) || authoredParents.HasUnsampledParentFor(body);
            var rest = rig.GetComponentsInChildren<Transform>(true)
                .Select(t => (bone: t, position: t.localPosition, rotation: t.localRotation)).ToArray();
            void Pose(int mode)
            {
                foreach (var t in rest) t.bone.SetLocalPositionAndRotation(t.position, t.rotation);
                AuthorFitBuiltReview.SetPose(rig, authored, mode, parents);
            }
            void EveryPose(Action sample)
            {
                try { for (int i = 0; i < AuthorFitBuiltReview.PoseNames.Length; i++) { Pose(i); sample(); } }
                finally { Pose(0); }
            }
            long[] Counts(SkinnedMeshRenderer part)
            {
                var values = new long[AuthorFitBuiltReview.PoseNames.Length];
                for (int i = 0; i < values.Length; i++)
                {
                    progress?.Invoke("逐姿检查 " + part.name, .93f);
                    Pose(i);
                    values[i] = AuthorSurfaceIntersection.Check(part, -1, builtBody, -1).CrossingPairs;
                }
                Pose(0);
                return values;
            }

            report.notes.Add("构建后检查 FX、站立、抬臂、屈膝。每个姿势先同步单源、全权重、全轴的 Unity 父约束，再测交面。动骨和 VRChat 约束请单独复核。");
            var clothingLayers = builtOutfit
                ? AuthorFitLayerClearance.VisibleLayers(builtOutfit).Concat(AuthorFitLayerClearance.VisibleLayers(
                    ownedParts.Where(part => !part.transform.IsChildOf(builtOutfit)))).ToArray()
                : AuthorFitLayerClearance.VisibleLayers(ownedParts);
            var authoredLayers = AuthorFitLayerClearance.VisibleLayers(outfit.transform);
            var editable = new Dictionary<string, (AuthorGarmentFitBuild.PartReport row, SkinnedMeshRenderer raw, SkinnedMeshRenderer part)>();
            var reviewed = new Dictionary<AuthorGarmentFitBuild.PartReport, SkinnedMeshRenderer>();
            foreach (var row in report.parts)
            {
                var raw = AuthorGarmentFitReportReview.At(outfit.transform, row.path);
                var part = raw && built.parts.TryGetValue(raw, out var matching) ? matching : null;
                if (!raw || !Visible(part) || !Visible(builtBody))
                {
                    row.needsReview = true; report.status = "NeedsReview";
                    row.summary += " 构建后部件或身体无法唯一定位或当前不可见，请手动定位。";
                    continue;
                }
                row.builtBefore = row.builtAfter = Counts(part);
                reviewed.Add(row, part);
                var layers = clothingLayers.Where(r => r != part).ToArray();
                bool poseReliable = !bodyNeedsReview && !parents.HasUnsampledParentFor(part) && !authoredParents.HasUnsampledParentFor(raw);
                if (!poseReliable)
                {
                    row.needsReview = true;
                    report.status = "NeedsReview";
                    row.summary += " 衣片或身体受未求解的 Unity 父约束影响，交面暂供定位。请核对约束来源与动作后再调整。";
                }
                else if (row.builtBefore.Max() > 0 && row.correctionBaseline != null &&
                    AuthorMeshFold.SameGeometry(AuthorMeshFold.Capture(raw.sharedMesh), part.sharedMesh))
                {
                    var original = part.sharedMesh;
                    var trial = Instantiate(original);
                    bool keepProcessedTrial = false;
                    try
                    {
                        part.sharedMesh = trial;
                        Pose(0);
                        Action checkpoint = () => progress?.Invoke("修正实际姿势与相邻衣层 " + part.name, .935f);
                        var repair = AuthorFitClearance.Repair(rig, part, builtBody, checkpoint, EveryPose, layers: layers);
                        if (repair.LayerConflicts != null)
                            foreach (var peer in repair.LayerConflicts)
                            {
                                if (builtOutfit && peer.transform.IsChildOf(builtOutfit))
                                    row.clearancePeers.Add(Relative(peer.transform, builtOutfit));
                                else if (!builtOutfit)
                                {
                                    var earlier = built.parts.FirstOrDefault(pair => pair.Value == peer).Key;
                                    if (earlier) row.clearancePeers.Add(Relative(earlier.transform, outfit.transform));
                                }
                            }
                        if (repair.Steps == 0 && repair.LayerSummary != null) row.summary += " 构建后" + repair.LayerSummary.TrimStart();
                        var next = repair.Steps == 0 ? row.builtBefore : Counts(part);
                        var points = trial.vertices;
                        var candidate = raw.sharedMesh;
                        var faces = row.correctionBaseline.Indices.SelectMany(slot => slot).ToArray();
                        if (next.Sum() < row.builtBefore.Sum() && next.Select((n, i) => n <= row.builtBefore[i]).All(v => v) &&
                            AuthorFitClearance.Safe(row.correctionBaseline, trial, points, faces))
                        {
                            var previous = candidate.vertices;
                            candidate.vertices = points;
                            bool accepted = false;
                            try
                            {
                                var neutralHits = AuthorFitClearance.MeasureAuthored(authored, raw, body);
                                accepted = neutralHits <= row.after && AuthorFitClearance.Safe(row.correctionBaseline, candidate, points, faces);
                                if (accepted && !AuthorFitClearance.PreservesAuthoredLayers(authored, raw, body,
                                    authoredLayers.Where(r => r != raw).ToArray(), previous, points, checkpoint))
                                {
                                    accepted = false;
                                    row.summary += " 实际姿势的修形在写回时增加了原衣装姿势的交面，保留写回前的几何。";
                                }
                                if (accepted)
                                {
                                    var weights = Enumerable.Range(0, candidate.blendShapeCount).Select(raw.GetBlendShapeWeight).ToArray();
                                    AuthorFitShading.Transport(candidate, previous, points, faces);
                                    for (var i = 0; i < weights.Length; i++) raw.SetBlendShapeWeight(i, weights[i]);
                                    candidate.RecalculateBounds();
                                    AuthorSkinnedBounds.ExpandToPose(raw);
                                    // The build can have a separate mesh even when it has identical geometry.
                                    // Keep the corrected build copy for later pose and clothing-layer measurements.
                                    if (original != candidate)
                                    {
                                        owned.Add(trial);
                                        keepProcessedTrial = true;
                                    }
                                    row.builtAfter = next;
                                    row.builtCorrection = true;
                                    if (repair.LayerSummary != null) row.summary += " 构建后" + repair.LayerSummary.TrimStart();
                                }
                            }
                            finally { if (!accepted) candidate.vertices = previous; }
                        }
                    }
                    finally
                    {
                        if (!keepProcessedTrial)
                        {
                            part.sharedMesh = original;
                            DestroyImmediate(trial);
                        }
                        Pose(0);
                    }

                    if (!row.builtCorrection)
                    {
                        var affine = AuthorFitLimbClearance.Fit(authored, raw, body, part, builtBody, layers, Pose, row.builtBefore,
                            () => progress?.Invoke("核对衣片、身体和相邻衣层 " + part.name, .938f));
                        if (affine != null)
                        {
                            try
                            {
                                var fold = AuthorMeshFold.Compare(row.correctionBaseline, affine.Mesh);
                                if (fold.Turned + fold.Collapsed == 0)
                                {
                                    bool refined = affine.BlendedLimbs == 0 && AuthorFitLimbClearance.Refine(affine, row.correctionBaseline,
                                        authored, raw, body, rig, part, builtBody, layers, Pose,
                                        () => progress?.Invoke("复查局部交面 " + part.name, .94f));
                                    var weights = AuthorFitLimbClearance.ShapeWeights(raw);
                                    UnityEditor.EditorUtility.CopySerialized(affine.Mesh, raw.sharedMesh);
                                    AuthorFitLimbClearance.RestoreWeights(raw, weights);
                                    AuthorSkinnedBounds.ExpandToPose(raw);
                                    var visibleWeights = AuthorFitLimbClearance.ShapeWeights(part);
                                    part.sharedMesh = affine.ProcessedMesh;
                                    AuthorFitLimbClearance.RestoreWeights(part, visibleWeights);
                                    owned.Add(affine.ProcessedMesh);
                                    affine.ProcessedMesh = null;
                                    row.builtAfter = affine.Counts;
                                    row.builtCorrection = true;
                                    row.summary += affine.BlendedLimbs > 0
                                        ? $" 已按 {affine.BlendedLimbs} 处跨关节衣片的实际蒙皮权重调整松量，保留末端与形态帧。"
                                        : $" 已按 {affine.Segments} 个独立骨段调整衣片位置与宽度，保留形态帧。";
                                    if (refined) row.summary += " 已复查骨段调整后的残留，并在各姿势及衣层保护下局部避让。";
                                }
                            }
                            finally
                            {
                                DestroyImmediate(affine.Mesh);
                                if (affine.ProcessedMesh) DestroyImmediate(affine.ProcessedMesh);
                                Pose(0);
                            }
                        }
                    }
                }
                if (poseReliable && report.builtMenuVerified)
                {
                    var hand = AuthorFitGripReview.Refine(rig, authored, part, builtBody, raw, body, layers, Pose,
                        parents.Apply, () => progress?.Invoke("复核握拳、手部形态和衣层 " + part.name, .945f));
                    if (hand != null)
                    {
                        row.handChecks = hand.Checks;
                        row.handRestoredVertices = hand.RestoredVertices;
                        if (hand.ProcessedMesh)
                        {
                            owned.Add(hand.ProcessedMesh);
                            row.builtAfter = hand.BodyCounts;
                            row.builtCorrection = true;
                        }
                        if (row.handChecks.Any(check => check.after != 0))
                        {
                            row.needsReview = true;
                            report.status = "NeedsReview";
                        }
                    }
                }
                bool boundsReliable = AuthorFitBuiltReview.SameBoundsBasis(raw, authoredAvatar.transform, part, copy.transform);
                if (!boundsReliable)
                {
                    row.needsReview = true;
                    report.status = "NeedsReview";
                    row.summary += " 无法唯一对应构建前后的蒙皮根骨，请复核动作中的可见范围。";
                }
                else if (AuthorSkinnedBounds.ExpandToSampledPoses(raw, part, EveryPose))
                    row.summary += " 已保存四个构建姿势的蒙皮可见范围。";
                if (poseReliable && boundsReliable && Visible(raw) && Visible(body) && row.correctionBaseline != null)
                    editable.Add(row.path, (row, raw, part));
            }

            if (report.builtMenuVerified)
            {
                var refined = new HashSet<string>();
                var pairs = editable.Values.Where(entry => entry.row.builtAfter.Any(n => n != 0))
                    .OrderByDescending(entry => entry.row.builtAfter.Sum())
                    .SelectMany(entry => entry.row.clearancePeers.OrderBy(name => name, StringComparer.Ordinal)
                        .Where(editable.ContainsKey).Select(path => (First: entry, Second: editable[path])))
                    .Where(pair => pair.First.part != pair.Second.part && pair.First.raw.sharedMesh != pair.Second.raw.sharedMesh)
                    .ToArray();
                for (int index = 0; index < pairs.Length; index++)
                {
                    var (entry, peer) = pairs[index];
                    var row = entry.row;
                    string path = peer.row.path;
                    if (refined.Contains(row.path) || refined.Contains(path) ||
                        !AuthorFitPairPatch.Part.Matches(entry.raw, entry.part) ||
                        !AuthorFitPairPatch.Part.Matches(peer.raw, peer.part)) continue;
                    string step = $"协同检查衣片 {index + 1}/{pairs.Length} · {entry.part.name} 与 {peer.part.name}";
                    float fraction = .946f + .005f * (index + 1) / pairs.Length;
                    Action checkpoint = () => progress?.Invoke(step, fraction);
                    checkpoint();
                    using (var first = new AuthorFitPairPatch.Part(entry.raw, entry.part, row.correctionBaseline, row.handChecks))
                    using (var second = new AuthorFitPairPatch.Part(peer.raw, peer.part, peer.row.correctionBaseline, peer.row.handChecks))
                    {
                        var patch = AuthorFitPairPatch.Search(rig, authored, first, second, builtBody, body,
                            clothingLayers, authoredLayers, Pose, parents.Apply, checkpoint);
                        if (patch == null)
                        {
                            row.summary += " 与 " + path + " 的协同调整未通过逐姿复核。";
                            continue;
                        }
                        var firstGrip = patch.FirstGrip?.UpdateReport(row.handChecks);
                        var secondGrip = patch.SecondGrip?.UpdateReport(peer.row.handChecks);
                        first.Prepare(patch.First);
                        second.Prepare(patch.Second);
                        first.Keep(owned);
                        second.Keep(owned);
                        row.builtAfter = patch.FirstCounts;
                        peer.row.builtAfter = patch.SecondCounts;
                        row.builtCorrection = peer.row.builtCorrection = true;
                        if (firstGrip != null) row.handChecks = firstGrip;
                        if (secondGrip != null) peer.row.handChecks = secondGrip;
                        row.summary += " 已与 " + path + " 协同调整接触区。两层交面 " + string.Join(" / ", patch.PairCounts) + "。";
                        peer.row.summary += " 已与 " + row.path + " 协同调整接触区。";
                        refined.Add(row.path);
                        refined.Add(path);
                    }
                    AuthorSkinnedBounds.ExpandToSampledPoses(entry.raw, entry.part, EveryPose);
                    AuthorSkinnedBounds.ExpandToSampledPoses(peer.raw, peer.part, EveryPose);
                }
            }
            var originalLayers = AuthorFitLayerClearance.VisibleLayers(VisibleOriginalLayers(
                copy.GetComponentsInChildren<Renderer>(true), builtOutfit, builtBody, ownedParts));
            AuthorFitBuiltReview.RecordOriginalLayerContacts(report, copy.transform, reviewed, originalLayers, Pose,
                () => progress?.Invoke("复核同穿的本体原有部件", .952f));
            foreach (var row in report.parts.Where(row => row.builtAfter != null))
            {
                if (row.builtAfter.Any(n => n != 0)) { row.needsReview = true; report.status = "NeedsReview"; }
                row.summary += " 构建后身体交面 " + string.Join(" / ", row.builtAfter) + "。";
            }
        }
    }
}
