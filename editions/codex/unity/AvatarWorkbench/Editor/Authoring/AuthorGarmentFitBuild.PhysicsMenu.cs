using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorGarmentFitBuild
    {
        static GameObject[] OwnedContactHosts(GameObject avatar, GameObject outfit, FitReport report)
        {
            var receiverType = AuthorBridge.Find("VRC.SDK3.Dynamics.Contact.Components.VRCContactReceiver");
            var parameterType = AuthorBridge.Ma("ModularAvatarParameters");
            if (receiverType == null || parameterType == null) return Array.Empty<GameObject>();
            var receivers = outfit.GetComponentsInChildren(receiverType, true);
            if (receivers.Length == 0) return Array.Empty<GameObject>();
            var declarations = outfit.GetComponentsInChildren(parameterType, true).OfType<Behaviour>()
                .Where(c => c.enabled).SelectMany(c =>
                    (WorkbenchGesturePreview.Member(c, "parameters") as System.Collections.IEnumerable)?.Cast<object>()
                    .Select(p => (Owner: c.transform, Entry: p)) ?? Enumerable.Empty<(Transform Owner, object Entry)>()).ToArray();
            var activation = AuthoredActivationTargets(avatar, includeContacts: true);
            var managed = new HashSet<GameObject>();
            foreach (var receiver in receivers)
            {
                var node = receiver.transform;
                string path = PathOf(node, avatar);
                string parameter = WorkbenchGesturePreview.Member(receiver, "parameter") as string;
                var matches = declarations.Where(row => !string.IsNullOrEmpty(parameter) && node.IsChildOf(row.Owner) &&
                    string.Equals(WorkbenchGesturePreview.Member(row.Entry, "nameOrPrefix") as string, parameter,
                        StringComparison.Ordinal)).ToArray();
                var entry = matches.Length == 1 ? matches[0].Entry : null;
                bool isPrivate = WorkbenchGesturePreview.Member(entry, "internalParameter") is true &&
                    WorkbenchGesturePreview.Member(entry, "isPrefix") is false &&
                    string.IsNullOrEmpty(WorkbenchGesturePreview.Member(entry, "remapTo") as string);
                AuthorReviewLocations.Find(avatar.transform, path, out var match);
                if (isPrivate && node != outfit.transform && match == ReviewLocationMatch.Exact &&
                    !activation.Any(t => t.IsChildOf(node) || node.IsChildOf(t)) &&
                    node.GetComponentsInChildren<Component>(true).All(c => c && (c is Transform || c == receiver)))
                {
                    managed.Add(node.gameObject);
                    report.notes.Add("整衣开关已关联衣装私有接触器 " + path + "。");
                }
                else report.notes.Add("请在整衣关闭时复核接触器 " + path + " 的参数归属与原控制。");
            }
            return managed.ToArray();
        }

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

        internal static GameObject[] OwnedAnimationHosts(GameObject avatar, GameObject outfit,
            GameObject[] physicsHosts, FitReport report)
        {
            var animators = outfit.GetComponentsInChildren<Animator>(true).Where(a => a.runtimeAnimatorController).ToArray();
            if (animators.Length == 0) return Array.Empty<GameObject>();
            var renderers = avatar.GetComponentsInChildren<Renderer>(true)
                .Where(r => r is MeshRenderer || r is SkinnedMeshRenderer).ToArray();
            var physicsType = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            var controlled = AuthoredActivationTargets(avatar, includeAnimatorBindings: true);
            var mergeType = AuthorBridge.MergeType;
            var sharedNames = mergeType != null && outfit.GetComponentInChildren(mergeType, true)
                ? new HashSet<string>(avatar.GetComponentsInChildren<Transform>(true)
                    .Where(t => !t.IsChildOf(outfit.transform)).Select(t => t.name), StringComparer.Ordinal) : null;
            var results = new List<GameObject>();
            foreach (var animator in animators)
            {
                var host = animator.transform;
                var path = PathOf(host, avatar);
                AuthorReviewLocations.Find(avatar.transform, path, out var match);
                bool Inside(Transform node) => node && node.IsChildOf(host);
                var affected = renderers.Where(r => Inside(r.transform) || r is SkinnedMeshRenderer skin &&
                    (Inside(skin.rootBone) || skin.bones.Any(Inside))).ToArray();
                string reason = null;
                if (host == outfit.transform || match != ReviewLocationMatch.Exact ||
                    sharedNames != null && host.GetComponentsInChildren<Transform>(true).Any(t => sharedNames.Contains(t.name)))
                    reason = "分支无法唯一定位或可能与本体合并";
                else if (affected.Length == 0 || affected.Any(r => !r.transform.IsChildOf(outfit.transform)))
                    reason = "衣装专属渲染范围无法确认";
                else if (!IsLocalTransformAnimation(animator))
                    reason = "控制器含参数、行为脚本或其他动画绑定";
                else if (controlled.Any(t => Inside(t) || host.IsChildOf(t)) ||
                    host.GetComponentsInChildren<Component>(true).Any(c => !c || !(c == animator ||
                        c is Transform || c is MeshRenderer || c is SkinnedMeshRenderer || c is MeshFilter ||
                        c.GetType() == physicsType && physicsHosts.Contains(c.gameObject))) ||
                    HasExternalAnimationReference(avatar, host))
                    reason = "分支已有其他控制或共享引用";
                if (reason == null) results.Add(host.gameObject);
                report.notes.Add(reason == null ? "整衣开关已关联独立动画 " + path + "。" :
                    "动画附件保留原开关，请复核 " + path + "，" + reason + "。");
            }
            return results.ToArray();
        }

        static bool IsLocalTransformAnimation(Animator animator)
        {
            if (animator.avatar || animator.applyRootMotion ||
                !(animator.runtimeAnimatorController is AnimatorController controller) ||
                controller.parameters.Length != 0 || controller.layers.Any(l => UsesStateBehaviours(l.stateMachine))) return false;
            var clips = controller.animationClips;
            return clips.Length > 0 && clips.All(clip => clip && clip.events.Length == 0 &&
                AnimationUtility.GetObjectReferenceCurveBindings(clip).Length == 0 &&
                AnimationUtility.GetCurveBindings(clip).All(binding => {
                    if (binding.type != typeof(Transform)) return false;
                    AuthorReviewLocations.Find(animator.transform, binding.path, out var match);
                    return match == ReviewLocationMatch.Exact;
                }));
        }

        static bool UsesStateBehaviours(AnimatorStateMachine machine) => machine &&
            (machine.behaviours.Length != 0 || machine.states.Any(s => s.state && s.state.behaviours.Length != 0) ||
                machine.stateMachines.Any(s => UsesStateBehaviours(s.stateMachine)));

        static bool HasExternalAnimationReference(GameObject avatar, Transform host)
        {
            foreach (var component in avatar.GetComponentsInChildren<Component>(true).Where(c =>
                c && !c.transform.IsChildOf(host) && (c is MonoBehaviour || c is IConstraint)))
                using (var data = new SerializedObject(component))
                {
                    var entry = data.GetIterator();
                    while (entry.Next(true))
                    {
                        if (entry.propertyType != SerializedPropertyType.ObjectReference) continue;
                        var value = entry.objectReferenceValue;
                        var node = value is GameObject obj ? obj.transform : (value as Component)?.transform;
                        if (node && node.IsChildOf(host)) return true;
                    }
                }
            return false;
        }

        static HashSet<Transform> AuthoredActivationTargets(GameObject avatar, bool includeAnimatorBindings = false,
            bool includeContacts = false)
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
                        bool controlsComponent = binding.propertyName == "m_Enabled" &&
                            (binding.type.Name.StartsWith("VRCPhysBone", StringComparison.Ordinal) ||
                                includeAnimatorBindings && binding.type == typeof(Animator) ||
                                includeContacts && binding.type.Name == "VRCContactReceiver");
                        if (binding.propertyName != "m_IsActive" && !controlsComponent) continue;
                        var nodes = AuthorReviewLocations.Find(entry.mount, binding.path, out var match);
                        if (match != ReviewLocationMatch.NearestParent) foreach (var node in nodes) targets.Add(node);
                    }
            return targets;
        }
    }
}
