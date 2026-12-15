using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        bool showWornShape;
        int wornShapeChoice = -1, wornPreviewIndex = -1;
        float wornWeight, wornPreviewOriginal;
        Bounds wornPreviewBounds;
        string wornShapeMessage;
        GameObject wornShapeVariant;

        bool WornShapePreviewActive => wornPreviewIndex >= 0;
        bool CanLinkWornShape => ReviewingReport && fitReport.builtMenuVerified && reportOpponent == reportBody &&
            reportGrip == 0 && previewDriveLabel == null && drivenTrial == null && localPatch == null && layerScan == null &&
            reportBody.sharedMesh && reportBody.sharedMesh.blendShapeCount != 0;

        void DrawWornShape()
        {
            if (!CanLinkWornShape) return;
            showWornShape = EditorGUILayout.Foldout(showWornShape, "穿脱联动本体形态", true);
            if (!showWornShape)
            {
                if (WornShapePreviewActive) RestoreWornShapePreview(true);
                return;
            }

            var mesh = reportBody.sharedMesh;
            if (wornShapeChoice < 0 || wornShapeChoice >= mesh.blendShapeCount)
            {
                wornShapeChoice = 0;
                wornWeight = reportBody.GetBlendShapeWeight(0);
            }
            var names = Enumerable.Range(0, mesh.blendShapeCount).Select(mesh.GetBlendShapeName).ToArray();
            int shape = EditorGUILayout.Popup("本体形态", wornShapeChoice, names);
            if (shape != wornShapeChoice)
            {
                RestoreWornShapePreview(true);
                wornShapeChoice = shape;
                wornWeight = reportBody.GetBlendShapeWeight(shape);
                wornShapeMessage = null;
            }
            float original = WornShapePreviewActive ? wornPreviewOriginal : reportBody.GetBlendShapeWeight(shape);
            var frameWeights = Enumerable.Range(0, mesh.GetBlendShapeFrameCount(shape))
                .Select(i => mesh.GetBlendShapeFrameWeight(shape, i)).Concat(new[] { 0f, 100f, original }).ToArray();
            wornWeight = EditorGUILayout.Slider("穿上时的值", wornWeight, frameWeights.Min(), frameWeights.Max());
            EditorGUILayout.LabelField(WornShapePreviewActive
                ? $"临时预览 {reportBody.GetBlendShapeWeight(shape):g4} · 当前原值 {original:g4}"
                : $"当前原值 {original:g4} · 保存时核对实际换装开关", EditorStyles.wordWrappedMiniLabel);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("试穿预览"))
                    RunWornShapeAction(() => PreviewWornBodyShape(names[shape], wornWeight));
                using (new EditorGUI.DisabledScope(!WornShapePreviewActive))
                    if (GUILayout.Button("恢复当前原值")) RestoreWornShapePreview(true);
            }
            if (GUILayout.Button("校验穿脱并另存候选"))
                RunWornShapeAction(() =>
                {
                    wornShapeVariant = SaveWornBodyShape(names[shape], wornWeight);
                    wornShapeMessage = "穿脱两轮均已通过，候选已另存。请打开候选核对原材质和动态。";
                });
            if (wornShapeVariant && GUILayout.Button("定位已保存的体型联动候选")) EditorGUIUtility.PingObject(wornShapeVariant);
            if (!string.IsNullOrEmpty(wornShapeMessage)) EditorGUILayout.HelpBox(wornShapeMessage, MessageType.Info);
        }

        void RunWornShapeAction(Action action)
        {
            wornShapeMessage = null;
            try { action(); }
            catch (Exception failure) { wornShapeMessage = failure.GetBaseException().Message; }
        }

        internal void PreviewWornBodyShape(string shape, float weight)
        {
            RequireWornShape(weight);
            int index = AuthorWornShape.ShapeIndex(reportBody, shape);
            AuthorSurfaceIntersectionWindow.PreviewChanging(copy);
            RestoreWornShapePreview(false);
            wornPreviewOriginal = reportBody.GetBlendShapeWeight(index);
            wornPreviewBounds = reportBody.localBounds;
            wornPreviewIndex = index;
            if (mode != 0 && mode != 3) mode = 0;
            reportBody.SetBlendShapeWeight(index, weight);
            AuthorSkinnedBounds.ExpandPreviewPose(reportBody);
            if (reportInspection) reportInspection.ClearFitCollider(copy);
            RefreshFrame();
        }

        void RestoreWornShapePreview(bool repaint)
        {
            if (!WornShapePreviewActive) return;
            AuthorSurfaceIntersectionWindow.PreviewChanging(copy);
            reportBody.SetBlendShapeWeight(wornPreviewIndex, wornPreviewOriginal);
            reportBody.localBounds = wornPreviewBounds;
            wornPreviewIndex = -1;
            if (reportInspection && reportGrip == 0 && reportOpponent == reportBody && reportOutfit)
                reportInspection.BindFitCollider(reportCandidate, fitReport, reportOutfit, reportGarment, reportBody, reportCandidateHash);
            if (repaint) RefreshFrame();
        }

        void RequireWornShape(float weight)
        {
            if (!CanLinkWornShape)
                throw new InvalidOperationException("请从已验证穿脱的衣片报告打开身体对照，并结束其他试修。");
            if (float.IsNaN(weight) || float.IsInfinity(weight))
                throw new InvalidOperationException("请输入有效的穿着形态值。");
        }

        static bool HasTriangleSurface(SkinnedMeshRenderer renderer)
        {
            var mesh = renderer.sharedMesh;
            return mesh && mesh.vertexCount > 0 && mesh.subMeshCount > 0 &&
                Enumerable.Range(0, mesh.subMeshCount).All(i => mesh.GetTopology(i) == MeshTopology.Triangles) &&
                Enumerable.Range(0, mesh.subMeshCount).Any(i => mesh.GetIndexCount(i) > 0);
        }

        internal GameObject SaveWornBodyShape(string shape, float desired)
        {
            RequireWornShape(desired);
            RestoreWornShapePreview(true);
            AuthorWornShape.ShapeIndex(reportBody, shape);
            var source = reportCandidate;
            var sourcePath = AssetDatabase.GetAssetPath(source);
            if (AssetDatabase.GetAssetDependencyHash(sourcePath) != reportCandidateHash)
                throw new InvalidOperationException("候选已改变。请重新打开衣片报告后再校验。");
            var (garment, body, outfit) = AuthorGarmentFitReportReview.Resolve(source, fitReport, reportPart);
            int rawIndex = AuthorWornShape.ShapeIndex(body, shape);
            string partPath = AnimationUtility.CalculateTransformPath(garment.transform, source.transform);
            string bodyPath = AnimationUtility.CalculateTransformPath(body.transform, source.transform);
            string outfitPath = AnimationUtility.CalculateTransformPath(outfit, source.transform);

            void Checkpoint(string phase, float progress)
            {
                if (EditorUtility.DisplayCancelableProgressBar("校验衣片体型联动", phase, progress))
                    throw new OperationCanceledException("校验已取消，可继续调整。");
            }

            (float[] values, string[] names, float[][] otherWeights, string[][] visibility, Dictionary<string, long[]> counts)
                SampleWornShape(GameObject input, SkinnedMeshRenderer rawGarment, SkinnedMeshRenderer rawBody,
                    Transform rawOutfit, float? originalWeight)
            {
                bool changing = originalWeight.HasValue;
                Checkpoint(changing ? "构建待保存候选" : "读取原候选的换装与形态", changing ? .5f : 0f);
                var worker = CreateInstance<AuthorFootwearReview>();
                try
                {
                    worker.Open(input, null, "复核穿脱形态");
                    if (!worker.copy) throw new InvalidOperationException(worker.error ?? "无法建立构建预览。");
                    var built = AuthorGarmentFitReportReview.ResolveBuilt(input.transform, rawOutfit, rawBody, worker.copy.transform);
                    if (!built.parts.TryGetValue(rawGarment, out var selected) || !selected)
                        throw new InvalidOperationException("构建后无法唯一定位联动衣片。请手动复核。");
                    int index = AuthorWornShape.ShapeIndex(built.body, shape);
                    if (!changing)
                    {
                        var driver = AuthorWornShape.AnimationDriving(input, rawBody, shape) ??
                            AuthorWornShape.AnimationDriving(worker.copy, built.body, shape);
                        if (driver != null)
                            throw new InvalidOperationException($"形态「{shape}」已由动画「{driver}」驱动。请在原动画中编辑。");
                    }
                    int toggle = AuthorGarmentFitReportReview.MenuIndex(worker.toggleNames ?? Array.Empty<string>(), fitReport.menuLabel);
                    var values = new float[4];
                    var others = new float[4][];
                    var visibility = new string[4][];
                    int[] shapeIndices = Enumerable.Range(0, built.body.sharedMesh.blendShapeCount).Where(i => i != index).ToArray();
                    var names = shapeIndices.Select(built.body.sharedMesh.GetBlendShapeName).ToArray();
                    for (int step = 0; step < values.Length; step++)
                    {
                        bool on = step % 2 != 0;
                        worker.SampleToggle(toggle, on ? 2 : 1);
                        if (selected.gameObject.activeInHierarchy != on || !Shown(built.body) ||
                            (on ? !Shown(selected) : built.owned.Any(Shown)))
                            throw new InvalidOperationException("指定衣片的物体没有随真实菜单启停。请核对换装开关的目标。");
                        values[step] = built.body.GetBlendShapeWeight(index);
                        others[step] = shapeIndices.Select(built.body.GetBlendShapeWeight).ToArray();
                        visibility[step] = worker.parts.Select((renderer, i) =>
                            worker.paths[i] + "|" + renderer.GetType().Name + "|" + Shown(renderer)).ToArray();
                    }
                    float off = originalWeight ?? values[0];
                    AuthorWornShape.VerifyMenuWeights(values, off, changing ? desired : off);
                    if (!changing && Mathf.Approximately(off, desired))
                        throw new InvalidOperationException("穿着值与现在的形态值相同。请先调整穿上时的值。");

                    var rig = worker.copy.GetComponent<Animator>();
                    var authored = input.GetComponent<Animator>();
                    if (!rig || !authored || !rig.isHuman || !authored.isHuman)
                        throw new InvalidOperationException("此候选缺少四姿势复核需要的人形骨架。");
                    var parents = new AuthorParentFollow(rig.transform);
                    var measured = new Dictionary<string, long[]>(StringComparer.Ordinal);
                    var pieces = fitReport.parts.Where(row => !string.IsNullOrEmpty(row.candidateMeshId) || !string.IsNullOrEmpty(row.meshAsset))
                        .Where(row => row.path != null).GroupBy(row => row.path, StringComparer.Ordinal)
                        .Where(rows => rows.Count() == 1).Select(rows => rows.First())
                        .Select(row => (row, raw: AuthorGarmentFitReportReview.At(rawOutfit, row.path)))
                        .Where(item => item.raw && (!string.IsNullOrEmpty(item.row.candidateMeshId)
                            ? AuthorAssets.ObjectId(item.raw.sharedMesh) == item.row.candidateMeshId
                            : AssetDatabase.GetAssetPath(item.raw.sharedMesh) == item.row.meshAsset))
                        .Where(item => built.parts.TryGetValue(item.raw, out var part) && Shown(part) &&
                            !parents.HasUnsampledParentFor(part) && HasTriangleSurface(part))
                        .Select(item => (item.row.path, part: built.parts[item.raw])).ToArray();
                    if (parents.HasUnsampledParentFor(built.body) || !HasTriangleSurface(built.body))
                        throw new InvalidOperationException("当前身体无法在构建姿势中取样。请在预览手动核对。");
                    foreach (var piece in pieces) measured.Add(piece.path, new long[AuthorFitBuiltReview.PoseNames.Length]);
                    var poseBase = rig.GetComponentsInChildren<Transform>(true)
                        .Select(t => (node: t, position: t.localPosition, rotation: t.localRotation)).ToArray();
                    for (int pose = 0; pose < AuthorFitBuiltReview.PoseNames.Length; pose++)
                    {
                        Checkpoint("复核 " + AuthorFitBuiltReview.PoseNames[pose], (changing ? .55f : .05f) + pose * .1f);
                        foreach (var t in poseBase) t.node.SetLocalPositionAndRotation(t.position, t.rotation);
                        AuthorFitBuiltReview.SetPose(rig, authored, pose, parents);
                        if (pieces.Length == 0) continue;
                        var count = new AuthorSurfaceIntersection.CountFrame(built.body, pieces.Select(p => (Renderer)p.part).ToArray())
                            .CaptureMoving();
                        for (int i = 0; i < pieces.Length; i++) measured[pieces[i].path][pose] = count(i, long.MaxValue);
                    }
                    return (values, names, others, visibility, measured);
                }
                finally { DestroyImmediate(worker); }
            }

            try
            {
                var baseline = SampleWornShape(source, garment, body, outfit, null);
                float original = baseline.values[0];
                return AuthorFitVariant.SaveGeometry(source, fitReport, "WornBodyShape", (clone, _, report) =>
                {
                    var rawBody = AuthorGarmentFitReportReview.At(clone.transform, bodyPath);
                    var rawGarment = AuthorGarmentFitReportReview.At(clone.transform, partPath);
                    var rawOutfit = clone.transform.Find(outfitPath);
                    if (!rawBody || rawBody.sharedMesh != body.sharedMesh || !rawGarment ||
                        rawGarment.sharedMesh != garment.sharedMesh || !rawOutfit ||
                        AuthorWornShape.ShapeIndex(rawBody, shape) != rawIndex)
                        throw new InvalidOperationException("候选副本的身体或衣片绑定已改变。请重新打开报告。");
                    var name = GameObjectUtility.GetUniqueNameForSibling(rawGarment.transform, "AW Worn Body Shape");
                    AuthorWornShape.Attach(rawGarment.transform, rawBody, clone, name, shape, desired);
                    var after = SampleWornShape(clone, rawGarment, rawBody, rawOutfit, original);
                    if (!baseline.names.SequenceEqual(after.names) ||
                        baseline.visibility.Where((state, i) => !state.SequenceEqual(after.visibility[i])).Any() ||
                        baseline.otherWeights.Where((weights, i) =>
                            weights.Where((value, j) => !Mathf.Approximately(value, after.otherWeights[i][j])).Any()).Any())
                        throw new InvalidOperationException("新联动改动了其他本体形态或部件的显示。原结果已保留。");

                    report.status = "NeedsReview";
                    foreach (var row in report.parts)
                    {
                        long[] counts = null;
                        row.recheckPose = row.path == null || !after.counts.TryGetValue(row.path, out counts);
                        row.needsReview |= row.recheckPose || counts.Any(n => n != 0);
                        row.builtBefore = row.path != null && baseline.counts.TryGetValue(row.path, out var before) ? before : null;
                        row.builtAfter = counts;
                        row.summary += row.recheckPose ? " 此联动需要重新测量当前衣片。" :
                            " 联动后身体交面 " + string.Join(" / ", counts) + "。";
                    }
                    Checkpoint("保存独立候选", .98f);
                }, $"衣片「{reportPart.path}」的真实菜单已两次验证形态「{shape}」脱下 {original:g4}、穿上 {desired:g4}。请复核原材质、衣层与动态。");
            }
            finally { EditorUtility.ClearProgressBar(); }
        }
    }
}
