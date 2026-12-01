
using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorGarmentFitReportReview
    {
        internal static bool Matches(GameObject candidate, AuthorGarmentFitBuild.FitReport report)
        {
            if (!candidate || report == null || !EditorUtility.IsPersistent(candidate)) return false;
            var path = AssetDatabase.GetAssetPath(candidate);
            if (AssetDatabase.LoadMainAssetAtPath(path) != candidate) return false;
            return !string.IsNullOrEmpty(report.previewId)
                ? AuthorAssets.ObjectId(candidate) == report.previewId
                : string.Equals(path, report.preview, StringComparison.Ordinal);
        }

        internal static SkinnedMeshRenderer At(Transform root, string path)
        {
            var hits = AuthorReviewLocations.Find(root, path, out var match);
            if (match != ReviewLocationMatch.Exact) return null;
            var parts = hits[0].GetComponents<SkinnedMeshRenderer>();
            return parts.Length == 1 && parts[0].sharedMesh ? parts[0] : null;
        }

        internal static bool CanOpen(AuthorGarmentFitBuild.FitReport report, AuthorGarmentFitBuild.PartReport part)
            => report.status != "Manual" && part?.builtAfter?.Length == AuthorFitBuiltReview.PoseNames.Length;

        internal static (SkinnedMeshRenderer garment, SkinnedMeshRenderer body, Transform outfit) Resolve(GameObject candidate,
            AuthorGarmentFitBuild.FitReport report, AuthorGarmentFitBuild.PartReport part)
        {
            if (!Matches(candidate, report))
                throw new InvalidOperationException("报告与所选候选不对应。请选回报告对应的 Prefab。");
            if (!CanOpen(report, part))
                throw new InvalidOperationException("这一行没有完整的构建姿势记录。可打开候选手动指定两层网格。");
            var body = At(candidate.transform, report.targetBody);
            if (!body || (!string.IsNullOrEmpty(report.targetBodyMeshId) &&
                AuthorAssets.ObjectId(body.sharedMesh) != report.targetBodyMeshId))
                throw new InvalidOperationException("记录的身体已改变或有同名部件。可在当前候选里手动选择身体。");

            Mesh oldMesh = string.IsNullOrEmpty(part.candidateMeshId) && !string.IsNullOrEmpty(part.meshAsset)
                ? AssetDatabase.LoadAssetAtPath<Mesh>(part.meshAsset) : null;
            bool RecordedMesh(Mesh mesh) => mesh && (!string.IsNullOrEmpty(part.candidateMeshId)
                ? AuthorAssets.ObjectId(mesh) == part.candidateMeshId
                : oldMesh && mesh == oldMesh);
            // A legacy report contains generated mesh assets but lacks the outfit root. Locate the
            // unique owner from that reference, then require the exact recorded path in its branch.
            var candidates = candidate.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(r => r != body && RecordedMesh(r.sharedMesh)).ToArray();
            if (candidates.Length != 1)
                throw new InvalidOperationException("候选中无法唯一核对记录的衣片网格。可在预览中手动指定衣片。");
            var selected = candidates[0];
            var outfit = selected.transform;
            while (outfit.parent && outfit.parent != candidate.transform) outfit = outfit.parent;
            var declaredRoot = AuthorReviewLocations.Find(candidate.transform, outfit.name, out var rootMatch);
            if (outfit == candidate.transform || outfit.parent != candidate.transform ||
                rootMatch != ReviewLocationMatch.Exact || declaredRoot[0] != outfit ||
                (!string.IsNullOrEmpty(report.outfitPath) && outfit.name != report.outfitPath) ||
                At(outfit, part.path) != selected || body.transform.IsChildOf(outfit))
                throw new InvalidOperationException("衣片路径已改变或有同名部件。可打开候选手动定位。");
            return (selected, body, outfit);
        }

        internal static int MenuIndex(string[] routes, string recorded)
        {
            var hits = Enumerable.Range(0, routes.Length).Where(i => routes[i] == recorded).ToArray();
            if (hits.Length != 1)
                throw new InvalidOperationException("当前构建无法唯一定位记录的换装开关。可打开构建预览手动切换。");
            return hits[0];
        }
    }
}
