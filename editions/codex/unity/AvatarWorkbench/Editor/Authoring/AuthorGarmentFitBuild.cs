using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorGarmentFitBuild
    {
        internal const string DefaultFolder = AuthorAssets.Root + "/GarmentFits";
        internal const string ReportName = "FitReport.json";

        [Serializable]
        internal sealed class FitReport
        {
            public int version = 2;
            public string previewId, outfitPath, targetBodyMeshId;
            public string status, sourceAvatar, targetAvatar, garment, sourceBody, targetBody, preview;
            public string sourceAvatarId, targetAvatarId, garmentId;
            public string menuMode, menuLabel;
            public bool builtMenuVerified;
            public int physicsReferences, reboundPhysicsReferences;
            public int physicsMenuManaged, physicsMenuReview;
            public List<string> notes = new List<string>();
            public List<PartReport> parts = new List<PartReport>();
            public List<SourceShape> sourceBodyWeights = new List<SourceShape>();
            public List<WearRule> sourceWearRules = new List<WearRule>();
        }

        [Serializable]
        internal sealed class PartReport
        {
            public string path, sourceMesh, meshAsset, candidateMeshId, summary;
            public long before = -1, after = -1;
            public long[] builtBefore, builtAfter;
            public bool builtCorrection;
            public OriginalLayerContact[] originalLayerContacts;
            public HandCheck[] handChecks;
            public int handRestoredVertices;
            [NonSerialized] internal AuthorMeshFold.Snapshot correctionBaseline;
            [NonSerialized] internal readonly HashSet<string> clearancePeers = new HashSet<string>();
            public int turned, collapsed, shapeCount, targetBoneSlots, garmentBoneSlots;
            public bool needsReview, recheckPose;
        }

        [Serializable] internal sealed class OriginalLayerContact
        {
            public string path, meshId;
            public long[] crossings;
        }

        [Serializable] internal sealed class HandCheck
        {
            public string pose, shape;
            public long before, after, leftBefore, leftAfter, rightBefore, rightAfter;
            public FingerCheck[] fingers;
        }

        [Serializable] internal sealed class FingerCheck
        {
            public string bone, label;
            public long before, after;
        }

        [Serializable] internal sealed class SourceShape
        {
            public string name;
            public float value;
        }

        [Serializable] internal sealed class WearRule
        {
            public string node, component, target, shape, localShape, operation;
            public string bindingStatus, mappedTarget, mappedShape, bindingReason;
            public bool enabled, inverted;
            public float value;
        }

        static void RecordSourceWear(SkinnedMeshRenderer body, GameObject garment, FitReport report)
        {
            if (body && body.sharedMesh)
                for (int i = 0; i < body.sharedMesh.blendShapeCount; i++)
                {
                    float value = body.GetBlendShapeWeight(i);
                    if (value != 0f) report.sourceBodyWeights.Add(new SourceShape { name = body.sharedMesh.GetBlendShapeName(i), value = value });
                }
            foreach (var component in garment.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (!component || component.GetType().Namespace != "nadena.dev.modular_avatar.core") continue;
                string type = component.GetType().Name;
                if (type != "ModularAvatarShapeChanger" && type != "ModularAvatarBlendshapeSync" && type != "ModularAvatarMeshCutter") continue;
                object Field(object item, string key) => WorkbenchGesturePreview.Member(item, key);
                bool sync = type == "ModularAvatarBlendshapeSync", cutter = type == "ModularAvatarMeshCutter";
                var entries = cutter ? new object[] { component } :
                    Field(component, sync ? "Bindings" : "Shapes") as System.Collections.IEnumerable;
                if (entries == null) continue;
                bool active = component.enabled;
                for (var t = component.transform; active && t; t = t.parent) active = t.gameObject.activeSelf;
                foreach (var entry in entries)
                {
                    var reference = Field(entry, sync ? "ReferenceMesh" : "Object");
                    report.sourceWearRules.Add(new WearRule {
                        node = PathOf(component, garment), component = type,
                        enabled = active,
                        inverted = Convert.ToBoolean(Field(component, "Inverted") ?? false),
                        target = Field(reference, "referencePath") as string,
                        shape = Field(entry, sync ? "Blendshape" : "ShapeName") as string,
                        localShape = sync ? Field(entry, "LocalBlendshape") as string : null,
                        operation = sync ? "Sync" : cutter ? "Cut/" + Field(component, "MultiMode") : Convert.ToString(Field(entry, "ChangeType")),
                        value = Convert.ToSingle(Field(entry, "Value") ?? 0f)
                    });
                }
            }
            if (body || report.sourceWearRules.Count > 0)
            {
                string weights = body ? "来源身体当前有 " + report.sourceBodyWeights.Count + " 个非零形态" : "未指定来源身体网格";
                if (report.sourceBodyWeights.Count > 0)
                    weights += "（" + string.Join("、", report.sourceBodyWeights.Take(3).Select(p => p.name + " = " + p.value.ToString("0.###"))) + "）";
                report.notes.Add(weights + "。来源衣装有 " + report.sourceWearRules.Count +
                    " 条 MA 形态或遮挡规则。围度初配使用中性身体；请在目标上确认原衣装需要的联动和遮挡。");
            }
        }

        internal static string Build(GameObject sourceAvatarPrefab, GameObject targetAvatarPrefab,
            GameObject garmentPrefab, string outputFolder, SkinnedMeshRenderer sourceBody = null,
            SkinnedMeshRenderer targetBody = null)
            => Generate(sourceAvatarPrefab, targetAvatarPrefab, garmentPrefab, outputFolder, sourceBody, targetBody, false);

        internal static string BuildInteractive(GameObject source, GameObject target, GameObject garment,
            string output, SkinnedMeshRenderer sourceBody, SkinnedMeshRenderer targetBody, Action<string, float> progress)
            => Generate(source, target, garment, output, sourceBody, targetBody, false, progress: progress);

        internal static string BuildManualCopy(GameObject targetAvatarPrefab, GameObject garmentPrefab,
            string outputFolder, string reason = null)
            => Generate(null, targetAvatarPrefab, garmentPrefab, outputFolder, null, null, true, reason);

        static bool IsRootAsset(GameObject input)
        {
            return input && PrefabUtility.IsPartOfPrefabAsset(input) &&
                AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GetAssetPath(input)) == input;
        }

        static string PathOf(Component part, GameObject root)
            => part ? AnimationUtility.CalculateTransformPath(part.transform, root.transform) : "";

        static SkinnedMeshRenderer BodyCopy(GameObject prefab, GameObject clone, SkinnedMeshRenderer selected)
        {
            if (!selected) return null;
            if (!selected.sharedMesh || !selected.transform.IsChildOf(prefab.transform))
                throw new InvalidOperationException("所选身体网格不属于对应本体，请重新选择。");
            string path = PathOf(selected, prefab);
            var nodes = AuthorReviewLocations.Find(clone.transform, path, out var match);
            var parts = nodes[0].GetComponents<SkinnedMeshRenderer>();
            if (match != ReviewLocationMatch.Exact || parts.Length != 1 || parts[0].sharedMesh != selected.sharedMesh)
                throw new InvalidOperationException("无法唯一映射所选身体网格：" + path);
            return parts[0];
        }

        static string NewFolder(string parent)
        {
            if (string.IsNullOrWhiteSpace(parent) || parent.Contains("\\") ||
                (parent != "Assets" && !parent.StartsWith("Assets/", StringComparison.Ordinal)) ||
                parent.Split('/').Any(s => s.Length == 0 || s == "." || s == ".." || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new ArgumentException("输出目录须位于当前工程 Assets 内。");
            AuthorAssets.Folder(parent);
            string proposed = AssetDatabase.GenerateUniqueAssetPath(parent + "/GarmentFit");
            string id = AssetDatabase.CreateFolder(parent, Path.GetFileName(proposed));
            if (string.IsNullOrEmpty(id)) throw new IOException("无法创建候选目录。");
            return AssetDatabase.GUIDToAssetPath(id);
        }

        static void Unpack(GameObject obj)
        {
            PrefabUtility.UnpackPrefabInstance(obj, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        }

        static string Generate(GameObject source, GameObject target, GameObject garment, string output,
            SkinnedMeshRenderer sourceBody, SkinnedMeshRenderer targetBody, bool manual, string reason = null,
            Action<string, float> progress = null)
        {
            if (!IsRootAsset(target) || !IsRootAsset(garment) || target == garment || !AuthorBridge.HasMesh(garment) || AuthorBridge.IsAvatar(garment))
                throw new ArgumentException("选择工程中的目标本体和独立衣装 Prefab 或模型资产。");
            if (!manual && (!IsRootAsset(source) || source == garment))
                throw new ArgumentException("请选择工程中该衣装原本适配的源本体。");
            if (!manual)
            {
                var missing = garment.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => !r.sharedMesh)
                    .Select(r => string.IsNullOrEmpty(PathOf(r, garment)) ? r.name : PathOf(r, garment)).ToArray();
                if (missing.Length > 0)
                    throw new InvalidOperationException("来源衣装缺少蒙皮网格：" + string.Join("、", missing) +
                        "。请在源衣装副本中重新指派对应网格，或创建手动接手副本继续。");
            }
            var report = new FitReport { sourceAvatar = AuthorAssets.AssetPath(source), targetAvatar = AuthorAssets.AssetPath(target),
                sourceAvatarId = AuthorAssets.ObjectId(source), targetAvatarId = AuthorAssets.ObjectId(target), garmentId = AuthorAssets.ObjectId(garment),
                garment = AuthorAssets.AssetPath(garment), sourceBody = PathOf(sourceBody, source), targetBody = PathOf(targetBody, target) };
            RecordSourceWear(sourceBody, garment, report);
            var scene = EditorSceneManager.NewPreviewScene();
            var meshes = new List<Mesh>();
            string folder = null;
            bool done = false;
            try
            {
                var dst = (GameObject)PrefabUtility.InstantiatePrefab(target, scene);
                // The candidate owns its complete hierarchy: auxiliary bones, physics references and
                // mesh overrides must serialize across the original nested prefab boundaries.
                Unpack(dst);
                var dstBody = BodyCopy(target, dst, targetBody);
                var outfit = (GameObject)PrefabUtility.InstantiatePrefab(garment, dst.transform);
                Unpack(outfit);
                report.outfitPath = PathOf(outfit.transform, dst);
                report.targetBodyMeshId = dstBody ? AuthorAssets.ObjectId(dstBody.sharedMesh) : "";
                if (dst.transform.Cast<Transform>().Count(c => c.name == outfit.name) > 1)
                {
                    if (!manual) throw new InvalidOperationException("目标已有同名衣装根节点 " + outfit.name + "。请创建手动副本，核对重复衣装和菜单路径。");
                    report.notes.Add("目标已有同名衣装根节点。请在手动副本中核对层级和所有引用路径。");
                }
                if (manual)
                {
                    report.status = "Manual";
                    report.notes.Add(string.IsNullOrEmpty(reason) ? "保留原衣装形状和装配，等待作者手动适配。" : reason);
                    foreach (var r in outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh))
                        r.sharedMesh = ManualMesh(r.sharedMesh, r, outfit, meshes, report);
                    foreach (var f in outfit.GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh))
                        f.sharedMesh = ManualMesh(f.sharedMesh, f, outfit, meshes, report);
                }
                else
                {
                    var src = (GameObject)PrefabUtility.InstantiatePrefab(source, scene);
                    var srcBody = BodyCopy(source, src, sourceBody);
                    try { Fit(src, dst, outfit, garment, srcBody, dstBody, meshes, report, progress); }
                    catch (Exception error) when (!(error is OperationCanceledException))
                    {
                        throw new InvalidOperationException(garment.name + "（" + source.name + " → " + target.name +
                            "）需要复核：" + error.Message, error);
                    }
                }
                progress?.Invoke("保存候选副本", .956f);
                folder = NewFolder(output);
                for (int i = 0; i < meshes.Count; i++)
                {
                    progress?.Invoke("保存衣片 " + report.parts[i].path, .956f + .034f * i / meshes.Count);
                    string path = folder + "/Part-" + (i + 1).ToString("000") + ".asset";
                    AssetDatabase.CreateAsset(meshes[i], path);
                    if (AssetDatabase.LoadAssetAtPath<Mesh>(path) != meshes[i])
                        throw new IOException("无法保存候选衣片网格：" + report.parts[i].path);
                    report.parts[i].meshAsset = path;
                    report.parts[i].candidateMeshId = AuthorAssets.ObjectId(meshes[i]);
                }
                if (!manual) AuthorFitFxReturn.Repair(dst, outfit, folder, report, progress);
                report.preview = folder + "/Preview.prefab";
                AuthorBridge.Save(dst, report.preview);
                report.previewId = AuthorAssets.ObjectId(AssetDatabase.LoadAssetAtPath<GameObject>(report.preview));
                string reportPath = folder + "/" + ReportName;
                File.WriteAllText(reportPath, JsonUtility.ToJson(report, true));
                AssetDatabase.ImportAsset(reportPath, ImportAssetOptions.ForceSynchronousImport);
                if (!AssetDatabase.LoadAssetAtPath<GameObject>(report.preview) || !AssetDatabase.LoadAssetAtPath<TextAsset>(reportPath))
                    throw new IOException("候选预览或适配报告未能重新载入。");
                done = true;
                return report.preview;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                foreach (var mesh in meshes)
                    if (mesh && !EditorUtility.IsPersistent(mesh)) Object.DestroyImmediate(mesh);
                if (!done && folder != null && AssetDatabase.IsValidFolder(folder))
                    if (!AssetDatabase.DeleteAsset(folder)) Debug.LogError("请手动清理本次未完成的候选目录：" + folder);
            }
        }

        static Mesh ManualMesh(Mesh source, Component renderer, GameObject outfit, List<Mesh> meshes, FitReport report)
        {
            var copy = Object.Instantiate(source);
            copy.name = source.name;
            meshes.Add(copy);
            report.parts.Add(new PartReport { path = PathOf(renderer, outfit), sourceMesh = AuthorAssets.ObjectId(source),
                needsReview = true, summary = "已复制原网格，等待手动适配。" });
            return copy;
        }

        static Transform Mirror(Transform originalRoot, Transform original, Transform candidateRoot)
        {
            string path = AnimationUtility.CalculateTransformPath(original, originalRoot);
            var from = AuthorReviewLocations.Find(originalRoot, path, out var a);
            var to = AuthorReviewLocations.Find(candidateRoot, path, out var b);
            return a == ReviewLocationMatch.Exact && b == ReviewLocationMatch.Exact && from[0] == original ? to[0] : null;
        }

        static void CheckPhysics(GameObject src, GameObject dst, GameObject sourceGarment, GameObject outfit, FitReport report)
        {
            var srcAsset = PrefabUtility.GetCorrespondingObjectFromSource(src);
            var srcAnimator = src.GetComponent<Animator>();
            var dstAnimator = dst.GetComponent<Animator>();
            var anchors = new Dictionary<Transform, Transform>();
            for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                var role = (HumanBodyBones)i;
                var a = srcAnimator.GetBoneTransform(role);
                var b = dstAnimator.GetBoneTransform(role);
                if (a && b) anchors.Add(a, b);
            }
            foreach (var component in outfit.GetComponentsInChildren<Component>(true))
            {
                if (!component) continue;
                string type = component.GetType().Name;
                if (!type.StartsWith("VRCPhysBone", StringComparison.Ordinal) &&
                    !(component is UnityEngine.Animations.IConstraint) &&
                    !(type.StartsWith("VRC", StringComparison.Ordinal) && type.EndsWith("Constraint", StringComparison.Ordinal))) continue;
                using (var data = new SerializedObject(component))
                {
                    var field = data.GetIterator();
                    while (field.Next(true))
                    {
                        if (field.propertyType != SerializedPropertyType.ObjectReference ||
                            field.propertyPath == "m_GameObject" || field.propertyPath == "m_CorrespondingSourceObject" ||
                            field.propertyPath == "m_PrefabInstance" || field.propertyPath == "m_PrefabAsset") continue;
                        Object reference = field.objectReferenceValue;
                        string owner = PathOf(component, outfit) + " / " + type + "." + field.propertyPath;
                        if (!reference && field.objectReferenceInstanceIDValue != 0)
                            throw new InvalidOperationException(owner + " 指向已缺失的物理引用。");
                        Transform node = reference is GameObject go ? go.transform : (reference as Component)?.transform;
                        if (!node) continue;
                        report.physicsReferences++;
                        if (node.IsChildOf(dst.transform)) continue;
                        Transform mapped = null;
                        if (node.IsChildOf(sourceGarment.transform))
                            mapped = Mirror(sourceGarment.transform, node, outfit.transform);
                        else
                        {
                            var sourceNode = node.IsChildOf(src.transform) ? node : srcAsset && node.IsChildOf(srcAsset.transform) ?
                                Mirror(srcAsset.transform, node, src.transform) : null;
                            for (var p = sourceNode; p; p = p.parent)
                                if (anchors.TryGetValue(p, out var anchor))
                                {
                                    mapped = Mirror(p, sourceNode, anchor);
                                    break;
                                }
                        }
                        Object replacement = null;
                        if (mapped && reference is GameObject) replacement = mapped.gameObject;
                        else if (mapped)
                        {
                            var components = mapped.GetComponents(reference.GetType());
                            if (node.GetComponents(reference.GetType()).Length == 1 && components.Length == 1) replacement = components[0];
                        }
                        if (!replacement)
                            throw new InvalidOperationException(owner + " 无法唯一重绑到目标：" + node.name + "。请在手动副本上指定对应对象。");
                        field.objectReferenceValue = replacement;
                        report.reboundPhysicsReferences++;
                        report.notes.Add(owner + " → " + PathOf(mapped, dst));
                    }
                    if (data.hasModifiedProperties) data.ApplyModifiedPropertiesWithoutUndo();
                }
            }
        }

        static void InstallWardrobe(GameObject avatar, GameObject outfit, FitReport report)
        {
            var itemType = AuthorBridge.Ma("ModularAvatarMenuItem");
            var installerType = AuthorBridge.Ma("ModularAvatarMenuInstaller");
            var toggleType = AuthorBridge.Ma("ModularAvatarObjectToggle");
            var parts = outfit.GetComponentsInChildren<Renderer>(true)
                .Where(r => r is SkinnedMeshRenderer || r is MeshRenderer).Select(r => r.transform).Distinct().ToArray();
            report.notes.Add("试穿时请在本体原菜单中关掉与新衣占同一区域的旧衣，现有衣装按原设置保留。");
            if (itemType == null || installerType == null || toggleType == null || !AuthorBridge.IsAvatar(avatar))
            {
                report.menuMode = "Manual";
                report.notes.Add("当前目标缺少 Modular Avatar 菜单组件或 VRChat Avatar Descriptor。可打开候选手动换装及配置开关。");
                return;
            }
            var coveredBy = new Dictionary<(Component item, bool selected), List<Transform>>();
            foreach (var toggle in outfit.GetComponentsInChildren(toggleType, true))
            {
                var owner = toggle.GetComponentInParent(itemType, true);
                bool inverted = Convert.ToBoolean(WorkbenchGesturePreview.Member(toggle, "Inverted"));
                using (var data = new SerializedObject(toggle))
                {
                    var entries = data.FindProperty("m_objects");
                    if (entries == null || !entries.isArray) continue;
                    for (int i = 0; i < entries.arraySize; i++)
                    {
                        var entry = entries.GetArrayElementAtIndex(i);
                        var reference = entry.FindPropertyRelative("Object");
                        var obj = reference?.FindPropertyRelative("targetObject")?.objectReferenceValue as GameObject;
                        if (!obj || !obj.transform.IsChildOf(outfit.transform)) continue;
                        // The author baseline mounts at "Outfit". This preview keeps the original garment name.
                        reference.FindPropertyRelative("referencePath").stringValue = PathOf(obj.transform, avatar);
                        if (!owner || !owner.transform.IsChildOf(outfit.transform)) continue;
                        bool? value = entry.FindPropertyRelative("Active")?.boolValue;
                        if (!value.HasValue || (value.Value && obj.activeSelf)) continue;
                        var key = (owner, !inverted != value.Value);
                        if (!coveredBy.TryGetValue(key, out var nodes)) coveredBy.Add(key, nodes = new List<Transform>());
                        nodes.Add(obj.transform);
                    }
                    if (data.hasModifiedProperties) data.ApplyModifiedPropertiesWithoutUndo();
                }
            }
            foreach (var pair in coveredBy)
            {
                var control = WorkbenchGesturePreview.Member(pair.Key.item, "Control");
                if (WorkbenchGesturePreview.Member(control, "type")?.ToString() != "Toggle" ||
                    !parts.All(p => pair.Value.Any(t => p.IsChildOf(t)))) continue;
                report.menuMode = "Existing";
                report.menuLabel = WorkbenchGesturePreview.Member(pair.Key.item, "label") as string;
                if (string.IsNullOrWhiteSpace(report.menuLabel)) report.menuLabel = pair.Key.item.name;
                report.notes.Add("保留覆盖整衣的原有菜单“" + report.menuLabel + "”，默认穿着状态沿用原设置。请在构建后切换核对。");
                return;
            }
            // A packaged SDK menu can control the outfit indirectly through a merged FX layer.
            // The connection must be verified on the built avatar; don't replace an authored switch.
            var sdkMenus = outfit.GetComponentsInChildren(installerType, true)
                .Select(c => WorkbenchGesturePreview.Member(c, "menuToAppend") as Object).Where(m => m && HasSdkToggle(m)).Distinct().ToArray();
            bool hasAuthoredFx = false;
            var mergeType = AuthorBridge.Ma("ModularAvatarMergeAnimator");
            if (mergeType != null)
            {
                var fxParameters = outfit.GetComponentsInChildren(mergeType, true)
                    .Select(c => WorkbenchGesturePreview.Member(c, "animator") as UnityEditor.Animations.AnimatorController)
                    .Where(controller => controller).SelectMany(controller => controller.parameters.Select(p => p.name)).ToList();
                hasAuthoredFx = outfit.GetComponentsInChildren(itemType, true).Any(item => {
                    var control = WorkbenchGesturePreview.Member(item, "Control");
                    var param = WorkbenchGesturePreview.Member(WorkbenchGesturePreview.Member(control, "parameter"), "name") as string;
                    return WorkbenchGesturePreview.Member(control, "type")?.ToString() == "Toggle" && !string.IsNullOrEmpty(param) && fxParameters.Contains(param);
                });
            }
            if (sdkMenus.Length > 0 || hasAuthoredFx)
            {
                report.menuMode = "ReviewExisting";
                report.notes.Add("保留原有菜单与 FX 绑定 " + string.Join("、", sdkMenus.Select(m => m.name)) + "。请在构建后切换核对整衣范围。");
                return;
            }
            if (parts.Any(r => r == outfit.transform) || !parts.Any(p => p.gameObject.activeInHierarchy) ||
                outfit.transform.Find(AuthorBridge.MenuNode))
            {
                report.menuMode = "Manual";
                report.notes.Add("衣装根节点带渲染器、所有款式均关闭或开关节点已占用。请在手动接手副本中核对整件衣装的可见范围。");
                return;
            }
            var labels = new HashSet<string>(WorkbenchGesturePreview.ReadMenu(avatar).Select(c => c.Name), StringComparer.Ordinal);
            foreach (var item in avatar.GetComponentsInChildren(itemType, true))
            {
                string label = WorkbenchGesturePreview.Member(item, "label") as string;
                labels.Add(string.IsNullOrWhiteSpace(label) ? item.name : label);
            }
            report.menuLabel = outfit.name;
            for (int suffix = 2; labels.Contains(report.menuLabel); suffix++) report.menuLabel = outfit.name + " (" + suffix + ")";
            var physicsHosts = OwnedPhysicsHosts(avatar, outfit, report);
            var animationHosts = OwnedAnimationHosts(avatar, outfit, physicsHosts, report);
            var contactHosts = OwnedContactHosts(avatar, outfit, report);
            AuthorBridge.InstallWardrobeToggle(outfit, report.menuLabel, physicsHosts.Concat(animationHosts).Concat(contactHosts));
            report.menuMode = "Generated";
            report.notes.Add("已添加整衣开关“" + report.menuLabel + "”，默认穿上。关闭时收起衣片，重新穿上沿用衣装各款式的设置。");
        }

        static bool HasSdkToggle(Object menu)
        {
            var pending = new Stack<Object>();
            var seen = new HashSet<Object>();
            pending.Push(menu);
            while (pending.Count > 0)
            {
                var next = pending.Pop();
                if (!next || !seen.Add(next) || !(WorkbenchGesturePreview.Member(next, "controls") is System.Collections.IEnumerable controls)) continue;
                foreach (var control in controls)
                {
                    var kind = WorkbenchGesturePreview.Member(control, "type")?.ToString();
                    if (kind == "Toggle" && !string.IsNullOrWhiteSpace(WorkbenchGesturePreview.Member(
                        WorkbenchGesturePreview.Member(control, "parameter"), "name") as string)) return true;
                    if (kind == "SubMenu") pending.Push(WorkbenchGesturePreview.Member(control, "subMenu") as Object);
                }
            }
            return false;
        }

        static void Fit(GameObject src, GameObject dst, GameObject outfit, GameObject sourceGarment,
            SkinnedMeshRenderer srcBody, SkinnedMeshRenderer dstBody, List<Mesh> meshes, FitReport report, Action<string, float> progress)
        {
            var dstAnimator = dst.GetComponent<Animator>();
            var outfitParts = outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (outfitParts.Length == 0) throw new InvalidOperationException("该衣装只有静态网格，请创建手动副本选择挂点。");
            if (outfit.GetComponentsInChildren<Transform>(true).Any(x => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(x.gameObject) > 0))
                throw new InvalidOperationException("衣装含缺失脚本。请补齐依赖，或创建手动副本核对组件。");
            var useCircumference = srcBody && dstBody;
            progress?.Invoke("读取两侧骨架与身体", 0f);
            var plan = AuthorGenericFit.Prepare(src.GetComponent<Animator>(), dstAnimator, outfit.transform,
                useCircumference ? srcBody : null, useCircumference ? dstBody : null);
            var fitted = new List<AuthorGenericFit.Part>(outfitParts.Length);
            foreach (var part in outfitParts)
            {
                progress?.Invoke("适配衣片 " + part.name, .05f + .3f * fitted.Count / outfitParts.Length);
                AuthorGenericFit.Part candidate;
                try { candidate = plan.Fit(part); }
                catch (Exception error) when (!(error is OperationCanceledException))
                {
                    throw new InvalidOperationException("衣片 " + PathOf(part, outfit) + "：" + error.Message, error);
                }
                meshes.Add(candidate.Mesh);
                fitted.Add(candidate);
                report.parts.Add(new PartReport { path = PathOf(part, outfit), sourceMesh = AuthorAssets.ObjectId(part.sharedMesh) });
            }
            progress?.Invoke("核对衣装附加骨、动骨与碰撞引用", .35f);
            plan.BindExtras();
            report.notes.AddRange(plan.Warnings);
            CheckPhysics(src, dst, sourceGarment, outfit, report);
            for (int i = 0; i < outfitParts.Length; i++) fitted[i].Bind(outfitParts[i]);
            RebindBodySync(src, dst, outfit, srcBody, dstBody, report);
            var clothingLayers = AuthorFitLayerClearance.VisibleLayers(outfit.transform);
            for (int i = 0; i < outfitParts.Length; i++)
            {
                var part = outfitParts[i];
                var row = report.parts[i];
                progress?.Invoke("检查衣片与目标身体 " + part.name, .35f + .55f * i / outfitParts.Length);
                row.correctionBaseline = fitted[i].PreserveLocalSkin ? null : AuthorMeshFold.Capture(part.sharedMesh);
                if (part.bones.Any(b => b && !b.IsChildOf(dst.transform)) || (part.rootBone && !part.rootBone.IsChildOf(dst.transform)))
                    throw new InvalidOperationException("衣片仍引用目标副本外的骨骼：" + row.path);
                var bones = part.bones;
                row.garmentBoneSlots = bones.Count(b => b && b.IsChildOf(outfit.transform));
                row.targetBoneSlots = bones.Count(b => b) - row.garmentBoneSlots;
                row.shapeCount = part.sharedMesh.blendShapeCount;
                if (fitted[i].PreserveLocalSkin)
                {
                    row.needsReview = true;
                    row.summary = "按作者挂点保留附件的基形、形态、骨权重和绑定矩阵。请在构建后检查挂点与实际控制。";
                    continue;
                }
                if (dstBody)
                {
                    Action checkpoint = null;
                    if (progress != null) checkpoint = () => progress("检查并调整穿插 " + part.name, .35f + .55f * i / outfitParts.Length);
                    AuthorFitClearance.Result check;
                    try
                    {
                        check = AuthorFitClearance.Repair(dstAnimator, part, dstBody, checkpoint,
                            layers: clothingLayers.Where(r => r != part).ToArray());
                    }
                    catch (Exception error) when (!(error is OperationCanceledException))
                    {
                        throw new InvalidOperationException("衣片 " + row.path + " 的穿插检查：" + error.Message, error);
                    }
                    row.before = check.Before;
                    row.after = check.After;
                    row.turned = check.Turned;
                    row.collapsed = check.Collapsed;
                    row.needsReview = check.NeedsReview;
                    row.summary = check.Summary;
                    if (check.LayerConflicts != null)
                        foreach (var peer in check.LayerConflicts.Where(r => r.transform.IsChildOf(outfit.transform)))
                            row.clearancePeers.Add(PathOf(peer, outfit));
                }
                else
                {
                    row.needsReview = true;
                    row.summary = "未指定身体网格，已完成骨架初配，请检查局部穿插。";
                }
            }
            AuthorBridge.ValidateSkinBindings(outfit);
            var toggles = AuthorObjectToggleBindings.Prepare(outfit, sourceGarment);
            if (toggles.BlocksCommit)
                throw new InvalidOperationException("衣装菜单引用无法唯一定位：" + string.Join("；", toggles.Issues.Select(x => x.path + " " + x.reason)));
            foreach (var issue in toggles.Issues) report.notes.Add(issue.path + " " + issue.reason);
            var rigid = outfit.GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh).ToArray();
            foreach (var f in rigid) report.notes.Add("静态附件保留原挂点和网格，需检查位置：" + PathOf(f, outfit));
            bool hasPlugins = outfit.GetComponentsInChildren<MonoBehaviour>(true).Any(c => c);
            if (hasPlugins) report.notes.Add("已保留衣装原有组件。请在编辑器构建中核对菜单、动骨及插件引用。");
            InstallWardrobe(dst, outfit, report);
            report.notes.Add("衣片表记录构建前两种姿势的身体交面。局部避让逐姿核对同穿搭的可见三角衣片，发现新增交面时尝试恢复对应顶点。FX、衣型与菜单可改变最终显示，请核对构建后的画面。");
            report.status = rigid.Length > 0 || toggles.Issues.Count > 0 || hasPlugins || report.menuMode == "Manual" ||
                report.menuMode == "ReviewExisting" || report.parts.Any(x => x.needsReview) ? "NeedsReview" : "Preview";
            AuthorFitBuiltReview.Apply(dst, outfit, dstBody, report, progress);
        }
    }
}
