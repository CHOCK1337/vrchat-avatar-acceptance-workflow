
using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorSurfaceIntersection
    {
        // Fixed geometry for one frozen diagnostic pose. The caller creates a fresh frame for
        // each pose and for each garment it solves, so earlier accepted garments are recaptured.
        internal sealed class CountFrame
        {
            readonly Renderer moving;
            readonly Vector3 origin;
            readonly PreparedLayer[] layers;

            internal CountFrame(Renderer moving, params Renderer[] opponents)
            {
                this.moving = moving;
                origin = moving.localToWorldMatrix.MultiplyPoint3x4(Vector3.zero);
                layers = new PreparedLayer[opponents.Length];
                for (int i = 0; i < layers.Length; i++)
                {
                    Validate(moving, -1, opponents[i], -1);
                    layers[i] = new PreparedLayer(AtOrigin(opponents[i], origin));
                }
            }

            // Bake the changing garment once, then compare that same trial to each fixed layer.
            internal Func<int, long, long> CaptureMoving()
            {
                if (!origin.Equals(moving.localToWorldMatrix.MultiplyPoint3x4(Vector3.zero)))
                    throw new InvalidOperationException("衣片的取样位置已改变，请重新取样。");
                var faces = AtOrigin(moving, origin);
                return (layer, limit) => layers[layer].Count(faces, limit);
            }
        }

        // The two surfaces of one renderer move together. Reuse the baked faces but compare
        // each affected welded island with the remaining ones at the same sampled pose.
        internal sealed class IslandContacts
        {
            readonly int[][] faceIslands;
            readonly (int first, int second)[] pairs;
            readonly int islandCount;

            internal IslandContacts(Mesh mesh, int[][] islands, bool[] adjusted)
            {
                islandCount = islands.Length;
                var vertexIsland = new int[mesh.vertexCount];
                for (int i = 0; i < islands.Length; i++)
                    foreach (int vertex in islands[i]) vertexIsland[vertex] = i;
                faceIslands = new int[mesh.subMeshCount][];
                for (int slot = 0; slot < faceIslands.Length; slot++)
                {
                    var indices = mesh.GetTriangles(slot);
                    faceIslands[slot] = new int[indices.Length / 3];
                    for (int i = 0; i < faceIslands[slot].Length; i++)
                        faceIslands[slot][i] = vertexIsland[indices[i * 3]];
                }

                var measured = new List<(int, int)>();
                for (int i = 0; i < islands.Length; i++)
                {
                    if (!adjusted[i]) continue;
                    for (int j = 0; j < islands.Length; j++)
                        if (i != j && (!adjusted[j] || j > i)) measured.Add((i, j));
                }
                pairs = measured.ToArray();
            }

            bool Check(Renderer renderer, long[] counts, long[] expected)
            {
                var faces = AtOrigin(renderer, renderer.localToWorldMatrix.MultiplyPoint3x4(Vector3.zero));
                var groups = new List<Face>[islandCount];
                foreach (var face in faces)
                {
                    int island = faceIslands[face.Slot][face.Triangle];
                    (groups[island] ??= new List<Face>()).Add(face);
                }
                var prepared = new PreparedLayer[islandCount];
                var moving = new Face[islandCount][];
                for (int i = 0; i < pairs.Length; i++)
                {
                    var (first, second) = pairs[i];
                    if (groups[first] == null || groups[second] == null) continue;
                    moving[first] ??= groups[first].ToArray();
                    prepared[second] ??= new PreparedLayer(groups[second].ToArray());
                    long limit = expected == null ? long.MaxValue : expected[i] + 1;
                    long count = prepared[second].Count(moving[first], limit);
                    if (expected != null && count > expected[i]) return false;
                    if (counts != null) counts[i] = count;
                }
                return true;
            }

            internal long[] Measure(Renderer renderer)
            {
                var result = new long[pairs.Length];
                Check(renderer, result, null);
                return result;
            }

            internal bool Preserves(Renderer renderer, long[] baseline) => Check(renderer, null, baseline);
        }

        static Face[] AtOrigin(Renderer renderer, Vector3 origin)
        {
            var captured = Capture(renderer, -1);
            TransformPoints(captured, origin, CancellationToken.None);
            var faces = Faces(captured, CancellationToken.None, out _);
            if (faces.Length == 0)
                throw new InvalidOperationException("所选槽没有可计算的有效三角面。");
            return faces;
        }

        sealed class PreparedLayer
        {
            readonly Face[] faces;
            readonly Node tree;
            readonly int[] order;

            internal PreparedLayer(Face[] faces)
            {
                this.faces = faces;
                tree = IndexFaces(faces, CancellationToken.None, out order);
            }

            // With a limit, this is the exact count up to that limit. A rejected trial only
            // needs enough crossings to prove it exceeded an allowed pose or layer budget.
            internal long Count(Face[] moving, long limit)
            {
                if (limit <= 0) return 0;
                long hits = 0;
                foreach (var face in moving)
                {
                    hits += Visit(tree, face, faces, order, null, CancellationToken.None, limit - hits);
                    if (hits >= limit) break;
                }
                return hits;
            }
        }
    }
}
