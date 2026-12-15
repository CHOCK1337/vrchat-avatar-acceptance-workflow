
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorSurfaceIntersection
    {
        internal static Task<(long Self, long[] Neighbors)> CheckNearbyLayersAsync(Renderer cloth, Renderer[] nearby,
            CancellationToken token)
        {
            var garment = Capture(cloth, -1);
            var surroundings = Array.ConvertAll(nearby, renderer => Capture(renderer, -1));
            var origin = garment.ToWorld.MultiplyPoint3x4(Vector3.zero);
            return Task.Run(() =>
            {
                TransformPoints(garment, origin, token);
                var faces = Faces(garment, token, out _);
                var mask = Array.ConvertAll(garment.Indices, triangles =>
                    Enumerable.Repeat(true, triangles.Length / 3).ToArray());
                var index = new PreparedLayer(faces, token);
                var self = index.CountSelf(mask, long.MaxValue, token: token);
                var counts = new long[surroundings.Length];
                for (int i = 0; i < surroundings.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var surface = surroundings[i];
                    TransformPoints(surface, origin, token);
                    var opposing = Faces(surface, token, out _);
                    // Reverse traversal to reuse the garment index. Keep the original
                    // argument order of the precise triangle crossing test.
                    counts[i] = index.Count(opposing, long.MaxValue, reverse: true, token: token);
                }
                return (self, counts);
            }, token);
        }

        // For a frozen pose, bake each original layer once even when several clothes touch it.
        internal static long[,] MeasureLayerPairs(Renderer[] garments, Renderer[] layers, Vector3 origin, Action checkpoint)
        {
            var counts = new long[garments.Length, layers.Length];
            if (garments.Length == 0 || layers.Length == 0) return counts;
            var prepared = new PreparedLayer[layers.Length];
            for (int layer = 0; layer < layers.Length; layer++)
            {
                checkpoint?.Invoke();
                Validate(garments[0], -1, layers[layer], -1);
                prepared[layer] = new PreparedLayer(AtOrigin(layers[layer], origin));
            }

            for (int piece = 0; piece < garments.Length; piece++)
            {
                checkpoint?.Invoke();
                var faces = AtOrigin(garments[piece], origin);
                for (int layer = 0; layer < layers.Length; layer++)
                    counts[piece, layer] = prepared[layer].Count(faces, long.MaxValue);
            }
            return counts;
        }

        // Fixed geometry for one frozen diagnostic pose. The caller creates a fresh frame for
        // each pose and for each garment it solves, so earlier accepted garments are recaptured.
        internal sealed class CountFrame
        {
            readonly Renderer moving;
            readonly Vector3 origin;
            readonly FixedLayer[] layers;
            readonly Action checkpoint;
            FixedContacts reference;

            internal CountFrame(Renderer moving, params Renderer[] opponents)
                : this(moving, opponents, null, null) { }

            CountFrame(Renderer moving, Renderer[] opponents, Action checkpoint, CountFrame other)
            {
                this.moving = moving;
                this.checkpoint = checkpoint;
                origin = moving.localToWorldMatrix.MultiplyPoint3x4(Vector3.zero);
                bool share = other != null && origin.Equals(other.origin);
                layers = share ? other.layers : new FixedLayer[opponents.Length];
                for (int i = 0; i < layers.Length; i++)
                {
                    checkpoint?.Invoke();
                    Validate(moving, -1, opponents[i], -1);
                    if (!share) layers[i] = new FixedLayer(AtOrigin(opponents[i], origin));
                }
            }

            internal static (CountFrame First, CountFrame Second) ForPair(Renderer first, Renderer second,
                Renderer[] opponents, Action checkpoint)
            {
                var leading = new CountFrame(first, opponents, checkpoint, null);
                return (leading, new CountFrame(second, opponents, checkpoint, leading));
            }

            internal Func<int, long, long> CaptureMoving() => CaptureSample().AgainstLayer;

            internal Sample CaptureSample(CountFrame pairSpace = null)
            {
                if (!origin.Equals(moving.localToWorldMatrix.MultiplyPoint3x4(Vector3.zero)))
                    throw new InvalidOperationException("衣片的取样位置已改变，请重新取样。");
                return new Sample(this, pairSpace?.origin ?? origin);
            }

            readonly struct FaceRegion
            {
                internal readonly Vector3 Low, High;

                FaceRegion(Vector3 low, Vector3 high) { Low = low; High = high; }

                internal static FaceRegion Of(Face[] faces)
                {
                    var low = Vector3.one * float.PositiveInfinity;
                    var high = Vector3.one * float.NegativeInfinity;
                    foreach (var face in faces)
                    {
                        low = Vector3.Min(low, face.Low);
                        high = Vector3.Max(high, face.High);
                    }
                    return new FaceRegion(low, high);
                }

                internal FaceRegion Union(FaceRegion other) => new FaceRegion(Vector3.Min(Low, other.Low), Vector3.Max(High, other.High));
                internal FaceRegion Clip(FaceRegion other) => new FaceRegion(Vector3.Max(Low, other.Low), Vector3.Min(High, other.High));

                internal bool Covers(FaceRegion other) => Low.x <= other.Low.x && Low.y <= other.Low.y && Low.z <= other.Low.z &&
                    High.x >= other.High.x && High.y >= other.High.y && High.z >= other.High.z;
            }

            sealed class FixedLayer
            {
                readonly Face[] faces;
                readonly FaceRegion region;
                FaceRegion indexedRegion;
                PreparedLayer index;
                bool prepared, entireLayer;

                internal FixedLayer(Face[] faces)
                {
                    this.faces = faces;
                    region = FaceRegion.Of(faces);
                }

                internal PreparedLayer IndexFor(FaceRegion moving, FaceRegion initialRegion, Action checkpoint)
                {
                    if (!Overlap(moving.Low, moving.High, region.Low, region.High)) return null;
                    if (entireLayer) return index;
                    var needed = moving.Clip(region);
                    if (prepared && indexedRegion.Covers(needed)) return index;

                    checkpoint?.Invoke();
                    if (prepared)
                    {
                        // A later trial reached outside the indexed region. Build the full
                        // index once so additional trial shapes can use any part of the layer.
                        index = new PreparedLayer(faces);
                        entireLayer = true;
                    }
                    else
                    {
                        indexedRegion = initialRegion.Clip(region);
                        var selected = faces.Where(f => Overlap(indexedRegion.Low, indexedRegion.High, f.Low, f.High)).ToArray();
                        index = selected.Length == 0 ? null : new PreparedLayer(selected);
                        entireLayer = selected.Length == faces.Length;
                        prepared = true;
                    }
                    return index;
                }
            }

            sealed class FixedContacts
            {
                readonly Face[] original;
                readonly long[][] perFace;
                internal readonly long[] Counts;

                internal FixedContacts(Face[] original, FixedLayer[] layers, FaceRegion region, FaceRegion initialRegion, Action checkpoint)
                {
                    this.original = original;
                    perFace = new long[layers.Length][];
                    Counts = new long[layers.Length];
                    for (int i = 0; i < layers.Length; i++)
                    {
                        checkpoint?.Invoke();
                        var index = layers[i].IndexFor(region, initialRegion, checkpoint);
                        if (index != null) perFace[i] = index.CountByMovingFace(original, out Counts[i]);
                    }
                }

                internal (int[] Indices, Face[] Faces) Changes(Face[] proposed)
                {
                    if (proposed.Length != original.Length) return default;
                    var indices = new List<int>();
                    var faces = new List<Face>();
                    for (int i = 0; i < proposed.Length; i++)
                    {
                        var a = original[i];
                        var b = proposed[i];
                        if (a.Slot != b.Slot || a.Triangle != b.Triangle) return default;
                        if (a.A.Equals(b.A) && a.B.Equals(b.B) && a.C.Equals(b.C)) continue;
                        indices.Add(i);
                        faces.Add(b);
                    }
                    return (indices.ToArray(), faces.ToArray());
                }

                internal long Unchanged(int layer, int[] changed)
                {
                    long hits = Counts[layer];
                    var counts = perFace[layer];
                    if (counts == null) return 0;
                    foreach (int i in changed) hits -= counts[i];
                    return hits;
                }
            }

            internal sealed class Sample
            {
                readonly CountFrame frame;
                readonly Face[] faces;
                readonly Vector3 pairOrigin;
                readonly Surface pairGeometry;
                readonly FixedContacts baseline;
                readonly int[] edited;
                readonly Face[] editedFaces;
                readonly FaceRegion region, editedRegion;
                Face[] pairFaces;
                FixedLayer pairIndex;

                internal Sample(CountFrame frame, Vector3 pairOrigin)
                {
                    this.frame = frame;
                    this.pairOrigin = pairOrigin;
                    if (frame.origin.Equals(pairOrigin))
                        faces = AtOrigin(frame.moving, frame.origin);
                    else
                    {
                        // Keep the original local vertices from the same bake for the other origin.
                        pairGeometry = Capture(frame.moving, -1);
                        var local = pairGeometry.Points;
                        pairGeometry.Points = (Vector3[])local.Clone();
                        faces = AtOrigin(pairGeometry, frame.origin);
                        pairGeometry.Points = local;
                    }
                    region = FaceRegion.Of(faces);
                    baseline = frame.reference;
                    if (baseline != null)
                    {
                        (edited, editedFaces) = baseline.Changes(faces);
                        if (editedFaces != null) editedRegion = FaceRegion.Of(editedFaces);
                    }
                }

                internal long[] RecordFixedContacts() => RecordFixedContacts(null);

                internal long[] RecordFixedContacts(Sample paired)
                {
                    var coverage = paired != null && ReferenceEquals(frame.layers, paired.frame.layers) ? region.Union(paired.region) : region;
                    frame.reference = new FixedContacts(faces, frame.layers, region, coverage, frame.checkpoint);
                    return frame.reference.Counts;
                }

                internal long AgainstLayer(int layer, long limit)
                {
                    if (limit <= 0) return 0;
                    // Recount changed faces with the original predicate and limit.
                    long unchanged = edited == null ? 0 : baseline.Unchanged(layer, edited);
                    if (unchanged >= limit) return limit;
                    var query = edited == null ? region : editedRegion;
                    var index = frame.layers[layer].IndexFor(query, query, frame.checkpoint);
                    return unchanged + (index?.Count(editedFaces ?? faces, limit - unchanged) ?? 0);
                }

                // The leading cloth stays at this trial geometry while the neighbor is adjusted.
                // Keep the original scan's origin and triangle order in the crossing predicate.
                internal long AgainstMoving(Sample other, long limit)
                {
                    Validate(frame.moving, -1, other.frame.moving, -1);
                    if (!frame.origin.Equals(other.pairOrigin))
                        throw new InvalidOperationException("两件衣片的交面取样坐标不一致，请重新取样。");
                    var opposing = other.pairGeometry == null ? other.faces :
                        (other.pairFaces ??= AtOrigin(other.pairGeometry, other.pairOrigin));
                    var search = FaceRegion.Of(opposing);
                    var index = (pairIndex ??= new FixedLayer(faces)).IndexFor(search, search, frame.checkpoint);
                    return index?.Count(opposing, limit, reverse: true) ?? 0;
                }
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

            internal bool Preserves(Renderer[] opponents) => !FirstRegression(opponents);

            internal Renderer FirstRegression(Renderer[] opponents)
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
                    if (layer.Count(proposed, before + 1) > before) return opponent;
                }
                return null;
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

            internal Dictionary<(int Slot, int Triangle), long> ContactsByFace(bool[][] edited)
            {
                var contacts = new Dictionary<(int, int), long>();
                layer?.CountSelf(edited, long.MaxValue, contacts);
                return contacts;
            }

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
            => AtOrigin(Capture(renderer, -1), origin, edited);

        static Face[] AtOrigin(Surface captured, Vector3 origin, bool[][] edited = null)
        {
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

        // For fixed opponents, unedited triangles contribute the same count in both states.
        internal static Dictionary<(int Slot, int Triangle), long> EditedLayerContacts(Renderer moving, Renderer opponent,
            bool[][] edited)
        {
            var origin = moving.localToWorldMatrix.MultiplyPoint3x4(Vector3.zero);
            var faces = AtOrigin(moving, origin, edited);
            var low = Vector3.one * float.PositiveInfinity;
            var high = Vector3.one * float.NegativeInfinity;
            foreach (var face in faces)
            {
                low = Vector3.Min(low, face.Low);
                high = Vector3.Max(high, face.High);
            }
            var result = new Dictionary<(int, int), long>();
            if (faces.Length == 0) return result;
            var opposing = InRegion(AtOrigin(opponent, origin), low, high);
            if (opposing.Length == 0) return result;
            var counts = new PreparedLayer(opposing).CountByMovingFace(faces, out _);
            for (int i = 0; i < faces.Length; i++)
                if (counts[i] > 0) result.Add((faces[i].Slot, faces[i].Triangle), counts[i]);
            return result;
        }

        sealed class PreparedLayer
        {
            readonly Face[] faces;
            readonly Node tree;
            readonly int[] order;

            internal PreparedLayer(Face[] faces, CancellationToken token = default)
            {
                this.faces = faces;
                tree = IndexFaces(faces, token, out order);
            }

            internal long CountSelf(bool[][] edited, long limit, Dictionary<(int Slot, int Triangle), long> contacts = null,
                CancellationToken token = default)
            {
                if (limit <= 0) return 0;
                long hits = 0;
                foreach (var face in faces)
                {
                    if (!edited[face.Slot][face.Triangle]) continue;
                    long crossings = Visit(tree, face, faces, order, null, token, limit - hits, edited);
                    if (crossings > 0) contacts?.Add((face.Slot, face.Triangle), crossings);
                    hits += crossings;
                    if (hits >= limit) break;
                }
                return hits;
            }

            internal long[] CountByMovingFace(Face[] moving, out long total)
            {
                total = 0;
                var counts = new long[moving.Length];
                for (int i = 0; i < moving.Length; i++)
                {
                    counts[i] = Visit(tree, moving[i], faces, order, null, CancellationToken.None, long.MaxValue);
                    total += counts[i];
                }
                return counts;
            }

            // With a limit, this is the exact count up to that limit. A rejected trial only
            // needs enough crossings to prove it exceeded an allowed pose or layer budget.
            internal long Count(Face[] moving, long limit, bool reverse = false, CancellationToken token = default)
            {
                if (limit <= 0) return 0;
                long hits = 0;
                foreach (var face in moving)
                {
                    hits += Visit(tree, face, faces, order, null, token, limit - hits, reverse: reverse);
                    if (hits >= limit) break;
                }
                return hits;
            }
        }
    }
}
