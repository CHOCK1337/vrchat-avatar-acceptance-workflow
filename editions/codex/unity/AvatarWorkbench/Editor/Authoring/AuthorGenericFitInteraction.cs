using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorGenericFit
    {
        static bool TryFitIndependentControl(Plan plan, IReadOnlyDictionary<SkinnedMeshRenderer, Part> fitted,
            MonoBehaviour component, Transform root, SerializedObject serialized, out Action place)
        {
            place = null;
            if (root != component.transform || root == plan.Garment ||
                fitted.Keys.Any(skin => skin.transform.IsChildOf(root) || skin.bones.Any(bone => bone && bone.IsChildOf(root)) ||
                    skin.rootBone && skin.rootBone.IsChildOf(root))) return false;
            var constraints = root.GetComponentsInChildren<Component>(true).Where(c => c is IConstraint ||
                c && (c.GetType().Namespace ?? "").StartsWith("VRC.SDK3.Dynamics.Constraint", StringComparison.Ordinal)).ToArray();
            var placeholder = constraints.Length == 1 ? constraints[0] as ParentConstraint : null;
            if (constraints.Length == 0 ? root.parent != plan.Garment : !IsEmptyParentSlot(placeholder, root)) return false;
            var parameter = serialized.FindProperty("parameter")?.stringValue;
            if (string.IsNullOrWhiteSpace(parameter) || !OwnsControlBranch(plan, component, root)) return false;

            var tracks = DrivenControlShapes(plan.Garment, parameter + "_Stretch").Distinct().ToArray();
            if (tracks.Length != 1 || !fitted.TryGetValue(tracks[0].skin, out var part)) return false;
            var shape = part.Mesh.GetBlendShapeIndex(tracks[0].shape);
            if (shape < 0) return false;

            // A stationary remote control need not sit on the fabric. Move only handles near
            // the surface they actually deform, keeping their authored hierarchy and local orientation.
            float radius = (serialized.FindProperty("radius")?.floatValue ?? 0f) *
                Mathf.Max(Mathf.Abs(root.lossyScale.x), Mathf.Abs(root.lossyScale.y), Mathf.Abs(root.lossyScale.z));
            var sample = NearestControlVertex(part, shape, root.position, radius * 2f);
            var label = root.name + " → " + part.Owner.name + " / " + tracks[0].shape;
            if (sample < 0)
            {
                plan.Warnings.Add("保留独立物理控制「" + label + "」的原位置，请核对可抓取范围。");
                return true;
            }

            var rig = plan.Target.Transform;
            var mapped = MapControlPoint(plan, part, sample, rig.InverseTransformPoint(root.position));
            var position = rig.TransformPoint(mapped.point);
            var rotation = root.rotation;
            var role = placeholder ? ControlRole(plan, root, mapped.roles) : null;
            var anchor = role.HasValue ? plan.Target.Human[role.Value] : null;
            place = () => {
                root.SetPositionAndRotation(position, rotation);
                if (anchor) AuthorParentFollow.FillSource(placeholder, anchor);
            };
            var follow = placeholder ? anchor ? " 已把空父约束接至目标 " + role.Value + "。" :
                " 父约束的挂点仍需手动确认。" : "";
            plan.Warnings.Add("按形态驱动区域适配独立物理控制「" + label + "」，沿用原抓取、动画路径与碰撞体。" + follow);
            return true;
        }

        static HumanBodyBones? ControlRole(Plan plan, Transform root, HashSet<HumanBodyBones> roles)
        {
            if (roles.Count == 1) return roles.Single();
            // In a joint's own declared branch, the influenced vertices may also use its children.
            // Confirm the declared parent is among those influences before reusing its target joint.
            var parent = plan.DeclaredJointRole(root.parent);
            if (!parent.HasValue || !roles.Contains(parent.Value)) return null;
            var target = plan.Target.Human[parent.Value];
            return roles.All(role => role == parent.Value || plan.Target.Human[role].IsChildOf(target)) ? parent : null;
        }

        static bool IsEmptyParentSlot(ParentConstraint constraint, Transform root)
        {
            const Axis all = Axis.X | Axis.Y | Axis.Z;
            if (!constraint || constraint.transform != root || !constraint.enabled || !constraint.constraintActive ||
                constraint.locked || constraint.weight != 1f || constraint.sourceCount != 1 ||
                constraint.translationAxis != all || constraint.rotationAxis != all) return false;
            using var data = new SerializedObject(constraint);
            var reference = data.FindProperty("m_Sources.Array.data[0].sourceTransform");
            return reference != null && reference.objectReferenceInstanceIDValue == 0 && constraint.GetSource(0).weight == 1f;
        }

        static bool OwnsControlBranch(Plan plan, MonoBehaviour control, Transform root)
        {
            var colliders = new HashSet<MonoBehaviour>();
            foreach (var part in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (!part || part.GetType().FullName != ColliderType) continue;
                using var data = new SerializedObject(part);
                if (!DynamicRoot(part, data).IsChildOf(root) || data.FindProperty("globalCollisionFlags")?.intValue != 0) return false;
                colliders.Add(part);
            }
            foreach (var other in plan.Target.Transform.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (!other || other == control || other.GetType().FullName != PhysBoneType) continue;
                using var data = new SerializedObject(other);
                var otherRoot = DynamicRoot(other, data);
                if (otherRoot.IsChildOf(root) || root.IsChildOf(otherRoot)) return false;
                var list = data.FindProperty("colliders");
                for (int i = 0; i < (list?.arraySize ?? 0); i++)
                    if (list.GetArrayElementAtIndex(i).objectReferenceValue is MonoBehaviour collider && colliders.Contains(collider))
                        return false;
            }
            return true;
        }

        static IEnumerable<(SkinnedMeshRenderer skin, string shape)> DrivenControlShapes(Transform outfit, string parameter)
        {
            const string prefix = "blendShape.";
            var type = AuthorBridge.Ma("ModularAvatarMergeAnimator");
            if (type == null) yield break;
            foreach (var merge in outfit.GetComponentsInChildren(type, true).OfType<Behaviour>())
            {
                var relativeRoot = WorkbenchGesturePreview.Member(merge, "relativePathRoot");
                if (!merge.enabled || WorkbenchGesturePreview.Member(merge, "layerType")?.ToString() != "FX" ||
                    WorkbenchGesturePreview.Member(merge, "pathMode")?.ToString() != "Relative" ||
                    !string.IsNullOrEmpty(WorkbenchGesturePreview.Member(relativeRoot, "referencePath") as string) ||
                    WorkbenchGesturePreview.Member(relativeRoot, "targetObject") is GameObject alternate && alternate ||
                    !(WorkbenchGesturePreview.Member(merge, "animator") is AnimatorController controller) ||
                    !controller.parameters.Any(p => p.name == parameter && p.type == AnimatorControllerParameterType.Float)) continue;
                foreach (var layer in controller.layers)
                {
                    var machine = layer.stateMachine;
                    var state = machine?.defaultState;
                    if (!state || machine.states.Length != 1 || machine.stateMachines.Length != 0 || layer.syncedLayerIndex >= 0 ||
                        !state.timeParameterActive || state.timeParameter != parameter || !(state.motion is AnimationClip clip)) continue;
                    foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                    {
                        if (binding.type != typeof(SkinnedMeshRenderer) ||
                            !binding.propertyName.StartsWith(prefix, StringComparison.Ordinal)) continue;
                        var skin = AuthorGarmentFitReportReview.At(merge.transform, binding.path);
                        var shape = binding.propertyName.Substring(prefix.Length);
                        if (skin && skin.sharedMesh.GetBlendShapeIndex(shape) >= 0) yield return (skin, shape);
                        else yield return (null, shape);
                    }
                }
            }
        }

        static int NearestControlVertex(Part part, int shape, Vector3 point, float range)
        {
            if (range <= 0f) return -1;
            var posed = AuthorFitLocalPatch.PosedVertices(part.Owner);
            var deltas = new Vector3[posed.Length];
            float best = range * range;
            int closest = -1;
            for (int frame = 0; frame < part.Mesh.GetBlendShapeFrameCount(shape); frame++)
            {
                part.Mesh.GetBlendShapeFrameVertices(shape, frame, deltas, null, null);
                for (int i = 0; i < posed.Length; i++)
                {
                    if (deltas[i].sqrMagnitude <= 1e-12f) continue;
                    float distance = (posed[i] - point).sqrMagnitude;
                    if (distance >= best) continue;
                    best = distance;
                    closest = i;
                }
            }
            return closest;
        }

        static (Vector3 point, HashSet<HumanBodyBones> roles) MapControlPoint(Plan plan, Part part, int vertex, Vector3 point)
        {
            var bones = part.Owner.bones;
            var counts = part.Mesh.GetBonesPerVertex();
            var weights = part.Mesh.GetAllBoneWeights();
            int start = 0;
            for (int i = 0; i < vertex; i++) start += counts[i];
            var mapped = Vector3.zero;
            float total = 0f;
            var roles = new HashSet<HumanBodyBones>();
            for (int i = start; i < start + counts[vertex]; i++)
            {
                var weight = weights[i];
                if (weight.weight == 0f) continue;
                var binding = plan.Resolve(bones[weight.boneIndex]);
                mapped += binding.Map.MultiplyPoint3x4(point) * weight.weight;
                total += weight.weight;
                roles.Add(binding.Role);
            }
            return (mapped / total, roles);
        }
    }
}
