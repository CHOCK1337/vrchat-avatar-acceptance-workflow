using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorGenericFit
    {
        private const string PhysBoneType = "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone";
        private const string ColliderType = "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider";

        private static Transform DynamicRoot(MonoBehaviour component, SerializedObject serialized)
        {
            var root = serialized.FindProperty("rootTransform");
            if (root == null)
                throw new ReviewException($"无法读取 {component.name} 的动态根，请核对 SDK 组件。");
            var source = root.objectReferenceValue as Transform;
            return source ? source : component.transform;
        }

        private static IEnumerable<Transform> DrivenChain(Transform root, SerializedObject serialized)
        {
            var excluded = new HashSet<Transform>();
            var ignored = serialized.FindProperty("ignoreTransforms");
            if (ignored != null && ignored.isArray)
                for (int i = 0; i < ignored.arraySize; i++)
                {
                    var item = ignored.GetArrayElementAtIndex(i).objectReferenceValue as Transform;
                    if (item) excluded.Add(item);
                }
            var pending = new Stack<Transform>();
            pending.Push(root);
            while (pending.Count != 0)
            {
                var node = pending.Pop();
                if (excluded.Contains(node)) continue;
                yield return node;
                for (int i = 0; i < node.childCount; i++) pending.Push(node.GetChild(i));
            }
        }

        private static HashSet<Transform> LocalPhysBoneNodes(Transform garment)
        {
            var driven = new HashSet<Transform>();
            foreach (var component in garment.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (!component || component.GetType().FullName != PhysBoneType) continue;
                using var serialized = new SerializedObject(component);
                var root = DynamicRoot(component, serialized);
                if (root != garment && root.IsChildOf(garment)) driven.UnionWith(DrivenChain(root, serialized));
            }
            return driven;
        }

        internal static HashSet<Transform> ActivePhysBoneNodes(Transform avatar)
        {
            var driven = new HashSet<Transform>();
            foreach (var component in avatar.GetComponentsInChildren<MonoBehaviour>())
            {
                if (!component || !component.isActiveAndEnabled || component.GetType().FullName != PhysBoneType) continue;
                using var serialized = new SerializedObject(component);
                var root = DynamicRoot(component, serialized);
                if (root.IsChildOf(avatar)) driven.UnionWith(DrivenChain(root, serialized));
            }
            return driven;
        }

        internal static MonoBehaviour[] ExclusivePreviewColliders(Transform avatar, SkinnedMeshRenderer[] owned)
        {
            var colliders = avatar.GetComponentsInChildren<MonoBehaviour>(true)
                .Where(component => component && component.GetType().FullName == ColliderType).ToArray();
            if (colliders.Length == 0) return colliders;
            var parts = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(part => part.sharedMesh).ToArray();
            var ownedBones = new HashSet<Transform>(owned.SelectMany(AuthorSurfaceIntersection.WeightedBones));
            var otherBones = new HashSet<Transform>(parts.Except(owned).SelectMany(AuthorSurfaceIntersection.WeightedBones));
            var skinReferences = new HashSet<Transform>(parts.SelectMany(part => part.bones.Append(part.rootBone)));
            var rig = avatar.GetComponent<Animator>();
            if (rig && rig.avatar && rig.isHuman)
                for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
                    skinReferences.Add(rig.GetBoneTransform((HumanBodyBones)i));
            var users = new Dictionary<MonoBehaviour, bool>();
            foreach (var chain in avatar.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (!chain || chain.GetType().FullName != PhysBoneType) continue;
                using var data = new SerializedObject(chain);
                var references = data.FindProperty("colliders");
                if (references == null || !references.isArray) return Array.Empty<MonoBehaviour>();
                var used = Enumerable.Range(0, references.arraySize).Select(i => references.GetArrayElementAtIndex(i).objectReferenceValue)
                    .OfType<MonoBehaviour>().Where(entry => entry && colliders.Contains(entry)).Distinct().ToArray();
                if (used.Length == 0) continue;
                var root = DynamicRoot(chain, data);
                var nodes = new HashSet<Transform>(DrivenChain(root, data));
                bool local = root.IsChildOf(avatar) && nodes.Overlaps(ownedBones) && !nodes.Overlaps(otherBones);
                foreach (var item in used)
                    users[item] = local && (!users.TryGetValue(item, out var existing) || existing);
            }

            var foreignRoots = new HashSet<Transform>();
            foreach (var item in colliders)
            {
                using var data = new SerializedObject(item);
                var target = DynamicRoot(item, data);
                if (target != item.transform) foreignRoots.Add(target);
            }
            return colliders.Where(item =>
            {
                var node = item.transform;
                if (!users.TryGetValue(item, out var local) || !local || node.childCount != 0 ||
                    skinReferences.Contains(node) || foreignRoots.Contains(node)) return false;
                using var data = new SerializedObject(item);
                return DynamicRoot(item, data) == node && node.GetComponents<Component>().All(c => c &&
                    (c == node || c == item || c is MeshFilter || c is MeshRenderer ||
                     c.GetType().FullName == "nadena.dev.ndmf.multiplatform.components.PortableDynamicBoneCollider"));
            }).ToArray();
        }

        // The SDK is optional. Inspect its serialized root and exclusion list on the candidate only.
        // Colliders attached to a duplicate humanoid bone also need a live target even if the mesh no longer uses that copy.
        private static List<Action> RegisterDynamics(Plan plan, IReadOnlyDictionary<SkinnedMeshRenderer, Part> fitted)
        {
            int colliders = 0, chains = 0;
            var pendingColliders = new List<(MonoBehaviour collider, Transform root)>();
            var driven = new HashSet<Transform>();
            var independentControls = new HashSet<Transform>();
            var placements = new List<Action>();
            foreach (var component in plan.Garment.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (!component) continue;
                var type = component.GetType().FullName;
                bool isCollider = type == ColliderType;
                if (!isCollider && type != PhysBoneType) continue;
                using var serialized = new SerializedObject(component);
                var start = DynamicRoot(component, serialized);
                if (isCollider)
                {
                    pendingColliders.Add((component,start));
                    colliders++;
                    continue;
                }
                if (TryFitIndependentControl(plan, fitted, component, start, serialized, out var place))
                {
                    independentControls.Add(start);
                    driven.UnionWith(DrivenChain(start, serialized));
                    if (place != null) placements.Add(place);
                    chains++;
                    continue;
                }
                foreach (var node in DrivenChain(start, serialized))
                {
                    driven.Add(node);
                    plan.RegisterDynamicNode(node, false);
                }
                chains++;
            }
            foreach (var item in pendingColliders)
            {
                if (independentControls.Any(root => item.root.IsChildOf(root) && item.collider.transform.IsChildOf(root))) continue;
                if (item.collider.transform == item.root && plan.IsRigidRootHelper(item.root) &&
                    HasOnlyLocalColliderUsers(plan, item.collider, item.root, driven, out bool referenced))
                {
                    string usage = referenced ? "仅由本衣装动骨引用" : "当前无动骨引用";
                    plan.Warnings.Add($"碰撞体 {item.root.name} 位于已确认的衣装骨架根，{usage}，保留原有局部位置、旋转与缩放。");
                    continue;
                }
                plan.RegisterDynamicNode(item.root,true);
            }
            if (chains + colliders != 0)
                plan.Warnings.Add($"按实际根与忽略列表检查 {chains} 条 PhysBone、{colliders} 个碰撞体。请在目标姿势复核碰撞范围和摆幅。");
            return placements;
        }

        private static bool HasOnlyLocalColliderUsers(Plan plan, MonoBehaviour collider, Transform root,
            HashSet<Transform> driven, out bool referenced)
        {
            referenced = false;
            for (var t=root;t && t!=plan.Garment.parent;t=t.parent)
                if (driven.Contains(t)) return false;
            foreach(var component in plan.Target.Transform.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (!component || component.GetType().FullName!=PhysBoneType) continue;
                using(var serialized=new SerializedObject(component))
                {
                    var list=serialized.FindProperty("colliders");
                    if(list==null || !list.isArray) return false;
                    for(int i=0;i<list.arraySize;i++)
                    {
                        if(list.GetArrayElementAtIndex(i).objectReferenceValue!=collider) continue;
                        if(!component.transform.IsChildOf(plan.Garment)) return false;
                        var source=serialized.FindProperty("rootTransform")?.objectReferenceValue as Transform;
                        if(source && !source.IsChildOf(plan.Garment)) return false;
                        referenced = true;
                    }
                }
            }
            return true;
        }
    }
}
