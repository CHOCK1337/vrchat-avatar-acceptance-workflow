using System;
using System.Collections;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal sealed class AuthorFitLayerToggle
    {
        internal sealed class Readback
        {
            internal string[] RenderPaths, Menus;
            internal bool[][] Visible;
            internal bool[] Worn;
            internal int[] Targets;
        }

        readonly GameObject source;
        readonly AuthorGarmentFitBuild.FitReport report;
        readonly Hash128 sourceHash;
        readonly string menuPath, outfitPath;
        readonly string[] layerPaths;
        Readback original;
        internal int Step { get; private set; }
        internal bool Verified => Step == 2;
        internal GameObject Saved { get; private set; }

        internal AuthorFitLayerToggle(GameObject candidate, AuthorGarmentFitBuild.FitReport basis, Hash128 expectedHash,
            GameObject built, Transform outfit, params Renderer[] layers)
        {
            source = candidate;
            report = basis;
            sourceHash = expectedHash;
            CheckSource();
            if (!basis.builtMenuVerified || string.IsNullOrEmpty(basis.menuLabel))
                throw new InvalidOperationException("请先核实能穿脱整衣的菜单，再试测内搭联动。");

            outfitPath = AnimationUtility.CalculateTransformPath(outfit, built.transform);
            if (layers.Length == 0)
                throw new InvalidOperationException("请先选择要随穿衣收起的原穿搭。");
            layerPaths = layers.Select(layer =>
            {
                if (!layer || !layer.transform.IsChildOf(built.transform) || layer.transform.IsChildOf(outfit))
                    throw new InvalidOperationException("请选择新衣装以外的原穿搭。");
                var path = AnimationUtility.CalculateTransformPath(layer.transform, built.transform);
                if (string.IsNullOrEmpty(path) || path == basis.targetBody)
                    throw new InvalidOperationException("请选择身体以外的原穿搭。");
                var originalLayer = At(source.transform, path);
                var renderer = originalLayer.GetComponent<Renderer>();
                if (!renderer || renderer.GetType() != layer.GetType() ||
                    AuthorSurfaceIntersection.MeshOf(renderer) != AuthorSurfaceIntersection.MeshOf(layer))
                    throw new InvalidOperationException("无法与原候选唯一对应「" + path + "」。可在候选中手动关联。");
                ValidateTarget(originalLayer, renderer, path);
                return path;
            }).Distinct(StringComparer.Ordinal).ToArray();
            var sourceOutfit = At(source.transform, outfitPath);
            var itemType = AuthorBridge.Ma("ModularAvatarMenuItem");
            var labels = basis.menuLabel.Split(new[] { " › " }, StringSplitOptions.None);
            var controls = itemType == null ? Array.Empty<Component>() : sourceOutfit.GetComponentsInChildren(itemType, true)
                .Where(c => Label(c) == labels.Last() &&
                    WorkbenchGesturePreview.Member(WorkbenchGesturePreview.Member(c, "Control"), "type")?.ToString() == "Toggle").ToArray();
            if (controls.Length != 1)
                throw new InvalidOperationException("原候选没有唯一可追加规则的 MA 换装开关。可使用当前已核验的菜单手动关联。");
            menuPath = AnimationUtility.CalculateTransformPath(controls[0].transform, source.transform);
            At(source.transform, menuPath);
        }

        static string Label(Component item)
        {
            string label = WorkbenchGesturePreview.Member(item, "label") as string;
            return string.IsNullOrWhiteSpace(label) ? item.name : label;
        }

        static Transform At(Transform root, string path)
        {
            var hits = AuthorReviewLocations.Find(root, path, out var match);
            if (match != ReviewLocationMatch.Exact)
                throw new InvalidOperationException("候选中无法唯一定位 " + path + "。");
            return hits[0];
        }

        static void ValidateTarget(Transform target, Renderer renderer, string path)
        {
            var sync = AuthorBridge.Ma("ModularAvatarBlendshapeSync");
            if (target.childCount != 0 || target.GetComponents<Component>().Any(c =>
                !c || (c != target && c != renderer && !(c is MeshFilter) && c.GetType() != sync)))
                throw new InvalidOperationException($"「{path}」节点包含其他部件。请在候选中手动选择只影响所需衣层的做法。");
            var descriptor = target.GetComponentInParent(AuthorBridge.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor"), true);
            if (descriptor)
                using (var data = new SerializedObject(descriptor))
                {
                    var member = data.GetIterator();
                    while (member.Next(true))
                        if (member.propertyType == SerializedPropertyType.ObjectReference &&
                            (member.objectReferenceValue == renderer || member.objectReferenceValue == target ||
                             member.objectReferenceValue == target.gameObject))
                            throw new InvalidOperationException($"「{path}」被角色描述符用于面部或表情等设置，请手动复核。");
                }
        }

        void CheckSource()
        {
            if (!AuthorGarmentFitReportReview.Matches(source, report) ||
                AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(source)) != sourceHash)
                throw new InvalidOperationException("候选或依赖已改变。请打开最新候选重新试测。");
        }

        void Attach(GameObject avatar)
        {
            var menu = At(avatar.transform, menuPath);
            var targets = layerPaths.Select(path => At(avatar.transform, path)).ToArray();
            var type = AuthorBridge.Ma("ModularAvatarObjectToggle");
            if (type == null) throw new InvalidOperationException("当前项目缺少 MA Object Toggle。");
            var rule = menu.gameObject.AddComponent(type);
            using (var data = new SerializedObject(rule))
            {
                var entries = data.FindProperty("m_objects");
                if (entries == null || !entries.isArray)
                    throw new InvalidOperationException("当前 MA 无法写入对象开关规则。");
                entries.arraySize = targets.Length;
                for (int i = 0; i < targets.Length; i++)
                {
                    var item = entries.GetArrayElementAtIndex(i);
                    var reference = item.FindPropertyRelative("Object");
                    reference.FindPropertyRelative("referencePath").stringValue = layerPaths[i];
                    reference.FindPropertyRelative("targetObject").objectReferenceValue = targets[i].gameObject;
                    item.FindPropertyRelative("Active").boolValue = false;
                }
                data.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        internal void Advance()
        {
            CheckSource();
            if (Verified) return;
            if (Step == 0)
            {
                original = Measure(source, true);
                Step = 1;
                return;
            }

            var sandbox = EditorSceneManager.NewPreviewScene();
            try
            {
                var clone = (GameObject)PrefabUtility.InstantiatePrefab(source, sandbox);
                Attach(clone);
                ValidateReadback(original, Measure(clone, false));
                original = null;
                Step = 2;
            }
            finally { EditorSceneManager.ClosePreviewScene(sandbox); }
        }

        Readback Measure(GameObject avatar, bool original)
        {
            var window = ScriptableObject.CreateInstance<AuthorFootwearReview>();
            try
            {
                window.Open(avatar, null, "原穿搭联动 · " + layerPaths.Length + " 层");
                return window.ReadLayerMenu(report.menuLabel, outfitPath, report.targetBody, layerPaths, original);
            }
            finally { Object.DestroyImmediate(window); }
        }

        internal static bool ExistingVisibilityTrack(GameObject avatar, string path)
        {
            var descriptor = avatar.GetComponents<Component>().FirstOrDefault(c => c && c.GetType().Name == "VRCAvatarDescriptor");
            var layerSets = new[] { "baseAnimationLayers", "specialAnimationLayers" }
                .Select(name => WorkbenchGesturePreview.Member(descriptor, name) as IEnumerable).Where(set => set != null);
            return layerSets.SelectMany(set => set.Cast<object>())
                .Select(layer => WorkbenchGesturePreview.Member(layer, "animatorController") as RuntimeAnimatorController)
                .Where(controller => controller).SelectMany(controller => controller.animationClips).Distinct()
                .SelectMany(AnimationUtility.GetCurveBindings).Any(binding => binding.path == path &&
                    (binding.propertyName == "m_IsActive" ||
                        (binding.propertyName == "m_Enabled" && typeof(Renderer).IsAssignableFrom(binding.type))));
        }

        internal static void ValidateReadback(Readback baseline, Readback trial)
        {
            if (!baseline.Menus.SequenceEqual(trial.Menus) || !baseline.RenderPaths.SequenceEqual(trial.RenderPaths) ||
                !baseline.Targets.SequenceEqual(trial.Targets) || !baseline.Worn.SequenceEqual(trial.Worn))
                throw new InvalidOperationException("构建后的菜单、衣层或穿脱状态发生了意外变化。原候选可以继续使用。");

            for (int frame = 0; frame < baseline.Visible.Length; frame++)
            {
                var before = baseline.Visible[frame];
                var after = trial.Visible[frame];
                for (int i = 0; i < before.Length; i++)
                {
                    bool selected = Array.IndexOf(baseline.Targets, i) >= 0;
                    bool expected = before[i] && (!selected || !baseline.Worn[frame]);
                    if (after[i] == expected) continue;
                    var part = baseline.RenderPaths[i];
                    throw new InvalidOperationException(selected
                        ? $"「{part}」未能随穿衣收起或脱衣恢复。原候选可以继续使用。"
                        : $"穿脱联动影响了其他部件「{part}」。原候选可以继续使用。");
                }
            }
        }

        internal GameObject SaveVariant()
        {
            if (!Verified) throw new InvalidOperationException("请先通过实际穿脱验证。");
            CheckSource();
            if (Saved) return Saved;
            var basis = JsonUtility.FromJson<AuthorGarmentFitBuild.FitReport>(JsonUtility.ToJson(report));
            basis.status = "NeedsReview";
            return Saved = AuthorFitVariant.Save(source, basis, "LayerToggleTrial", Attach,
                $"整衣开关「{report.menuLabel}」穿上时收起「{string.Join("」、「", layerPaths)}」，脱下时恢复各自的原状态。已验证默认、脱衣、穿衣、再脱、再穿及其他可见层。请核对穿衣后的覆盖与动作。");
        }
    }
}
