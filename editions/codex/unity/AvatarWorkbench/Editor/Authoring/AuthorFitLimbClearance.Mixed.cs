using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorFitLimbClearance
    {
        internal sealed class MixedLimbEnvelope
        {
            readonly List<Move> moves = new List<Move>();

            internal int LimbCount { get; private set; }
            internal bool HasOpposingLimb { get; private set; }
            internal AuthorSurfaceIntersection.IslandContacts Contacts { get; private set; }

            struct Move
            {
                internal int[] Seams;
                internal Vector3 Upper, Lower, InwardUpper, InwardLower;
                internal float Limit;
            }

            internal static MixedLimbEnvelope Capture(Mesh source, Segment[] segments, int[] primary, int[] owners)
            {
                var vertices = source.vertices;
                var counts = source.GetBonesPerVertex();
                var weights = source.GetAllBoneWeights();
                var offsets = new int[vertices.Length];
                for (int i = 1; i < offsets.Length; i++)
                    offsets[i] = offsets[i - 1] + counts[i - 1];

                var envelope = new MixedLimbEnvelope();
                var upperWeights = new float[vertices.Length];
                var lowerWeights = new float[vertices.Length];
                var limbSlots = new HashSet<int>(segments.Select(s => s.Slot));
                var islands = WeldedIslands(vertices, source.triangles);
                var adjusted = new bool[islands.Length];
                var usedRoles = new HashSet<HumanBodyBones>(primary.Where(i => i >= 0).Select(i => segments[i].Role));

                Vector3 TowardOther(Segment segment)
                {
                    var mirrored = Mirror(segment.Role);
                    if (mirrored == HumanBodyBones.LastBone || !usedRoles.Contains(mirrored)) return Vector3.zero;
                    var other = segments.First(s => s.Role == mirrored);
                    return Vector3.ProjectOnPlane(other.Origin - segment.Origin, segment.Axis).normalized;
                }

                for (int index = 0; index < islands.Length; index++)
                {
                    var island = islands[index];
                    if (owners[island[0]] >= 0) continue;
                    var anchors = island.Select(i => primary[i]).Where(i => i >= 0).Distinct().ToArray();
                    if (anchors.Length != 2) continue;

                    var upper = segments[anchors[0]];
                    var lower = segments[anchors[1]];
                    if (lower.EndSlot == upper.Slot) (upper, lower) = (lower, upper);
                    if (upper.EndSlot != lower.Slot) continue;
                    int supported = 0;
                    bool otherLimb = false;
                    foreach (int vertex in island)
                    {
                        float up = 0f, down = 0f, other = 0f;
                        int end = offsets[vertex] + counts[vertex];
                        for (int i = offsets[vertex]; i < end; i++)
                        {
                            var influence = weights[i];
                            if (influence.boneIndex == upper.Slot) up += influence.weight;
                            else if (influence.boneIndex == lower.Slot) down += influence.weight;
                            else if (limbSlots.Contains(influence.boneIndex)) other += influence.weight;
                        }
                        if (up + down >= .9f) supported++;
                        if (other > .05f) otherLimb = true;
                        upperWeights[vertex] = up;
                        lowerWeights[vertex] = down;
                    }
                    if (otherLimb || supported * 3 < island.Length * 2) continue;
                    int movesBefore = envelope.moves.Count;
                    var upperInward = TowardOther(upper);
                    var lowerInward = TowardOther(lower);

                    foreach (var group in island.GroupBy(i => vertices[i]))
                    {
                        var point = group.Key;
                        float along = Vector3.Dot(point - lower.Origin, lower.Axis) / lower.Length;
                        // Leave the distal cuff, foot, and neighboring layers room to retain their authored fit.
                        float fade = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((.94f - along) / .17f));
                        if (fade == 0f) continue;
                        var seams = group.ToArray();
                        var move = new Move
                        {
                            Seams = seams,
                            Upper = Vector3.ProjectOnPlane(point - upper.Origin, upper.Axis) *
                                (seams.Average(i => upperWeights[i]) * fade),
                            Lower = Vector3.ProjectOnPlane(point - lower.Origin, lower.Axis) *
                                (seams.Average(i => lowerWeights[i]) * fade),
                            Limit = lower.Length * .045f
                        };
                        if (move.Upper == Vector3.zero && move.Lower == Vector3.zero) continue;
                        move.InwardUpper = upperInward * Mathf.Max(0, Vector3.Dot(move.Upper, upperInward));
                        move.InwardLower = lowerInward * Mathf.Max(0, Vector3.Dot(move.Lower, lowerInward));
                        envelope.moves.Add(move);
                    }

                    if (movesBefore == envelope.moves.Count) continue;
                    adjusted[index] = true;
                    envelope.LimbCount++;
                    envelope.HasOpposingLimb |= upperInward != Vector3.zero || lowerInward != Vector3.zero;
                }
                if (envelope.moves.Count == 0) return null;
                if (islands.Length > 1) envelope.Contacts = new AuthorSurfaceIntersection.IslandContacts(source, islands, adjusted);
                return envelope;
            }

            internal static bool SameSurface(Mesh source, Mesh target, Vector3[] sourceVertices)
            {
                if (source.subMeshCount != target.subMeshCount || !sourceVertices.SequenceEqual(target.vertices)) return false;
                for (int slot = 0; slot < source.subMeshCount; slot++)
                    if (!source.GetTriangles(slot).SequenceEqual(target.GetTriangles(slot))) return false;
                return true;
            }

            static HumanBodyBones Mirror(HumanBodyBones role)
            {
                switch (role)
                {
                    case HumanBodyBones.LeftUpperLeg: return HumanBodyBones.RightUpperLeg;
                    case HumanBodyBones.RightUpperLeg: return HumanBodyBones.LeftUpperLeg;
                    case HumanBodyBones.LeftLowerLeg: return HumanBodyBones.RightLowerLeg;
                    case HumanBodyBones.RightLowerLeg: return HumanBodyBones.LeftLowerLeg;
                    case HumanBodyBones.LeftUpperArm: return HumanBodyBones.RightUpperArm;
                    case HumanBodyBones.RightUpperArm: return HumanBodyBones.LeftUpperArm;
                    case HumanBodyBones.LeftLowerArm: return HumanBodyBones.RightLowerArm;
                    case HumanBodyBones.RightLowerArm: return HumanBodyBones.LeftLowerArm;
                    default: return HumanBodyBones.LastBone;
                }
            }

            internal Vector3[] Propose(Vector3[] vertices, float upper, float lower, float reserve = 0f)
            {
                var result = (Vector3[])vertices.Clone();
                foreach (var move in moves)
                {
                    var delta = (move.Upper - reserve * move.InwardUpper) * upper +
                        (move.Lower - reserve * move.InwardLower) * lower;
                    delta = Vector3.ClampMagnitude(delta, move.Limit);
                    foreach (int vertex in move.Seams) result[vertex] += delta;
                }
                return result;
            }
        }
    }
}
