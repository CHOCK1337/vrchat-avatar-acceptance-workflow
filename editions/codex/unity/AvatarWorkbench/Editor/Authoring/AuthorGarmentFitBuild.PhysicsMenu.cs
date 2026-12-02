using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorGarmentFitBuild
    {
        internal static GameObject[] OwnedPhysicsHosts(GameObject avatar, GameObject outfit, FitReport report)
        {
            var type = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            if (type == null) return Array.Empty<GameObject>();
            var groups = outfit.GetComponentsInChildren(type, true).GroupBy(p => p.transform).ToArray();
            if (groups.Length == 0) return Array.Empty<GameObject>();
            var protectedBones = new HashSet<Transform>();
            var actor = avatar.GetComponent<Animator>();
            if (actor && actor.isHuman)
                for (var i = 0; i < (int)HumanBodyBones.LastBone; i++)
                {
                    var bone = actor.GetBoneTransform((HumanBodyBones)i);
                    if (bone) protectedBones.Add(bone);
                }
            foreach (var renderer in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => !r.transform.IsChildOf(outfit.transform)))
            {
                foreach (var bone in renderer.bones) if (bone) protectedBones.Add(bone);
                if (renderer.rootBone) protectedBones.Add(renderer.rootBone);
            }
            // A merge processor can collapse a clothing bone onto a same-named body bone.
            var mergeType = AuthorBridge.MergeType;
            bool canMerge = mergeType != null && outfit.GetComponentInChildren(mergeType, true);
            var sharedNames = new HashSet<string>(protectedBones.Select(b => b.name), StringComparer.Ordinal);
            var externalRoots = avatar.GetComponentsInChildren(type, true).Where(c => !c.transform.IsChildOf(outfit.transform))
                .Select(PhysicsRoot).ToArray();
            var authoredControls = AuthoredActivationTargets(avatar);
            var result = new List<GameObject>();
            foreach (var group in groups)
            {
                var node = group.Key;
                var roots = group.Select(PhysicsRoot).Distinct().ToArray();
                var address = PathOf(node, avatar);
                AuthorReviewLocations.Find(avatar.transform, address, out var match);
                string reason = null;
                if (match != ReviewLocationMatch.Exact || node == outfit.transform) reason = "宿主路径不唯一或位于衣装根";
                else if (roots.Any(r => !r.IsChildOf(outfit.transform))) reason = "动骨根引用衣装以外的骨骼";
                else if (node.GetComponentsInChildren<Component>(true).Any(c =>
                    !c || !(c is Transform || c is ParticleSystem || c is ParticleSystemRenderer || c.GetType() == type)))
                    reason = "同一分支还挂有其他组件";
                else if (protectedBones.Any(b => b.IsChildOf(node) || roots.Any(r => b.IsChildOf(r))) ||
                    (canMerge && node.GetComponentsInChildren<Transform>(true).Any(t => sharedNames.Contains(t.name))))
                    reason = "分支包含共享骨或可能与本体合并的同名骨";
                else if (externalRoots.Any(r => node.IsChildOf(r) || r.IsChildOf(node) ||
                    roots.Any(p => p.IsChildOf(r) || r.IsChildOf(p)))) reason = "本体动骨也使用这条分支";
                else if (authoredControls.Any(t => t.IsChildOf(node) || node.IsChildOf(t))) reason = "已有局部启用规则或 FX 控制这条分支";
                if (reason == null)
                {
                    result.Add(node.gameObject);
                    report.physicsMenuManaged += group.Count();
                }
                else
                {
                    report.physicsMenuReview += group.Count();
                    report.notes.Add("动骨开关联动需手动核对 " + address + "：" + reason + "。");
                }
            }
            report.notes.Add("整衣开关已关联 " + report.physicsMenuManaged + " 条衣装专属动骨，" +
                report.physicsMenuReview + " 条保留原控制方式。");
            return result.ToArray();
        }

        static Transform PhysicsRoot(Component component)
        {
            var root = WorkbenchGesturePreview.Member(component, "rootTransform") as Transform;
            return root ? root : component.transform;
        }

        static HashSet<Transform> AuthoredActivationTargets(GameObject avatar)
        {
            var targets = new HashSet<Transform>();
            var toggleType = AuthorBridge.Ma("ModularAvatarObjectToggle");
            foreach (var toggle in avatar.GetComponentsInChildren(toggleType, true))
                using (var data = new SerializedObject(toggle))
                {
                    var entries = data.FindProperty("m_objects");
                    if (entries == null || !entries.isArray) continue;
                    for (int i = 0; i < entries.arraySize; i++)
                    {
                        var entry = entries.GetArrayElementAtIndex(i);
                        // MA combines rules that only turn an object off. The garment switch
                        // can also turn these hosts off while leaving the local switch independent.
                        if (entry.FindPropertyRelative("Active")?.boolValue == false) continue;
                        var reference = entry.FindPropertyRelative("Object");
                        var direct = reference?.FindPropertyRelative("targetObject")?.objectReferenceValue as GameObject;
                        if (direct && direct.transform.IsChildOf(avatar.transform)) targets.Add(direct.transform);
                        else
                        {
                            string path = reference?.FindPropertyRelative("referencePath")?.stringValue;
                            if (string.IsNullOrEmpty(path)) continue;
                            var parts = AuthorReviewLocations.Find(avatar.transform, path, out var match);
                            if (match != ReviewLocationMatch.NearestParent) foreach (var part in parts) targets.Add(part);
                        }
                    }
                }
            // FX clips may supply a local switch even without an MA Object Toggle.
            var layers = new List<(RuntimeAnimatorController controller, Transform mount)>();
            var descriptor = avatar.GetComponents<Component>().FirstOrDefault(c => c && c.GetType().Name == "VRCAvatarDescriptor");
            if (WorkbenchGesturePreview.Member(descriptor, "baseAnimationLayers") is System.Collections.IEnumerable fx)
                foreach (var layer in fx)
                    if (WorkbenchGesturePreview.Member(layer, "type")?.ToString() == "FX" &&
                        WorkbenchGesturePreview.Member(layer, "animatorController") is RuntimeAnimatorController driver)
                        layers.Add((driver, avatar.transform));
            var mergeType = AuthorBridge.Ma("ModularAvatarMergeAnimator");
            if (mergeType != null)
                foreach (var merge in avatar.GetComponentsInChildren(mergeType, true))
                    if (WorkbenchGesturePreview.Member(merge, "animator") is RuntimeAnimatorController driver)
                    {
                        layers.Add((driver, merge.transform));
                        layers.Add((driver, avatar.transform));
                    }
            foreach (var entry in layers.Distinct())
                foreach (var clip in entry.controller.animationClips.Distinct())
                    foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                    {
                        if (binding.propertyName != "m_IsActive" && !(binding.propertyName == "m_Enabled" &&
                            binding.type.Name.StartsWith("VRCPhysBone", StringComparison.Ordinal))) continue;
                        var nodes = AuthorReviewLocations.Find(entry.mount, binding.path, out var match);
                        if (match != ReviewLocationMatch.NearestParent) foreach (var node in nodes) targets.Add(node);
                    }
            return targets;
        }
    }
}
