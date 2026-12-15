using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    // Triangle membership stays fixed while only the vertices and blend weights are changed.
    internal sealed class AuthorHandContactRegions
    {
        internal const int Left = 0, Right = 1, FirstFinger = 2;
        static readonly string[] FingerNames = { "拇指", "食指", "中指", "无名指", "小指" };
        readonly ushort[][] membership;
        readonly ushort present;
        internal int Count { get; }

        internal static AuthorHandContactRegions Create(Animator rig, SkinnedMeshRenderer garment, int[][] indices, int hands)
        {
            var roots = new Transform[FirstFinger + 2 * FingerNames.Length][];
            for (int side = Left; side <= Right; side++)
            {
                bool active = (hands & (1 << side)) != 0;
                var wrist = side == Left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand;
                roots[side] = active ? new[] { rig.GetBoneTransform(wrist) } : Array.Empty<Transform>();
                for (int finger = 0; finger < FingerNames.Length; finger++)
                {
                    int start = (int)FingerBone(FirstFinger + side * FingerNames.Length + finger);
                    roots[FirstFinger + side * FingerNames.Length + finger] = active
                        ? Enumerable.Range(start, 3).Select(i => rig.GetBoneTransform((HumanBodyBones)i)).Where(b => b).ToArray()
                        : Array.Empty<Transform>();
                }
            }
            return new AuthorHandContactRegions(garment, indices, roots);
        }

        internal static HumanBodyBones FingerBone(int region)
        {
            int digit = region - FirstFinger;
            return (HumanBodyBones)((digit < FingerNames.Length ? (int)HumanBodyBones.LeftThumbProximal :
                (int)HumanBodyBones.RightThumbProximal) + 3 * (digit % FingerNames.Length));
        }

        internal static string FingerName(int region)
        {
            int digit = region - FirstFinger;
            return (digit < FingerNames.Length ? "左" : "右") + FingerNames[digit % FingerNames.Length];
        }

        internal AuthorHandContactRegions(SkinnedMeshRenderer garment, int[][] indices, Transform[][] roots)
        {
            Count = roots.Length;
            var bones = garment.bones;
            var boneMasks = new ushort[bones.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                var bone = bones[i];
                if (!bone) continue;
                for (int region = 0; region < Count; region++)
                    if (roots[region].Any(root => root && bone.IsChildOf(root)))
                        boneMasks[i] |= (ushort)(1 << region);
            }

            var mesh = garment.sharedMesh;
            var perVertex = mesh.GetBonesPerVertex();
            var weights = mesh.GetAllBoneWeights();
            if (perVertex.Length != mesh.vertexCount)
                throw new InvalidOperationException("当前蒙皮衣片没有可读取的逐顶点骨权重。");
            var vertices = new ushort[mesh.vertexCount];
            var influence = new float[Count];
            int cursor = 0;
            for (int v = 0; v < vertices.Length; v++)
            {
                Array.Clear(influence, 0, influence.Length);
                for (int j = 0; j < perVertex[v]; j++)
                {
                    var weight = weights[cursor++];
                    if (weight.weight <= 0) continue;
                    if ((uint)weight.boneIndex >= (uint)bones.Length || !bones[weight.boneIndex])
                        throw new InvalidOperationException("蒙皮权重引用了缺失的骨骼，请先复核绑定。");
                    ushort mask = boneMasks[weight.boneIndex];
                    for (int region = 0; region < Count; region++)
                        if ((mask & (1 << region)) != 0) influence[region] += weight.weight;
                }
                for (int region = 0; region < Count; region++)
                    if (influence[region] > .5f) vertices[v] |= (ushort)(1 << region);
            }

            membership = new ushort[indices.Length][];
            for (int slot = 0; slot < indices.Length; slot++)
            {
                var faces = indices[slot];
                membership[slot] = new ushort[faces.Length / 3];
                for (int face = 0; face < membership[slot].Length; face++)
                {
                    int t = face * 3;
                    ushort scope = (ushort)(vertices[faces[t]] & vertices[faces[t + 1]] & vertices[faces[t + 2]]);
                    membership[slot][face] = scope;
                    present |= scope;
                }
            }
        }

        internal bool HasFaces(int region) => (present & (1 << region)) != 0;

        internal bool Includes(int region, (int Slot, int Triangle) face) =>
            (membership[face.Slot][face.Triangle] & (1 << region)) != 0;

        internal long[] CountPairs(IReadOnlyDictionary<(int Slot, int Triangle), long> contacts)
        {
            var result = new long[Count];
            foreach (var hit in contacts)
            {
                ushort scope = membership[hit.Key.Slot][hit.Key.Triangle];
                for (int region = 0; region < Count; region++)
                    if ((scope & (1 << region)) != 0) result[region] += hit.Value;
            }
            return result;
        }
    }
}
