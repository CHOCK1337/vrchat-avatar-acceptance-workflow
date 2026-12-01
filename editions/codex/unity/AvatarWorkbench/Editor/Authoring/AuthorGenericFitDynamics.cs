using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorGenericFit
    {
        // The SDK is optional. Inspect its serialized root and exclusion list on the candidate only.
        // Colliders attached to a duplicate humanoid bone also need a live target even if the mesh no longer uses that copy.
        private static void RegisterDynamics(Plan plan)
        {
            int colliders = 0, chains = 0;
            var pendingColliders = new List<(MonoBehaviour collider, Transform root)>();
            var driven = new HashSet<Transform>();
            foreach (var component in plan.Garment.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (!component) continue;
                var type = component.GetType().FullName;
                bool isCollider = type == "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider";
                if (!isCollider && type != "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone") continue;
                var serialized = new SerializedObject(component);
                var rootField = serialized.FindProperty("rootTransform");
                if (rootField == null)
                    throw new ReviewException($"无法读取 {component.name} 的动态根，请核对 SDK 组件。");
                var start = rootField.objectReferenceValue as Transform;
                if (!start) start = component.transform;
                if (isCollider)
                {
                    pendingColliders.Add((component,start));
                    colliders++;
                    continue;
                }
                var excluded = new HashSet<Transform>();
                var ignored = serialized.FindProperty("ignoreTransforms");
                if (ignored != null && ignored.isArray)
                    for (var i = 0; i < ignored.arraySize; i++)
                    {
                        var item = ignored.GetArrayElementAtIndex(i).objectReferenceValue as Transform;
                        if (item) excluded.Add(item);
                    }
                var pending = new Stack<Transform>();
                pending.Push(start);
                while (pending.Count != 0)
                {
                    var node = pending.Pop();
                    if (excluded.Contains(node)) continue;
                    driven.Add(node);
                    plan.RegisterDynamicNode(node,false);
                    for (var i = 0; i < node.childCount; i++) pending.Push(node.GetChild(i));
                }
                chains++;
            }
            foreach (var item in pendingColliders)
            {
                if (item.collider.transform == item.root && plan.IsRigidRootHelper(item.root) &&
                    ExclusivelyLocal(plan,item.collider,item.root,driven))
                {
                    plan.Warnings.Add($"碰撞体 {item.root.name} 由衣装内动骨引用且位于共同骨架根，保留原有局部位置、旋转与缩放。");
                    continue;
                }
                plan.RegisterDynamicNode(item.root,true);
            }
            if (chains + colliders != 0)
                plan.Warnings.Add($"按实际根与忽略列表检查 {chains} 条 PhysBone、{colliders} 个碰撞体。请在目标姿势复核碰撞范围和摆幅。");
        }

        private static bool ExclusivelyLocal(Plan plan,MonoBehaviour collider,Transform root,HashSet<Transform> driven)
        {
            for (var t=root;t && t!=plan.Garment.parent;t=t.parent)
                if (driven.Contains(t)) return false;
            int users=0;
            foreach(var component in plan.Target.Transform.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (!component || component.GetType().FullName!="VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone") continue;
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
                        users++;
                    }
                }
            }
            return users>0;
        }
    }
}
