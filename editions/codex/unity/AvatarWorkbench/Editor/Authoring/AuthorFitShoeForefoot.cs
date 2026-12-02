using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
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
        static readonly (float Pitch, float Lift, float Forward)[] ContactOffsets =
        {
            (10f, .12f, .075f), (0f, .26f, .075f), (15f, .14f, .075f), (25f, .11f, .08f),
            (30f, .16f, .06f), (12f, .15f, .15f), (0f, .33f, .115f), (6f, .25f, .18f), (25f, .18f, .155f)
        };
        static readonly float[] ContactFades = { .32f, .18f };
        static readonly (float Forward, float Rise, float Width)[] RaisedShellOffsets =
        {
            (.08f, .22f, 0), (.12f, .22f, 0), (.08f, .28f, 0), (.12f, .28f, 0), (.08f, .32f, 0), (.12f, .32f, 0),
            (.08f, .22f, .18f), (.12f, .22f, .18f), (.08f, .28f, .18f), (.12f, .28f, .18f), (.08f, .32f, .18f), (.12f, .32f, .18f),
            (.08f, .22f, .24f), (.12f, .22f, .24f), (.08f, .28f, .24f), (.12f, .28f, .24f), (.08f, .32f, .24f), (.12f, .32f, .24f)
        };

        readonly AuthorToeCoverageGeometry.Frame[] frames;
        readonly Vector3[] source, local;
        readonly Matrix4x4[] inverse;
        readonly int[] seams;
        readonly byte[] sides;
        readonly bool[] pinned;
        readonly byte selectedSides;
        readonly byte[] raisedShellSides;
        readonly Vector3[] posed;
        readonly float[] contactDistances;

        static int FreeOptions => Offsets.Length * Tapers.Length;
        int ContactOptions => contactDistances == null ? 0 : ContactOffsets.Length * ContactFades.Length;
        internal int Count => FreeOptions + ContactOptions + RaisedShellOffsets.Length * raisedShellSides.Length;
        internal int ProtectedVertices => pinned.Count(value => value);

        internal AuthorFitShoeForefoot(Animator rig, SkinnedMeshRenderer shoe, AuthorParentFollow follow, byte selectedSides,
            Vector3[] positions, int[] triangles, int[] seams, bool[] sourceContacts = null)
        {
            var sample = AuthorToeCoverageGeometry.SampleShoe(rig, shoe, follow);
            if ((selectedSides & sample.Covered) != selectedSides)
                throw new InvalidOperationException("框选的露肤不在已确认的鞋面一侧，请缩小选区。");
            this.selectedSides = selectedSides;
            raisedShellSides = new byte[] { 1, 2 }.Where(side => (selectedSides & side) != 0).ToArray();
            this.seams = seams;
            source = positions;
            frames = sample.Frames;
            posed = sample.Points;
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
            if (sourceContacts?.Any(mark => mark) == true)
            {
                var held = Enumerable.Range(0, source.Length).Where(i => sourceContacts[i])
                    .Select(i => seams[i]).Distinct().ToLookup(i => sides[i]);
                contactDistances = Enumerable.Range(0, source.Length).Select(i =>
                {
                    byte side = sides[i];
                    if (side == 0 || !held.Contains(side)) return 0f;
                    return held[side].Min(j => (posed[i] - posed[j]).magnitude) / frames[side - 1].Length;
                }).ToArray();
            }
        }

        internal void Fill(int choice, Vector3[] result, Vector3[] accepted)
        {
            if (choice >= FreeOptions + ContactOptions)
            {
                FillRaisedShell(choice - FreeOptions - ContactOptions, result, accepted);
                return;
            }
            if (choice >= FreeOptions)
            {
                FillWithSourceContacts(choice - FreeOptions, result);
                return;
            }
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

        void FillRaisedShell(int choice, Vector3[] result, Vector3[] accepted)
        {
            var option = RaisedShellOffsets[choice % RaisedShellOffsets.Length];
            byte adjustedSide = raisedShellSides[choice / RaisedShellOffsets.Length];
            var frame = frames[adjustedSide - 1];
            Array.Copy(accepted ?? source, result, result.Length);
            for (int i = 0; i < result.Length; i++)
            {
                int j = seams[i];
                if (pinned[i] || sides[j] != adjustedSide) continue;
                var localOffset = RaisedShellOffset(local[j], option.Forward, option.Rise, option.Width);
                var worldOffset = frame.Right * localOffset.x + frame.Up * localOffset.y + frame.Forward * localOffset.z;
                result[i] = source[i] + inverse[j].MultiplyVector(worldOffset * frame.Length);
            }
        }

        // Raise the toe shell in foot coordinates while keeping the ankle fixed and the local sole height.
        internal static Vector3 RaisedShellOffset(Vector3 point, float forward, float rise, float width)
        {
            float front = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.75f, 1.12f, point.z));
            float aboveSole = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(-.65f, -.16f, point.y));
            return front * new Vector3(width * point.x, rise * aboveSole, forward);
        }

        void FillWithSourceContacts(int choice, Vector3[] result)
        {
            var adjustment = ContactOffsets[choice % ContactOffsets.Length];
            float fade = ContactFades[choice / ContactOffsets.Length];
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = source[i];
                int j = seams[i];
                byte side = sides[j];
                if (pinned[i] || (side & selectedSides) == 0 || contactDistances[j] == 0) continue;
                var point = local[j];
                var frame = frames[side - 1];
                var arm = posed[j] - frame.Ankle;
                var rotated = Quaternion.AngleAxis(-adjustment.Pitch, frame.Right) * arm;
                var offset = rotated - arm + (frame.Up * adjustment.Lift + frame.Forward * adjustment.Forward) * frame.Length;
                float width = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0, fade, contactDistances[j]));
                float front = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.18f, .73f, point.z));
                float low = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.17f, .60f, point.y));
                result[i] += inverse[j].MultiplyVector(offset) * (width * front * low);
            }
        }

        internal static bool[] SourceContacts(AuthorGarmentFitBuild.FitReport report,
            AuthorGarmentFitBuild.PartReport shoe, IEnumerable<AuthorGarmentFitBuild.PartReport> neighbors, Mesh fitted)
        {
            if (string.IsNullOrEmpty(report.garment) || string.IsNullOrEmpty(report.garmentId)) return null;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(report.garment);
            if (!prefab || AuthorAssets.ObjectId(prefab) != report.garmentId) return null;

            SkinnedMeshRenderer Find(Transform root, AuthorGarmentFitBuild.PartReport row)
            {
                var part = AuthorGarmentFitReportReview.At(root, row.path);
                return part && !string.IsNullOrEmpty(row.sourceMesh) &&
                    AuthorAssets.ObjectId(part.sharedMesh) == row.sourceMesh ? part : null;
            }

            var original = Find(prefab.transform, shoe);
            if (!original || !SameTriangleOrder(original.sharedMesh, fitted)) return null;
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var root = ((GameObject)PrefabUtility.InstantiatePrefab(prefab, scene)).transform;
                var displayed = Find(root, shoe);
                if (!displayed) return null;
                var topology = AuthorMeshFold.Capture(displayed.sharedMesh).Indices;
                var locked = new bool[displayed.sharedMesh.vertexCount];
                foreach (var row in neighbors)
                {
                    var cloth = Find(root, row);
                    if (!cloth || cloth == displayed || !cloth.bounds.Intersects(displayed.bounds)) continue;
                    foreach (var face in AuthorSurfaceIntersection.ContactCountsByFace(displayed, cloth).Keys)
                    {
                        var indices = topology[face.Slot];
                        for (int j = 0; j < 3; j++) locked[indices[3 * face.Triangle + j]] = true;
                    }
                }
                return locked;
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        internal static bool SameTriangleOrder(Mesh reference, Mesh fitted)
        {
            if (!reference || !fitted || reference.vertexCount != fitted.vertexCount ||
                reference.subMeshCount != fitted.subMeshCount) return false;
            var a = AuthorMeshFold.Capture(reference).Indices;
            var b = AuthorMeshFold.Capture(fitted).Indices;
            return a.Zip(b, (original, current) => original.SequenceEqual(current)).All(equal => equal);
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
