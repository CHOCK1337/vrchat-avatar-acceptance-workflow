
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorGarmentFitReportReview
    {
        internal static AuthorGarmentFitBuild.FitReport Load(GameObject candidate, out string message)
        {
            message = null;
            try { return Load(candidate, new HashSet<GameObject>()); }
            catch (InvalidOperationException error) { message = error.Message; }
            catch (ArgumentException) { message = "无法读取这份适配或鞋头记录，可直接手动打开候选。"; }
            return null;
        }

        static AuthorGarmentFitBuild.FitReport Load(GameObject candidate, HashSet<GameObject> visited)
        {
            if (!candidate || !EditorUtility.IsPersistent(candidate)) return null;
            var path = AssetDatabase.GetAssetPath(candidate);
            if (AssetDatabase.LoadMainAssetAtPath(path) != candidate) return null;
            if (!visited.Add(candidate))
                throw new InvalidOperationException("鞋头记录的源候选形成循环，可直接手动打开候选。");

            var folder = Path.GetDirectoryName(path).Replace('\\', '/');
            var text = AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/" + AuthorGarmentFitBuild.ReportName);
            if (text)
            {
                var report = JsonUtility.FromJson<AuthorGarmentFitBuild.FitReport>(text.text);
                if (Matches(candidate, report) && report.parts != null && report.parts.All(part => part != null) && report.notes != null)
                    return report;
                throw new InvalidOperationException("当前报告与候选身份不匹配。请选择报告对应的 Prefab，或手动打开候选。");
            }

            var receipt = AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/" + AuthorToeCoverageVariant.Receipt);
            if (!receipt) return null;
            var coverage = JsonUtility.FromJson<AuthorToeCoverageVariant.Record>(receipt.text);
            if (coverage == null) throw new ArgumentException("Missing footwear record.");
            if (!coverage.verified) return null;
            if (string.IsNullOrEmpty(coverage.previewId) ? coverage.preview != path : coverage.previewId != AuthorAssets.ObjectId(candidate))
                throw new InvalidOperationException("鞋头记录与所选 Prefab 不匹配，可直接手动打开候选。");

            var source = string.IsNullOrEmpty(coverage.sourceId)
                ? AssetDatabase.LoadAssetAtPath<GameObject>(coverage.source)
                : AuthorAssets.Resolve(coverage.sourceId) as GameObject;
            if (!source) throw new InvalidOperationException("找不到鞋头记录对应的源候选，可直接手动打开当前候选。");
            var original = Load(source, visited);
            return original == null || original.status == "Manual" ? null : CarryFitBindings(candidate, source, original, coverage);
        }

        static AuthorGarmentFitBuild.FitReport CarryFitBindings(GameObject candidate, GameObject source,
            AuthorGarmentFitBuild.FitReport report, AuthorToeCoverageVariant.Record coverage)
        {
            InvalidOperationException Unverified(string path) =>
                new InvalidOperationException("无法确认鞋头修正前后的网格绑定「" + path + "」。请在当前候选手动定位。");
            if (coverage.layers == null || coverage.layers.Count == 0) throw Unverified(report.targetBody);
            var replacements = new Dictionary<string, Mesh>(StringComparer.Ordinal);
            foreach (var layer in coverage.layers)
            {
                if (layer?.path == null || replacements.ContainsKey(layer.path)) throw Unverified(layer?.path);
                var original = At(source.transform, layer.path);
                var current = At(candidate.transform, layer.path);
                if (!original || !current || AuthorAssets.ObjectId(original.sharedMesh) != layer.sourceMesh)
                    throw Unverified(layer.path);
                var expected = layer.unchanged ? original.sharedMesh : string.IsNullOrEmpty(layer.markedMeshId)
                    ? AssetDatabase.LoadAssetAtPath<Mesh>(layer.markedMesh) : AuthorAssets.Resolve(layer.markedMeshId) as Mesh;
                if (!expected || current.sharedMesh != expected) throw Unverified(layer.path);
                replacements.Add(layer.path, expected);
            }

            Mesh Expected(string path, Mesh original) => replacements.TryGetValue(path, out var replacement) ? replacement : original;
            var originalBody = At(source.transform, report.targetBody);
            var body = At(candidate.transform, report.targetBody);
            if (!originalBody || !body || body.sharedMesh != Expected(report.targetBody, originalBody.sharedMesh) ||
                (string.IsNullOrEmpty(report.targetBodyMeshId) ? !replacements.ContainsKey(report.targetBody)
                    : report.targetBodyMeshId != AuthorAssets.ObjectId(originalBody.sharedMesh)))
                throw Unverified(report.targetBody);

            var inspectable = report.parts.Where(part => CanOpen(report, part)).ToArray();
            if (inspectable.Length == 0) return null;
            foreach (var part in inspectable)
            {
                var binding = Resolve(source, report, part);
                var path = AnimationUtility.CalculateTransformPath(binding.garment.transform, source.transform);
                var current = At(candidate.transform, path);
                if (!current || current.sharedMesh != Expected(path, binding.garment.sharedMesh)) throw Unverified(path);
                part.meshAsset = AssetDatabase.GetAssetPath(current.sharedMesh);
                part.candidateMeshId = AuthorAssets.ObjectId(current.sharedMesh);
                part.recheckPose = true;
                part.needsReview = true;
                part.before = part.after = -1;
                part.builtBefore = part.builtAfter = null;
                part.originalLayerContacts = null;
                part.handChecks = null;
                part.handRestoredVertices = 0;
                part.summary = "沿用已核对的衣片绑定。打开当前候选的姿势以重新测量。";
            }

            report.preview = AssetDatabase.GetAssetPath(candidate);
            report.previewId = AuthorAssets.ObjectId(candidate);
            report.targetBodyMeshId = AuthorAssets.ObjectId(body.sharedMesh);
            report.status = "NeedsReview";
            foreach (var part in inspectable) Resolve(candidate, report, part);
            if (!report.notes.Contains(PriorFitNotes)) report.notes.Insert(0, PriorFitNotes);
            return report;
        }

        const string PriorFitNotes = "以下装配说明保留自鞋头修正前的记录。当前候选的交面和手势需重新测量。";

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

        internal static bool HasPoseCounts(AuthorGarmentFitBuild.PartReport part)
            => part?.builtAfter?.Length == AuthorFitBuiltReview.PoseNames.Length;

        internal static bool CanOpen(AuthorGarmentFitBuild.FitReport report, AuthorGarmentFitBuild.PartReport part)
            => report.status != "Manual" && (part?.recheckPose == true || HasPoseCounts(part));

        internal static AuthorGarmentFitBuild.OriginalLayerContact DescribeOriginalLayer(
            Transform root, Renderer renderer, long[] crossings = null)
        {
            var mesh = AuthorSurfaceIntersection.MeshOf(renderer);
            return new AuthorGarmentFitBuild.OriginalLayerContact {
                path = AnimationUtility.CalculateTransformPath(renderer.transform, root),
                meshId = EditorUtility.IsPersistent(mesh) ? AuthorAssets.ObjectId(mesh) : "",
                crossings = crossings
            };
        }

        internal static Renderer ResolveOriginalLayer(Transform root, Renderer[] available,
            AuthorGarmentFitBuild.OriginalLayerContact contact)
        {
            var mesh = AuthorAssets.Resolve(contact.meshId) as Mesh;
            if (!mesh) throw new InvalidOperationException("原有部件的网格已改变，请在当前预览手动选择。");
            var nodes = AuthorReviewLocations.Find(root, contact.path, out var match);
            if (match == ReviewLocationMatch.Ambiguous)
                throw new InvalidOperationException("原有部件有同名路径，请在当前预览手动选择。");
            var candidates = available.Where(layer => AuthorSurfaceIntersection.MeshOf(layer) == mesh &&
                (match != ReviewLocationMatch.Exact || layer.transform == nodes[0])).ToArray();
            if (candidates.Length != 1)
                throw new InvalidOperationException("当前穿搭无法唯一确认原有部件，请在预览中手动选择。");
            return candidates[0];
        }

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

        internal static (Transform outfit, SkinnedMeshRenderer body, SkinnedMeshRenderer[] owned,
            Dictionary<SkinnedMeshRenderer, SkinnedMeshRenderer> parts) ResolveBuilt(
            Transform source, Transform sourceOutfit, SkinnedMeshRenderer sourceBody, Transform built)
        {
            var path = AnimationUtility.CalculateTransformPath(sourceOutfit, source);
            var roots = AuthorReviewLocations.Find(built, path, out var match);
            var body = At(built, AnimationUtility.CalculateTransformPath(sourceBody.transform, source));
            if (!body || match == ReviewLocationMatch.Ambiguous)
                throw new InvalidOperationException("构建后无法唯一定位衣装或身体，请在预览中指定实际部件。");

            var originals = sourceOutfit.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (match == ReviewLocationMatch.Exact)
            {
                var root = roots[0];
                if (body.transform.IsChildOf(root))
                    throw new InvalidOperationException("构建后衣装和身体的归属冲突，请在预览中指定实际部件。");
                var byPath = originals.ToDictionary(part => part,
                    part => At(root, AnimationUtility.CalculateTransformPath(part.transform, sourceOutfit)));
                var moved = originals.Where(part => !byPath[part] && part.sharedMesh).ToArray();
                if (moved.Length > 0)
                {
                    var sourceUsers = source.GetComponentsInChildren<SkinnedMeshRenderer>(true).ToLookup(part => part.sharedMesh);
                    var candidateUsers = built.GetComponentsInChildren<SkinnedMeshRenderer>(true).ToLookup(part => part.sharedMesh);
                    foreach (var part in moved)
                    {
                        var mesh = part.sharedMesh;
                        if (sourceUsers[mesh].Count() != 1 || candidateUsers[mesh].Count() != 1) continue;
                        var relocated = candidateUsers[mesh].Single();
                        if (relocated != body && !byPath.ContainsValue(relocated)) byPath[part] = relocated;
                    }
                }
                var owned = root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                    .Concat(byPath.Values.Where(part => part)).Distinct().ToArray();
                return (root, body, owned, byPath);
            }

            // Some build plugins flatten the outfit. Exact mesh references must prove membership
            // for the entire renderer set on both sides. Generated names play no part.
            if (originals.Length == 0 || sourceOutfit.GetComponentsInChildren<Renderer>(true).Length != originals.Length)
                throw new InvalidOperationException("衣装层级在构建后已改变，部分渲染器无法按网格确认归属。请手动复核。");
            var originalUsers = source.GetComponentsInChildren<SkinnedMeshRenderer>(true).ToLookup(part => part.sharedMesh);
            var builtUsers = built.GetComponentsInChildren<SkinnedMeshRenderer>(true).ToLookup(part => part.sharedMesh);
            var parts = new Dictionary<SkinnedMeshRenderer, SkinnedMeshRenderer>();
            foreach (var original in originals)
            {
                var mesh = original.sharedMesh;
                if (!mesh || originalUsers[mesh].Count() != 1 || builtUsers[mesh].Count() != 1 || builtUsers[mesh].First() == body)
                    throw new InvalidOperationException("衣装层级在构建后已改变，无法唯一对应网格「" + original.name + "」。请手动复核。");
                parts.Add(original, builtUsers[mesh].First());
            }
            return (null, body, parts.Values.ToArray(), parts);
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
