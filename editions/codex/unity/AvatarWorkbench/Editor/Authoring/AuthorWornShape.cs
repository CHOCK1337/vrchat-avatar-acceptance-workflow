using System;
using System.Collections;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorWornShape
    {
        internal static int ShapeIndex(SkinnedMeshRenderer renderer, string shape)
        {
            if (!renderer || !renderer.sharedMesh || string.IsNullOrEmpty(shape))
                throw new InvalidOperationException("请选择当前身体上的已有形态。");
            var mesh = renderer.sharedMesh;
            var matches = Enumerable.Range(0, mesh.blendShapeCount).Where(i => mesh.GetBlendShapeName(i) == shape).ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException("当前身体无法唯一定位形态「" + shape + "」。");
            return matches[0];
        }

        internal static string AnimationDriving(GameObject avatar, SkinnedMeshRenderer body, string shape)
        {
            var type = AuthorBridge.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor");
            var descriptor = type == null ? null : avatar.GetComponent(type);
            var path = AnimationUtility.CalculateTransformPath(body.transform, avatar.transform);
            var property = "blendShape." + shape;
            foreach (string field in new[] { "baseAnimationLayers", "specialAnimationLayers" })
            {
                if (!(WorkbenchGesturePreview.Member(descriptor, field) is IEnumerable layers)) continue;
                foreach (var layer in layers)
                {
                    if (!(WorkbenchGesturePreview.Member(layer, "animatorController") is RuntimeAnimatorController controller) || !controller)
                        continue;
                    foreach (var clip in controller.animationClips)
                        if (clip && AnimationUtility.GetCurveBindings(clip).Any(binding => binding.path == path &&
                            binding.type == typeof(SkinnedMeshRenderer) && binding.propertyName == property))
                            return clip.name;
                }
            }
            return null;
        }

        internal static void VerifyMenuWeights(float[] observed, float off, float on)
        {
            var expected = new[] { off, on, off, on };
            if (observed.Length != expected.Length || !observed.Zip(expected, Mathf.Approximately).All(match => match))
                throw new InvalidOperationException(
                    $"脱下、穿上、再脱下、再穿上的形态值是 {string.Join(" / ", observed)}。预期 {off:g4} / {on:g4} / {off:g4} / {on:g4}。请核对形态驱动。");
        }

        internal static GameObject Attach(Transform trigger, SkinnedMeshRenderer target, GameObject avatar,
            string nodeName, string shape, float weight)
        {
            var changerType = AuthorBridge.Ma("ModularAvatarShapeChanger");
            if (changerType == null) throw new InvalidOperationException("当前 MA 缺少 Shape Changer。");
            var node = new GameObject(nodeName);
            node.transform.SetParent(trigger, false);
            using (var changer = new SerializedObject(node.AddComponent(changerType)))
            {
                var shapes = changer.FindProperty("m_shapes");
                if (shapes == null || !shapes.isArray) throw new InvalidOperationException("当前 MA 无法保存穿脱形态联动。");
                shapes.arraySize = 1;
                var entry = shapes.GetArrayElementAtIndex(0);
                var binding = entry.FindPropertyRelative("Object");
                var path = AnimationUtility.CalculateTransformPath(target.transform, avatar.transform);
                binding.FindPropertyRelative("referencePath").stringValue = path.Length == 0 ?
                    (string)AuthorBridge.Ma("AvatarObjectReference").GetField("AVATAR_ROOT").GetValue(null) : path;
                binding.FindPropertyRelative("targetObject").objectReferenceValue = target.gameObject;
                entry.FindPropertyRelative("ShapeName").stringValue = shape;
                var operation = entry.FindPropertyRelative("ChangeType");
                int set = Array.IndexOf(operation.enumNames, "Set");
                if (set < 0) throw new InvalidOperationException("MA 未提供形态赋值模式。");
                operation.enumValueIndex = set;
                entry.FindPropertyRelative("Value").floatValue = weight;
                changer.ApplyModifiedPropertiesWithoutUndo();
            }
            return node;
        }
    }
}
