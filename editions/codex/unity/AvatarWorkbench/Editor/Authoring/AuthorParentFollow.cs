using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;

namespace AvatarWorkbench.Authoring
{
    // Rendering and BakeMesh in an Editor preview do not run Unity's constraint update.
    internal sealed class AuthorParentFollow
    {
        const Axis AllAxes = Axis.X | Axis.Y | Axis.Z;

        readonly List<(ParentConstraint constraint, Transform node, Transform source, Vector3 offset, Quaternion rotation,
            Vector3 restPosition, Quaternion restRotation)> ordered = new List<(ParentConstraint, Transform, Transform, Vector3,
                Quaternion, Vector3, Quaternion)>();
        readonly Transform[] unsampledParents;

        internal AuthorParentFollow(Transform root)
        {
            if (EditorUtility.IsPersistent(root))
                throw new InvalidOperationException("父约束取样需要角色副本。");

            var writers = root.GetComponentsInChildren<Behaviour>(true)
                .Where(c => c.isActiveAndEnabled && c is IConstraint constraint && constraint.constraintActive && constraint.weight > 0)
                .ToLookup(c => c.transform);
            var ready = new HashSet<Transform>();
            var visited = new HashSet<Transform>();
            foreach (var group in writers) Resolve(group.Key);
            unsampledParents = writers.Where(g => !ready.Contains(g.Key) && g.Any(c => c is ParentConstraint))
                .Select(g => g.Key).ToArray();

            bool ResolveLine(Transform node)
            {
                for (var ancestor = node; ancestor; ancestor = ancestor.parent)
                {
                    if (writers.Contains(ancestor) && !Resolve(ancestor)) return false;
                    if (ancestor == root) break;
                }
                return true;
            }

            bool Resolve(Transform node)
            {
                if (ready.Contains(node)) return true;
                var components = writers[node];
                if (!visited.Add(node) || components.Count() != 1 || !(components.First() is ParentConstraint parent) ||
                    !parent.locked || parent.weight != 1f || parent.sourceCount != 1 ||
                    parent.translationAxis != AllAxes || parent.rotationAxis != AllAxes)
                    return false;

                var source = parent.GetSource(0);
                if (source.weight != 1f || !source.sourceTransform || !source.sourceTransform.IsChildOf(root) ||
                    source.sourceTransform.IsChildOf(node) || !ResolveLine(source.sourceTransform) || !ResolveLine(node.parent))
                    return false;

                ordered.Add((parent, node, source.sourceTransform, parent.GetTranslationOffset(0),
                    Quaternion.Euler(parent.GetRotationOffset(0)), node.localPosition, node.localRotation));
                ready.Add(node);
                return true;
            }
        }

        internal bool HasUnsampledParentFor(Renderer renderer)
        {
            if (unsampledParents.Length == 0) return false;
            var bones = renderer is SkinnedMeshRenderer skin ? skin.bones : Array.Empty<Transform>();
            return unsampledParents.Any(ancestor => renderer.transform.IsChildOf(ancestor) ||
                bones.Any(bone => bone && bone.IsChildOf(ancestor)));
        }

        internal void SetNativeEnabled(bool enabled)
        {
            foreach (var link in ordered)
                if (link.constraint) link.constraint.enabled = enabled;
        }

        internal Transform SourceOf(Transform node) => ordered.FirstOrDefault(link => link.node == node).source;

        internal void Apply()
        {
            foreach (var link in ordered)
            {
                var sourceRotation = link.source.rotation;
                link.node.SetPositionAndRotation(link.source.position + sourceRotation * link.offset,
                    sourceRotation * link.rotation);
            }
        }

        internal void Restore()
        {
            foreach (var link in ordered)
                link.node.SetLocalPositionAndRotation(link.restPosition, link.restRotation);
        }

        internal static void Bind(Transform node, Transform source)
        {
            var constraint = node.gameObject.AddComponent<ParentConstraint>();
            int index = constraint.AddSource(new ConstraintSource { sourceTransform = source, weight = 1f });
            LockOffsets(constraint, index, source);
        }

        internal static void FillSource(ParentConstraint constraint, Transform source)
        {
            constraint.translationAtRest = constraint.transform.localPosition;
            constraint.rotationAtRest = constraint.transform.localEulerAngles;
            constraint.SetSource(0, new ConstraintSource { sourceTransform = source, weight = 1f });
            LockOffsets(constraint, 0, source);
        }

        static void LockOffsets(ParentConstraint constraint, int index, Transform source)
        {
            var node = constraint.transform;
            var inverse = Quaternion.Inverse(source.rotation);
            // Unity measures this offset in rotated world units, without inheriting source scale.
            constraint.SetTranslationOffset(index, inverse * (node.position - source.position));
            constraint.SetRotationOffset(index, (inverse * node.rotation).eulerAngles);
            constraint.weight = 1f;
            constraint.locked = true;
            constraint.constraintActive = true;
        }
    }
}
