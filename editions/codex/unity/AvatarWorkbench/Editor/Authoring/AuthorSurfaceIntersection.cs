using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorSurfaceIntersection
    {
        // In world-space metres. Shared edges and coplanar surfaces are not transverse crossings.
        const float Epsilon = .000001f;
        const int CellsPerAxis = 4;
        internal const int SampleLimit = CellsPerAxis * CellsPerAxis * CellsPerAxis;

        internal sealed class Sample
        {
            public int FirstSlot, FirstTriangle, SecondSlot, SecondTriangle;
            public Vector3 WorldStart, WorldEnd;
            public Vector3 WorldPoint => (WorldStart + WorldEnd) * .5f;
        }

        internal enum ContactSet { All, Outside, Accessory }

        internal sealed class Result
        {
            public long CrossingPairs;
            internal Bounds FirstWorldBounds, SecondWorldBounds;
            internal Result Outside, Accessory;
            internal int OpposingFaces;

            internal Result For(ContactSet set)
            {
                switch (set)
                {
                    case ContactSet.Outside: return Outside;
                    case ContactSet.Accessory: return Accessory;
                    default: return this;
                }
            }

            internal void IncludeOpposing(Vector3 low, Vector3 high)
            {
                if (OpposingFaces++ == 0) SecondWorldBounds.SetMinMax(low, high);
                else { SecondWorldBounds.Encapsulate(low); SecondWorldBounds.Encapsulate(high); }
            }
            public int FirstExcluded, SecondExcluded;
            public readonly List<Sample> Samples = new List<Sample>();
            internal List<(int Slot, int Triangle)> FirstContacts;
            internal int RepresentativeRegionCount;

            internal int NextRegionIndex(int current)
            {
                if (RepresentativeRegionCount == 0) return -1;
                return current >= 0 && current < RepresentativeRegionCount - 1 ? current + 1 : 0;
            }
        }

        sealed class Surface
        {
            public Vector3[] Points;
            public Matrix4x4 ToWorld;
            public int FirstSlot;
            public int[][] Indices;
            public bool[] VertexMask, AccessoryVertices;
        }

        struct Face
        {
            public Vector3 A, B, C, Normal, Low, High;
            public int Slot, Triangle;
            public bool OnAccessory;
        }

        sealed class SampleGrid
        {
            struct Cell
            {
                public Sample Representative;
                public float LengthSquared;
                public bool SharesInitialSample;
            }

            readonly Cell[] cells = new Cell[SampleLimit];
            readonly Vector3 low, scale, origin;
            readonly Result result;
            readonly SampleGrid outside, accessory;

            internal SampleGrid(Result result, Vector3 low, Vector3 high, Vector3 origin)
            {
                this.result = result;
                if (result.Accessory != null)
                {
                    outside = new SampleGrid(result.Outside, low, high, origin);
                    accessory = new SampleGrid(result.Accessory, low, high, origin);
                }
                this.low = low;
                this.origin = origin;
                var size = high - low;
                scale = new Vector3(AxisScale(size.x), AxisScale(size.y), AxisScale(size.z));
            }

            static float AxisScale(float extent) => extent > Epsilon ? CellsPerAxis / extent : 0f;
            static int CellAxis(float scaled) => Mathf.Clamp((int)scaled, 0, CellsPerAxis - 1);

            internal void Record(Face a, Face b, Vector3 start, Vector3 end)
            {
                // Route every hit before applying the display sample cap to the combined set.
                if (accessory != null) (b.OnAccessory ? accessory : outside).Record(a, b, start, end);
                bool initial = result.CrossingPairs++ < SampleLimit;
                var position = Vector3.Scale((start + end) * .5f - low, scale);
                int index = CellAxis(position.x) + CellsPerAxis * (CellAxis(position.y) + CellsPerAxis * CellAxis(position.z));
                ref var cell = ref cells[index];
                float lengthSquared = (end - start).sqrMagnitude;
                bool representsCell = cell.Representative == null || lengthSquared > cell.LengthSquared;
                if (!initial && !representsCell) return;

                // A cell may reuse its sample once it no longer aliases the original traversal list.
                var sample = initial || cell.SharesInitialSample || cell.Representative == null ? new Sample() : cell.Representative;
                sample.FirstSlot = a.Slot;
                sample.FirstTriangle = a.Triangle;
                sample.SecondSlot = b.Slot;
                sample.SecondTriangle = b.Triangle;
                sample.WorldStart = origin + start;
                sample.WorldEnd = origin + end;
                if (initial) result.Samples.Add(sample);
                if (representsCell)
                    cell = new Cell { Representative = sample, LengthSquared = lengthSquared, SharesInitialSample = initial };
            }

            internal void Finish()
            {
                outside?.Finish();
                accessory?.Finish();
                if (result.CrossingPairs <= SampleLimit) return;
                var selected = new List<Sample>(SampleLimit);
                foreach (var cell in cells)
                    if (cell.Representative != null) selected.Add(cell.Representative);
                result.RepresentativeRegionCount = selected.Count;
                foreach (var sample in result.Samples)
                {
                    if (selected.Count == SampleLimit) break;
                    if (!selected.Contains(sample)) selected.Add(sample);
                }
                result.Samples.Clear();
                result.Samples.AddRange(selected);
            }
        }

        sealed class Node
        {
            public Vector3 Low, High;
            public int Start, Count;
            public Node Left, Right;
        }

        sealed class AxisComparer : IComparer<int>
        {
            readonly Face[] faces;
            readonly int axis;

            public AxisComparer(Face[] faces, int axis)
            {
                this.faces = faces;
                this.axis = axis;
            }

            public int Compare(int x, int y)
            {
                var a = faces[x];
                var b = faces[y];
                return (a.Low[axis] + a.High[axis]).CompareTo(b.Low[axis] + b.High[axis]);
            }
        }

        internal static Mesh MeshOf(Renderer renderer)
        {
            if (!renderer) return null;
            if (renderer is SkinnedMeshRenderer skin) return skin.sharedMesh;
            if (renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter)) return filter.sharedMesh;
            return null;
        }

        static void Validate(Renderer a, int slotA, Renderer b, int slotB, bool splitByBone = false)
        {
            if (!a || !b) throw new InvalidOperationException("请选择两个网格部件。");
            if (!splitByBone && a == b && (slotA < 0 || slotB < 0 || slotA == slotB))
                throw new InvalidOperationException("比较已合并的衣片时，请在同一渲染器上明确选择两个不同的材质槽。");
            if (EditorUtility.IsPersistent(a) || EditorUtility.IsPersistent(b) || a.gameObject.scene != b.gameObject.scene)
                throw new InvalidOperationException("两个部件须来自同一个已打开的场景或预览。");
        }

        static Surface Capture(Renderer renderer, int slot)
        {
            if (!renderer.enabled || !renderer.gameObject.activeInHierarchy || renderer.forceRenderingOff)
                throw new InvalidOperationException(renderer.name + " 当前未显示，请先切换到需要检查的穿搭。");
            var mesh = MeshOf(renderer);
            if (!mesh || mesh.vertexCount == 0 || mesh.subMeshCount == 0)
                throw new InvalidOperationException(renderer.name + " 没有可取样的网格。");
            if (slot < -1 || slot >= mesh.subMeshCount)
                throw new ArgumentOutOfRangeException(nameof(slot), "材质槽已变化，请重新选择。");
            Mesh baked = null;
            try
            {
                if (renderer is SkinnedMeshRenderer skin)
                {
                    baked = new Mesh();
                    skin.BakeMesh(baked, true);
                    mesh = baked;
                }
                // The editor API also supports imported meshes with Read/Write disabled.
                using (var read = MeshUtility.AcquireReadOnlyMeshData(mesh))
                {
                    var data = read[0];
                    var first = slot < 0 ? 0 : slot;
                    var surface = new Surface
                    {
                        ToWorld = renderer.localToWorldMatrix,
                        FirstSlot = first,
                        Indices = new int[slot < 0 ? data.subMeshCount : 1][]
                    };
                    using (var points = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
                    {
                        data.GetVertices(points);
                        surface.Points = points.ToArray();
                    }
                    ReadIndices(data, renderer.name, first, surface.Indices);
                    return surface;
                }
            }
            finally { if (baked) Object.DestroyImmediate(baked); }
        }

        static void ReadIndices(Mesh.MeshData data, string label, int first, int[][] indicesBySlot)
        {
            for (int i = 0; i < indicesBySlot.Length; i++)
            {
                int sub = first + i;
                var descriptor = data.GetSubMesh(sub);
                if (descriptor.topology != MeshTopology.Triangles)
                    throw new InvalidOperationException(label + " 槽 " + sub + " 不是三角网格，请选择一个三角形材质槽。");
                using (var indices = new NativeArray<int>(descriptor.indexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
                {
                    data.GetIndices(indices, sub, true);
                    indicesBySlot[i] = indices.ToArray();
                }
            }
        }

        internal static Result Check(Renderer first, int firstSlot, Renderer second, int secondSlot)
        {
            Validate(first, firstSlot, second, secondSlot);
            return Scan(Capture(first, firstSlot), Capture(second, secondSlot), CancellationToken.None);
        }

        internal static Task<Result> CheckAsync(Renderer first, int firstSlot, Renderer second, int secondSlot, CancellationToken token)
            => QueueCheck(first, firstSlot, second, secondSlot, token, false);

        static Task<Result> QueueCheck(Renderer first, int firstSlot, Renderer second, int secondSlot,
            CancellationToken token, bool captureFirstFaces)
        {
            Validate(first, firstSlot, second, secondSlot);
            var a = Capture(first, firstSlot);
            var b = Capture(second, secondSlot);
            // Nothing below this boundary references a Unity object or scene.
            return Task.Run(() => Scan(a, b, token, captureFirstFaces), token);
        }

        internal static Transform[] WeightedBones(SkinnedMeshRenderer skin)
        {
            if (!skin || !skin.sharedMesh) return Array.Empty<Transform>();
            var bones = skin.bones;
            var used = new HashSet<Transform>();
            var result = new List<Transform>();
            var weights = skin.sharedMesh.GetAllBoneWeights();
            foreach (var weight in weights)
            {
                if (weight.weight <= 0f || weight.boneIndex < 0 || weight.boneIndex >= bones.Length) continue;
                var bone = bones[weight.boneIndex];
                if (bone && used.Add(bone)) result.Add(bone);
            }
            return result.ToArray();
        }

        internal static Task<Result> CheckMotionAsync(Renderer first, int firstSlot, Renderer second,
            int secondSlot, Transform firstChain, CancellationToken token, Transform accessoryRoot = null)
        {
            token.ThrowIfCancellationRequested();
            bool grouped = !ReferenceEquals(accessoryRoot, null);
            if (grouped && (!accessoryRoot || !firstChain || accessoryRoot == firstChain || !firstChain.IsChildOf(accessoryRoot) ||
                first != second || (firstSlot >= 0 && secondSlot >= 0 && firstSlot != secondSlot)))
                throw new InvalidOperationException("附件根须是第一层骨链的上级，且两层须在同一网格的重叠材质槽。");
            if (ReferenceEquals(firstChain, null)) return QueueCheck(first, firstSlot, second, secondSlot, token, first != second);
            Validate(first, firstSlot, second, secondSlot, true);
            if (!firstChain || !(first is SkinnedMeshRenderer skin) || !skin.sharedMesh)
                throw new InvalidOperationException("所选骨链或蒙皮衣片已失效，请重新选择。");

            var a = Capture(first, firstSlot);
            bool sameMesh = first == second;
            bool split = sameMesh && (firstSlot == secondSlot || firstSlot == -1 || secondSlot == -1);
            var b = sameMesh && firstSlot == secondSlot
                ? new Surface { Points = a.Points, Indices = a.Indices, FirstSlot = a.FirstSlot, ToWorld = a.ToWorld }
                : Capture(second, secondSlot);

            SelectBoneVertices(skin, firstChain, split, accessoryRoot, out a.VertexMask, out b.VertexMask, out b.AccessoryVertices);
            return Task.Run(() => Scan(a, b, token, captureFirstFaces: !sameMesh), token);
        }

        static void SelectBoneVertices(SkinnedMeshRenderer skin, Transform firstChain, bool split, Transform accessoryRoot,
            out bool[] inside, out bool[] outside, out bool[] accessoryVertices)
        {
            var bones = skin.bones;
            var chain = new bool[bones.Length];
            var accessoryBones = accessoryRoot ? new bool[bones.Length] : null;
            for (int i = 0; i < bones.Length; i++)
            {
                chain[i] = bones[i] && bones[i].IsChildOf(firstChain);
                if (accessoryBones != null) accessoryBones[i] = bones[i] && bones[i].IsChildOf(accessoryRoot);
            }
            var mesh = skin.sharedMesh;
            var counts = mesh.GetBonesPerVertex();
            var weights = mesh.GetAllBoneWeights();
            if (counts.Length != mesh.vertexCount || counts.Length == 0)
                throw new InvalidOperationException("当前蒙皮衣片没有可读取的逐顶点骨权重。");
            inside = new bool[counts.Length];
            outside = split ? new bool[counts.Length] : null;
            accessoryVertices = accessoryRoot ? new bool[counts.Length] : null;
            int cursor = 0;
            for (int vertex = 0; vertex < counts.Length; vertex++)
            {
                float influence = 0;
                int end = cursor + counts[vertex];
                for (; cursor < end; cursor++)
                {
                    var w = weights[cursor];
                    if (w.weight <= 0) continue;
                    if (w.boneIndex < 0 || w.boneIndex >= bones.Length || !bones[w.boneIndex])
                        throw new InvalidOperationException("蒙皮权重引用了缺失的骨骼，请先复核绑定。");
                    if (chain[w.boneIndex]) influence += w.weight;
                    if (accessoryBones != null && accessoryBones[w.boneIndex]) accessoryVertices[vertex] = true;
                }
                inside[vertex] = influence > .5f;
                if (split) outside[vertex] = influence == 0f;
            }
        }

        // Called once per motion run. Include only bones that can affect triangles admitted by the same filter as the scan.
        internal static void MotionBones(Renderer first, int firstSlot, Renderer second, int secondSlot,
            Transform chain, out Transform[] left, out Transform[] right)
        {
            bool hasChain = !ReferenceEquals(chain, null);
            Validate(first, firstSlot, second, secondSlot, hasChain);
            bool[] inside = null, outside = null;
            if (hasChain)
            {
                if (!chain || !(first is SkinnedMeshRenderer skin) || !skin.sharedMesh)
                    throw new InvalidOperationException("所选骨链或蒙皮衣片已失效，请重新选择。");
                bool split = first == second && (firstSlot == secondSlot || firstSlot == -1 || secondSlot == -1);
                SelectBoneVertices(skin, chain, split, null, out inside, out outside, out _);
            }
            left = BonesOnFaces(first, firstSlot, inside, chain);
            right = BonesOnFaces(second, secondSlot, outside, null);
        }

        static bool IncludesFace(bool[] mask, int a, int b, int c) =>
            mask == null || (mask[a] && mask[b] && mask[c]);

        static Transform[] BonesOnFaces(Renderer renderer, int slot, bool[] mask, Transform chain)
        {
            if (!(renderer is SkinnedMeshRenderer skin)) return Array.Empty<Transform>();
            var mesh = skin.sharedMesh;
            if (!mesh || slot < -1 || slot >= mesh.subMeshCount)
                throw new InvalidOperationException("所选蒙皮网格或材质槽已失效。");
            var used = new bool[mesh.vertexCount];
            using (var read = MeshUtility.AcquireReadOnlyMeshData(mesh))
            {
                var ids = new int[slot < 0 ? mesh.subMeshCount : 1][];
                ReadIndices(read[0], renderer.name, Math.Max(0, slot), ids);
                foreach (var group in ids)
                    for (int i = 0; i < group.Length; i += 3)
                    {
                        int a = group[i], b = group[i + 1], c = group[i + 2];
                        if (IncludesFace(mask, a, b, c)) used[a] = used[b] = used[c] = true;
                    }
            }
            var bones = skin.bones;
            var counts = mesh.GetBonesPerVertex();
            var weights = mesh.GetAllBoneWeights();
            var unique = new HashSet<Transform>();
            for (int vertex = 0, cursor = 0; vertex < counts.Length; vertex++)
            {
                int end = cursor + counts[vertex];
                if (!used[vertex]) { cursor = end; continue; }
                for (; cursor < end; cursor++)
                {
                    var w = weights[cursor];
                    if (w.weight <= 0) continue;
                    if (w.boneIndex < 0 || w.boneIndex >= bones.Length || !bones[w.boneIndex])
                        throw new InvalidOperationException("所选区域的蒙皮权重引用了缺失的骨骼。");
                    var bone = bones[w.boneIndex];
                    if (!chain || bone.IsChildOf(chain)) unique.Add(bone);
                }
            }
            var result = new Transform[unique.Count];
            unique.CopyTo(result);
            return result;
        }

        static void TransformPoints(Surface s, Vector3 origin, CancellationToken token)
        {
            var transform = s.ToWorld;
            transform.m03 -= origin.x;
            transform.m13 -= origin.y;
            transform.m23 -= origin.z;
            for (int i = 0; i < s.Points.Length; i++)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                s.Points[i] = transform.MultiplyPoint3x4(s.Points[i]);
            }
        }

        static Face[] Faces(Surface s, CancellationToken token, out int excluded, bool[][] edited = null)
        {
            int count = 0;
            foreach (var slot in s.Indices) count += slot.Length / 3;
            var faces = new Face[count];
            int n = 0;
            excluded = 0;
            for (int slot = 0; slot < s.Indices.Length; slot++)
            {
                var ids = s.Indices[slot];
                for (int i = 0; i < ids.Length; i += 3)
                {
                    if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                    if (edited != null && !edited[s.FirstSlot + slot][i / 3]) continue;
                    int ia = ids[i], ib = ids[i + 1], ic = ids[i + 2];
                    if (!IncludesFace(s.VertexMask, ia, ib, ic)) continue;
                    Vector3 a = s.Points[ia], b = s.Points[ib], c = s.Points[ic];
                    var normal = Vector3.Cross(b - a, c - a);
                    float length = normal.magnitude;
                    if (!(length > 1e-14f) || float.IsInfinity(length))
                    {
                        excluded++;
                        continue;
                    }
                    faces[n++] = new Face
                    {
                        A = a, B = b, C = c, Normal = normal / length,
                        Low = Vector3.Min(a, Vector3.Min(b, c)), High = Vector3.Max(a, Vector3.Max(b, c)),
                        Slot = s.FirstSlot + slot, Triangle = i / 3,
                        OnAccessory = s.AccessoryVertices != null && (s.AccessoryVertices[ia] || s.AccessoryVertices[ib] || s.AccessoryVertices[ic])
                    };
                }
            }
            if (n != faces.Length) Array.Resize(ref faces, n);
            return faces;
        }

        static Node Build(Face[] faces, int[] order, AxisComparer[] axes, int start, int count, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var face = faces[order[start]];
            var node = new Node { Low = face.Low, High = face.High, Start = start, Count = count };
            for (int i = start + 1; i < start + count; i++)
            {
                face = faces[order[i]];
                node.Low = Vector3.Min(node.Low, face.Low);
                node.High = Vector3.Max(node.High, face.High);
            }
            if (count <= 12) return node;
            var width = node.High - node.Low;
            int axis = width.x >= width.y ? 0 : 1;
            if (width.z > width[axis]) axis = 2;
            Array.Sort(order, start, count, axes[axis]);
            int half = count / 2;
            node.Left = Build(faces, order, axes, start, half, token);
            node.Right = Build(faces, order, axes, start + half, count - half, token);
            return node;
        }

        static bool Overlap(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            return a.x <= d.x && c.x <= b.x && a.y <= d.y && c.y <= b.y && a.z <= d.z && c.z <= b.z;
        }

        static bool Cut(Face face, Face plane, out Vector3 p, out Vector3 q)
        {
            p = q = default;
            float a = Vector3.Dot(plane.Normal, face.A - plane.A);
            float b = Vector3.Dot(plane.Normal, face.B - plane.A);
            float c = Vector3.Dot(plane.Normal, face.C - plane.A);
            if (Mathf.Min(a, Mathf.Min(b, c)) >= -Epsilon || Mathf.Max(a, Mathf.Max(b, c)) <= Epsilon) return false;
            // Pick the lone vertex on one side; the other two edges meet the plane.
            Vector3 lone, next, last;
            float d, e, f;
            if ((b >= 0) == (c >= 0)) { lone = face.A; next = face.B; last = face.C; d = a; e = b; f = c; }
            else if ((a >= 0) == (c >= 0)) { lone = face.B; next = face.C; last = face.A; d = b; e = c; f = a; }
            else { lone = face.C; next = face.A; last = face.B; d = c; e = a; f = b; }
            p = lone + (next - lone) * (d / (d - e));
            q = lone + (last - lone) * (d / (d - f));
            return true;
        }

        static bool Crossing(Face a, Face b, out Vector3 start, out Vector3 end)
        {
            start = end = default;
            if (!Cut(a, b, out var p, out var q) || !Cut(b, a, out var r, out var s)) return false;
            var line = q - p;
            float length = line.magnitude;
            if (length <= Epsilon) return false;
            var axis = line / length;
            float x = Vector3.Dot(r - p, axis), y = Vector3.Dot(s - p, axis);
            float lo = Mathf.Max(0, Mathf.Min(x, y)), hi = Mathf.Min(length, Mathf.Max(x, y));
            if (hi - lo <= Epsilon) return false;
            start = p + axis * lo;
            end = p + axis * hi;
            return true;
        }

        static long Visit(Node node, Face a, Face[] faces, int[] order, SampleGrid samples, CancellationToken token,
            long limit = long.MaxValue, bool[][] edited = null, bool reverse = false)
        {
            token.ThrowIfCancellationRequested();
            if (!Overlap(a.Low, a.High, node.Low, node.High)) return 0;
            if (node.Left != null)
            {
                long left = Visit(node.Left, a, faces, order, samples, token, limit, edited, reverse);
                return left >= limit ? left : left + Visit(node.Right, a, faces, order, samples, token, limit - left, edited, reverse);
            }
            long hits = 0;
            for (int i = node.Start; i < node.Start + node.Count; i++)
            {
                var b = faces[order[i]];
                // An edited pair is visited from both sides. Count it only from the first face.
                if (edited != null && edited[b.Slot][b.Triangle] &&
                    (b.Slot < a.Slot || (b.Slot == a.Slot && b.Triangle <= a.Triangle))) continue;
                if (!Overlap(a.Low, a.High, b.Low, b.High) ||
                    !Crossing(reverse ? b : a, reverse ? a : b, out var start, out var end)) continue;
                samples?.Record(reverse ? b : a, reverse ? a : b, start, end);
                if (++hits == limit) break;
            }
            return hits;
        }

        static Node IndexFaces(Face[] faces, CancellationToken token, out int[] order)
        {
            order = new int[faces.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            var axes = new[] { new AxisComparer(faces, 0), new AxisComparer(faces, 1), new AxisComparer(faces, 2) };
            return Build(faces, order, axes, 0, faces.Length, token);
        }

        internal static Dictionary<(int Slot, int Triangle), long> ContactCountsByFace(Renderer first, Renderer second)
        {
            Validate(first, -1, second, -1);
            var counts = new Dictionary<(int Slot, int Triangle), long>();
            Scan(Capture(first, -1), Capture(second, -1), CancellationToken.None, faceCounts: counts);
            return counts;
        }

        static Result Scan(Surface first, Surface second, CancellationToken token, bool captureFirstFaces = false,
            Dictionary<(int Slot, int Triangle), long> faceCounts = null)
        {
            Vector3 origin = first.ToWorld.MultiplyPoint3x4(Vector3.zero);
            var result = new Result();
            if (captureFirstFaces) result.FirstContacts = new List<(int, int)>();
            TransformPoints(first, origin, token);
            if (!ReferenceEquals(first.Points, second.Points)) TransformPoints(second, origin, token);
            var a = Faces(first, token, out result.FirstExcluded);
            var b = Faces(second, token, out result.SecondExcluded);
            if ((first.VertexMask != null && a.Length == 0) || (second.VertexMask != null && b.Length == 0))
                throw new InvalidOperationException("所选骨链或对照区域没有完整三角面，请改选骨链、材质槽或对照衣片。");
            if (a.Length == 0 || b.Length == 0)
                throw new InvalidOperationException("所选槽没有可计算的有效三角面。");
            // Keep a small accessory check local even when the opposing body mesh is large.
            var low = a[0].Low;
            var high = a[0].High;
            foreach (var f in a) { low = Vector3.Min(low, f.Low); high = Vector3.Max(high, f.High); }
            result.FirstWorldBounds.SetMinMax(origin + low, origin + high);
            result.OpposingFaces = b.Length;
            if (second.AccessoryVertices != null)
            {
                result.Outside = new Result { FirstWorldBounds = result.FirstWorldBounds };
                result.Accessory = new Result { FirstWorldBounds = result.FirstWorldBounds };
            }
            var otherLow = b[0].Low;
            var otherHigh = b[0].High;
            int kept = 0;
            for (int i = 0; i < b.Length; i++)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                if (result.Accessory != null)
                    (b[i].OnAccessory ? result.Accessory : result.Outside).IncludeOpposing(origin + b[i].Low, origin + b[i].High);
                otherLow = Vector3.Min(otherLow, b[i].Low);
                otherHigh = Vector3.Max(otherHigh, b[i].High);
                if (Overlap(low, high, b[i].Low, b[i].High)) b[kept++] = b[i];
            }
            result.SecondWorldBounds.SetMinMax(origin + otherLow, origin + otherHigh);
            if (kept == 0) return result;
            if (kept != b.Length) Array.Resize(ref b, kept);
            var tree = IndexFaces(b, token, out var order);
            var samples = faceCounts == null
                ? new SampleGrid(result, Vector3.Max(low, tree.Low), Vector3.Min(high, tree.High), origin) : null;
            foreach (var face in a)
            {
                long collisions = Visit(tree, face, b, order, samples, token);
                if (collisions == 0) continue;
                result.FirstContacts?.Add((face.Slot, face.Triangle));
                if (faceCounts != null)
                {
                    faceCounts.Add((face.Slot, face.Triangle), collisions);
                    result.CrossingPairs += collisions;
                }
            }
            samples?.Finish();
            return result;
        }
    }
}

