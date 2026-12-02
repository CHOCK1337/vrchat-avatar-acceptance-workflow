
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

        // The opponent geometry is fixed within the replayed frame. Contacts on all
        // unchanged faces cancel. Only faces inside the union of both edits can intersect.
        internal sealed class EditedLayerFrame
        {
            readonly Renderer moving;
            readonly Vector3 origin;
            readonly bool[][] edited;
            readonly Face[] original;

            internal EditedLayerFrame(Renderer moving, bool[][] edited)
            {
                this.moving = moving;
                this.edited = edited;
                origin = moving.localToWorldMatrix.MultiplyPoint3x4(Vector3.zero);
                original = AtOrigin(moving, origin, edited);
            }

            internal bool Preserves(Renderer[] opponents)
            {
                if (!origin.Equals(moving.localToWorldMatrix.MultiplyPoint3x4(Vector3.zero)))
                    throw new InvalidOperationException("衣片的取样位置已改变，请重新取样。");
                var proposed = AtOrigin(moving, origin, edited);
                var low = Vector3.one * float.PositiveInfinity;
                var high = Vector3.one * float.NegativeInfinity;
                ExpandBounds(original, ref low, ref high);
                ExpandBounds(proposed, ref low, ref high);
                foreach (var opponent in opponents)
                {
                    var faces = InRegion(AtOrigin(opponent, origin), low, high);
                    if (faces.Length == 0) continue;
                    var layer = new PreparedLayer(faces);
                    long before = layer.Count(original, long.MaxValue);
                    if (layer.Count(proposed, before + 1) > before) return false;
                }
                return true;
            }

            static void ExpandBounds(Face[] faces, ref Vector3 low, ref Vector3 high)
            {
                foreach (var face in faces)
                {
                    low = Vector3.Min(low, face.Low);
                    high = Vector3.Max(high, face.High);
                }
            }
        }

        // Use the same triangle identities for the original and proposed geometry.
        internal sealed class EditedContactFrame
        {
            readonly PreparedLayer layer;

            internal EditedContactFrame(Renderer renderer) : this(renderer, null) { }

            internal EditedContactFrame(Renderer renderer, bool[][] edited)
            {
                var origin = renderer.localToWorldMatrix.MultiplyPoint3x4(Vector3.zero);
                var faces = AtOrigin(renderer, origin);
                if (edited != null) faces = AroundEdit(faces, edited);
                if (faces.Length > 0) layer = new PreparedLayer(faces);
            }

            static Face[] AroundEdit(Face[] faces, bool[][] edited)
            {
                var low = Vector3.one * float.PositiveInfinity;
                var high = Vector3.one * float.NegativeInfinity;
                foreach (var face in faces)
                {
                    if (!edited[face.Slot][face.Triangle]) continue;
                    low = Vector3.Min(low, face.Low);
                    high = Vector3.Max(high, face.High);
                }

                return InRegion(faces, low, high);
            }

            internal static bool[][] ChangedFaces(AuthorMeshFold.Snapshot original, Vector3[] proposed)
            {
                var edited = new bool[proposed.Length];
                for (int i = 0; i < edited.Length; i++) edited[i] = !original.Positions[i].Equals(proposed[i]);
                var result = new bool[original.Indices.Length][];
                for (int slot = 0; slot < result.Length; slot++)
                {
                    var indices = original.Indices[slot];
                    var faces = result[slot] = new bool[indices.Length / 3];
                    for (int f = 0, j = 0; f < faces.Length; f++, j += 3)
                        faces[f] = edited[indices[j]] || edited[indices[j + 1]] || edited[indices[j + 2]];
                }
                return result;
            }

            internal long Count(bool[][] edited, long limit = long.MaxValue) => layer?.CountSelf(edited, limit) ?? 0;

            internal bool Preserves(Renderer proposed, bool[][] edited)
            {
                long before = Count(edited);
                return new EditedContactFrame(proposed, edited).Count(edited, before + 1) <= before;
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

        static Face[] AtOrigin(Renderer renderer, Vector3 origin, bool[][] edited = null)
        {
            var captured = Capture(renderer, -1);
            TransformPoints(captured, origin, CancellationToken.None);
            var faces = Faces(captured, CancellationToken.None, out _, edited);
            if (faces.Length == 0 && edited == null)
                throw new InvalidOperationException("所选槽没有可计算的有效三角面。");
            return faces;
        }

        static Face[] InRegion(Face[] faces, Vector3 low, Vector3 high)
        {
            int kept = 0;
            foreach (var face in faces)
                if (Overlap(low, high, face.Low, face.High)) faces[kept++] = face;
            if (kept != faces.Length) Array.Resize(ref faces, kept);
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

            internal long CountSelf(bool[][] edited, long limit)
            {
                if (limit <= 0) return 0;
                long hits = 0;
                foreach (var face in faces)
                {
                    if (!edited[face.Slot][face.Triangle]) continue;
                    hits += Visit(tree, face, faces, order, null, CancellationToken.None, limit - hits, edited);
                    if (hits >= limit) break;
                }
                return hits;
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
