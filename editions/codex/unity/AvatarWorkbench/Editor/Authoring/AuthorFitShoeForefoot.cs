using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed class AuthorFitShoeForefoot
    {
        static readonly (float Forward, float Up, float Width)[] Offsets =
        {
            (.08f, -.025f, 0), (.135f, -.025f, 0), (.175f, -.025f, 0), (.21f, -.025f, 0),
            (.135f, -.045f, 0), (.175f, -.045f, 0), (.21f, -.07f, 0),
            (0, -.045f, 0), (.08f, -.045f, 0), (.12f, 0, 0), (.175f, 0, 0),
            (.135f, .03f, 0), (.135f, -.025f, .07f), (.135f, -.025f, .12f)
        };
        static readonly (float Start, float End, float Lower, float Upper)[] Tapers =
        {
            (.70f, 1.13f, .12f, .62f), (.55f, 1.10f, .10f, .45f), (.47f, 1.13f, .12f, .62f)
        };

        readonly AuthorToeCoverageGeometry.Frame[] frames;
        readonly Vector3[] source, local;
        readonly Matrix4x4[] inverse;
        readonly int[] seams;
        readonly byte[] sides;
        readonly bool[] pinned;
        readonly byte selectedSides;

        internal int Count => Offsets.Length * Tapers.Length;
        internal int ProtectedVertices => pinned.Count(value => value);

        internal AuthorFitShoeForefoot(Animator rig, SkinnedMeshRenderer shoe, AuthorParentFollow follow, byte selectedSides,
            Vector3[] positions, int[] triangles, int[] seams)
        {
            var sample = AuthorToeCoverageGeometry.SampleShoe(rig, shoe, follow);
            if ((selectedSides & sample.Covered) != selectedSides)
                throw new InvalidOperationException("框选的露肤不在已确认的鞋面一侧，请缩小选区。");
            this.selectedSides = selectedSides;
            this.seams = seams;
            source = positions;
            frames = sample.Frames;
            sides = sample.Sides;
            inverse = AuthorFitClearance.SkinInverses(shoe);
            var bones = shoe.bones;
            var active = AuthorGenericFit.ActivePhysBoneNodes(rig.transform);
            var protectedBones = Array.ConvertAll(bones, bone =>
            {
                for (var node = bone; node && node != sample.Calves[0] && node != sample.Calves[1]; node = node.parent)
                    if (active.Contains(node) || follow.SourceOf(node)) return true;
                return false;
            });
            pinned = PinIslands(shoe.sharedMesh, source, triangles, seams, protectedBones);
            local = new Vector3[positions.Length];
            for (int i = 0; i < local.Length; i++)
            {
                byte side = sides[i];
                if (side == 0) continue;
                var frame = frames[side - 1];
                local[i] = frame.Local(sample.Points[i]) / frame.Length;
            }
        }

        internal void Fill(int choice, Vector3[] result)
        {
            var offset = Offsets[choice % Offsets.Length];
            var taper = Tapers[choice / Offsets.Length];
            for (int i = 0; i < result.Length; i++)
            {
                int j = seams[i];
                byte side = sides[j];
                result[i] = source[i];
                if (pinned[i] || (side & selectedSides) == 0) continue;
                var p = local[j];
                float front = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(taper.Start, taper.End, p.z));
                float below = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(taper.Lower, taper.Upper, p.y));
                if (front * below == 0) continue;
                var f = frames[side - 1];
                var step = f.Forward * offset.Forward + f.Up * offset.Up + f.Right * (p.x * offset.Width);
                result[i] += inverse[j].MultiplyVector(step * (f.Length * front * below));
            }
        }

        internal static bool[] PinIslands(Mesh mesh, Vector3[] positions, int[] triangles, int[] seams, bool[] protectedBones)
        {
            var anchors = new bool[positions.Length];
            var counts = mesh.GetBonesPerVertex();
            var weights = mesh.GetAllBoneWeights();
            int start = 0;
            for (int i = 0; i < anchors.Length; i++)
            {
                int end = start + counts[i];
                for (; start < end; start++)
                {
                    var influence = weights[start];
                    if (influence.weight > 0 && protectedBones[influence.boneIndex]) anchors[seams[i]] = true;
                }
            }
            foreach (var island in AuthorFitLimbClearance.WeldedIslands(positions, triangles))
                if (island.Any(i => anchors[seams[i]]))
                    foreach (int i in island) anchors[seams[i]] = true;
            return Array.ConvertAll(seams, i => anchors[i]);
        }

        internal static (int Key, float Weight)[] ShapeStates(Mesh mesh, float[] current)
        {
            var states = new List<(int, float)> { (-1, 0) };
            for (int key = 0; key < mesh.blendShapeCount; key++)
            {
                var values = new SortedSet<float> { 0 };
                for (int i = 0; i < mesh.GetBlendShapeFrameCount(key); i++)
                    values.Add(mesh.GetBlendShapeFrameWeight(key, i));
                values.Remove(current[key]);
                foreach (float value in values) states.Add((key, value));
            }
            return states.ToArray();
        }

        internal static void ApplyShapeState(SkinnedMeshRenderer shoe, float[] current, (int Key, float Weight) state)
        {
            AuthorFitLimbClearance.RestoreWeights(shoe, current);
            if (state.Key >= 0) shoe.SetBlendShapeWeight(state.Key, state.Weight);
        }
    }
}
