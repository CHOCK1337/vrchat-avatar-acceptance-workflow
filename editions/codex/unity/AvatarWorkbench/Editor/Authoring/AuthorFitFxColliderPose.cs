using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    // Capture only geometry-neutral FX changes that can be recreated before each SDK motion capture.
    internal sealed class AuthorFitFxColliderPose
    {
        readonly struct NodePose
        {
            internal readonly Transform Node;
            readonly Vector3 position, scale;
            readonly Quaternion rotation;
            internal readonly bool Active;

            internal NodePose(Transform node)
            {
                Node = node;
                position = node.localPosition;
                rotation = node.localRotation;
                scale = node.localScale;
                Active = node.gameObject.activeSelf;
            }

            internal bool Matches(NodePose other) => Active == other.Active &&
                AuthorSurfaceMotion.SamePosition(position, other.position) &&
                AuthorSurfaceMotion.SamePoseRotation(rotation, other.rotation) &&
                AuthorSurfaceMotion.SameScale(scale, other.scale);

            internal void Apply()
            {
                Node.SetLocalPositionAndRotation(position, rotation);
                if (!AuthorSurfaceMotion.SameScale(Node.localScale, scale)) Node.localScale = scale;
                if (Node.gameObject.activeSelf != Active) Node.gameObject.SetActive(Active);
            }
        }

        internal sealed class Snapshot
        {
            readonly NodePose[] nodes;
            readonly bool[] enabled;

            internal Snapshot(MonoBehaviour[] colliders)
            {
                nodes = colliders.Select(item => new NodePose(item.transform)).ToArray();
                enabled = colliders.Select(item => item.isActiveAndEnabled).ToArray();
            }

            internal bool Matches(Snapshot other) =>
                !nodes.Where((node, index) => !node.Matches(other.nodes[index])).Any();

            internal bool ChangesMotion(Snapshot other) =>
                nodes.Where((node, index) => enabled[index] != other.enabled[index] ||
                    enabled[index] && !node.Matches(other.nodes[index])).Any();

            internal void Apply()
            {
                foreach (var node in nodes) node.Apply();
            }
        }

        const string PhysBoneNamespace = "VRC.SDK3.Dynamics.PhysBone.Components";
        readonly MonoBehaviour[] eligible;
        readonly NodePose[] otherNodes;
        readonly (MonoBehaviour Component, string Settings)[] dynamics;
        readonly (Renderer Part, bool Visible, float[] Weights)[] otherParts;

        internal AuthorFitFxColliderPose(Transform avatar, SkinnedMeshRenderer[] owned, Renderer[] parts, Renderer driven)
        {
            eligible = AuthorGenericFit.ExclusivePreviewColliders(avatar, owned);
            var helpers = new HashSet<Transform>(eligible.Select(item => item.transform));
            otherNodes = avatar.GetComponentsInChildren<Transform>(true)
                .Where(node => !helpers.Contains(node)).Select(node => new NodePose(node)).ToArray();
            dynamics = avatar.GetComponentsInChildren<MonoBehaviour>(true)
                .Where(component => component && (component.GetType().Namespace == PhysBoneNamespace ||
                    component.GetType().FullName == "nadena.dev.ndmf.multiplatform.components.PortableDynamicBoneCollider"))
                .Select(component => (component, EditorJsonUtility.ToJson(component))).ToArray();
            otherParts = parts.Where(part => part != driven).Select(part =>
                (part, Shown(part), part is SkinnedMeshRenderer skin && skin.sharedMesh
                    ? AuthorFitLimbClearance.ShapeWeights(skin) : null)).ToArray();
        }

        static bool Shown(Renderer part) => part && part.enabled && part.gameObject.activeInHierarchy && !part.forceRenderingOff;

        internal Snapshot Read()
        {
            if (otherNodes.Any(before => !before.Node || !before.Matches(new NodePose(before.Node))) ||
                dynamics.Any(before => !before.Component || EditorJsonUtility.ToJson(before.Component) != before.Settings) ||
                otherParts.Any(before => Shown(before.Part) != before.Visible || before.Weights != null &&
                    !SameWeights(AuthorFitLimbClearance.ShapeWeights((SkinnedMeshRenderer)before.Part), before.Weights)))
                return null;
            return new Snapshot(eligible);
        }

        internal static bool SameWeights(float[] first, float[] second) => first.Length == second.Length &&
            first.Select((weight, index) => Mathf.Abs(weight - second[index]) <= .001f).All(equal => equal);
    }
}
