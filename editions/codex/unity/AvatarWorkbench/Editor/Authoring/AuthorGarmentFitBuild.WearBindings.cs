using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorGarmentFitBuild
    {
        static void RebindBodySync(GameObject source, GameObject target, GameObject outfit,
            SkinnedMeshRenderer sourceBody, SkinnedMeshRenderer targetBody, FitReport report)
        {
            const string componentType = "ModularAvatarBlendshapeSync";
            var type = AuthorBridge.Ma(componentType);
            if (type == null || !sourceBody || !targetBody) return;

            string ReferencePath(Component renderer, GameObject avatar)
            {
                var path = PathOf(renderer, avatar);
                return path.Length != 0 ? path :
                    (string)AuthorBridge.Ma("AvatarObjectReference").GetField("AVATAR_ROOT").GetValue(null);
            }
            var sourcePath = ReferencePath(sourceBody, source);
            var targetPath = ReferencePath(targetBody, target);
            var originalSource = PrefabUtility.GetCorrespondingObjectFromSource(sourceBody.gameObject);

            foreach (var component in outfit.GetComponentsInChildren(type, true).OfType<MonoBehaviour>())
            {
                if (!component.enabled) continue;
                string node = PathOf(component, outfit);
                var localRenderer = component.GetComponent<SkinnedMeshRenderer>();
                var nodes = AuthorReviewLocations.Find(outfit.transform, node, out var location);
                using var serialized = new SerializedObject(component);
                var bindings = serialized.FindProperty("Bindings");
                for (int index = 0; index < bindings.arraySize; index++)
                {
                    var entry = bindings.GetArrayElementAtIndex(index);
                    var reference = entry.FindPropertyRelative("ReferenceMesh");
                    var referencePath = reference.FindPropertyRelative("referencePath");
                    var direct = reference.FindPropertyRelative("targetObject");
                    var originalObject = direct?.objectReferenceValue;
                    if (referencePath.stringValue != sourcePath ||
                        (originalObject && originalObject != originalSource && originalObject != sourceBody.gameObject))
                        continue;

                    var sourceKey = entry.FindPropertyRelative("Blendshape");
                    var local = entry.FindPropertyRelative("LocalBlendshape");
                    string key = sourceKey.stringValue;
                    string localKey = string.IsNullOrWhiteSpace(local.stringValue) ? key : local.stringValue;
                    var rows = report.sourceWearRules.Where(row => row.component == componentType && row.node == node &&
                        (string.IsNullOrWhiteSpace(row.localShape) ? row.shape : row.localShape) == localKey).ToArray();
                    string problem;
                    string replacement = MatchBodySyncKey(sourceBody.sharedMesh, targetBody.sharedMesh, key, out problem);
                    if (rows.Length != 1 || rows[0].shape != key || rows[0].target != sourcePath ||
                        location != ReviewLocationMatch.Exact || nodes[0] != component.transform ||
                        component.GetComponents<SkinnedMeshRenderer>().Length != 1 ||
                        !localRenderer || !localRenderer.sharedMesh || localRenderer.sharedMesh.GetBlendShapeIndex(localKey) < 0)
                        problem = "衣片形态或驱动无法唯一确认";

                    if (problem != null)
                    {
                        foreach (var row in rows.Where(row => row.shape == key && row.target == sourcePath))
                        {
                            row.bindingStatus = "NeedsReview";
                            row.bindingReason = problem;
                        }
                        report.notes.Add($"{node} / {localKey} 来源 {key} · {problem}。可打开候选检查 MA Blendshape Sync。");
                        continue;
                    }

                    referencePath.stringValue = targetPath;
                    if (direct != null) direct.objectReferenceValue = targetBody.gameObject;
                    sourceKey.stringValue = replacement;
                    if (replacement != key) local.stringValue = localKey;
                    rows[0].bindingStatus = "Rebound";
                    rows[0].mappedTarget = targetPath;
                    rows[0].mappedShape = replacement;
                    report.notes.Add($"{node} / {localKey} 已接到目标 {targetPath} / {replacement}。");
                }
                if (serialized.hasModifiedProperties) serialized.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        internal static string MatchBodySyncKey(Mesh source, Mesh target, string key, out string problem)
        {
            int sourceIndex = string.IsNullOrEmpty(key) ? -1 : source.GetBlendShapeIndex(key);
            if (sourceIndex < 0)
            {
                problem = "源身体网格缺少作者指定的形态";
                return null;
            }
            var matches = Enumerable.Range(0, target.blendShapeCount).Where(i =>
                string.Equals(target.GetBlendShapeName(i), key, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length != 1)
            {
                problem = matches.Length == 0 ? "目标身体没有同名形态" : "目标身体有多个同名形态";
                return null;
            }
            int targetIndex = matches[0];
            int frames = source.GetBlendShapeFrameCount(sourceIndex);
            if (frames != target.GetBlendShapeFrameCount(targetIndex) || Enumerable.Range(0, frames).Any(i =>
                source.GetBlendShapeFrameWeight(sourceIndex, i) != target.GetBlendShapeFrameWeight(targetIndex, i)))
            {
                problem = "两边形态的帧权重不同，请确认映射范围";
                return null;
            }
            problem = null;
            return target.GetBlendShapeName(targetIndex);
        }
    }
}
