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
    internal static class AuthorSurfaceIntersection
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

        internal sealed class Result
        {
            public long CrossingPairs;
            public int FirstExcluded, SecondExcluded;
            public readonly List<Sample> Samples = new List<Sample>();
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
        }

        struct Face
        {
            public Vector3 A, B, C, Normal, Low, High;
            public int Slot, Triangle;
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

            internal SampleGrid(Result result, Vector3 low, Vector3 high, Vector3 origin)
            {
                this.result = result;
                this.low = low;
                this.origin = origin;
                var size = high - low;
                scale = new Vector3(AxisScale(size.x), AxisScale(size.y), AxisScale(size.z));
            }

            static float AxisScale(float extent) => extent > Epsilon ? CellsPerAxis / extent : 0f;
            static int CellAxis(float scaled) => Mathf.Clamp((int)scaled, 0, CellsPerAxis - 1);

            internal void Record(Face a, Face b, Vector3 start, Vector3 end)
            {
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

        static void Validate(Renderer a, int slotA, Renderer b, int slotB)
        {
            if (!a || !b) throw new InvalidOperationException("请选择两个网格部件。");
            if (a == b && (slotA < 0 || slotB < 0 || slotA == slotB))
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
                    for (int i = 0; i < surface.Indices.Length; i++)
                    {
                        int sub = first + i;
                        var descriptor = data.GetSubMesh(sub);
                        if (descriptor.topology != MeshTopology.Triangles)
                            throw new InvalidOperationException(renderer.name + " 槽 " + sub + " 不是三角网格，请选择一个三角形材质槽。");
                        using (var indices = new NativeArray<int>(descriptor.indexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
                        {
                            data.GetIndices(indices, sub, true);
                            surface.Indices[i] = indices.ToArray();
                        }
                    }
                    return surface;
                }
            }
            finally { if (baked) Object.DestroyImmediate(baked); }
        }

        internal static Result Check(Renderer first, int firstSlot, Renderer second, int secondSlot)
        {
            Validate(first, firstSlot, second, secondSlot);
            return Scan(Capture(first, firstSlot), Capture(second, secondSlot), CancellationToken.None);
        }

        internal static Task<Result> CheckAsync(Renderer first, int firstSlot, Renderer second, int secondSlot, CancellationToken token)
        {
            Validate(first, firstSlot, second, secondSlot);
            var a = Capture(first, firstSlot);
            var b = Capture(second, secondSlot);
            // Nothing below this boundary references a Unity object or scene.
            return Task.Run(() => Scan(a, b, token), token);
        }

        static Face[] Faces(Surface s, Vector3 origin, CancellationToken token, out int excluded)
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
            int count = 0;
            foreach (var slot in s.Indices) count += slot.Length / 3;
            var faces = new Face[count];
            int n = 0;
            for (int slot = 0; slot < s.Indices.Length; slot++)
            {
                var ids = s.Indices[slot];
                for (int i = 0; i < ids.Length; i += 3)
                {
                    if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                    Vector3 a = s.Points[ids[i]], b = s.Points[ids[i + 1]], c = s.Points[ids[i + 2]];
                    var normal = Vector3.Cross(b - a, c - a);
                    float length = normal.magnitude;
                    if (!(length > 1e-14f) || float.IsInfinity(length)) continue;
                    faces[n++] = new Face
                    {
                        A = a, B = b, C = c, Normal = normal / length,
                        Low = Vector3.Min(a, Vector3.Min(b, c)), High = Vector3.Max(a, Vector3.Max(b, c)),
                        Slot = s.FirstSlot + slot, Triangle = i / 3
                    };
                }
            }
            excluded = faces.Length - n;
            if (excluded != 0) Array.Resize(ref faces, n);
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

        static void Visit(Node node, Face a, Face[] faces, int[] order, SampleGrid samples, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!Overlap(a.Low, a.High, node.Low, node.High)) return;
            if (node.Left != null)
            {
                Visit(node.Left, a, faces, order, samples, token);
                Visit(node.Right, a, faces, order, samples, token);
                return;
            }
            for (int i = node.Start; i < node.Start + node.Count; i++)
            {
                var b = faces[order[i]];
                if (!Overlap(a.Low, a.High, b.Low, b.High) || !Crossing(a, b, out var start, out var end)) continue;
                samples.Record(a, b, start, end);
            }
        }

        static Result Scan(Surface first, Surface second, CancellationToken token)
        {
            Vector3 origin = first.ToWorld.MultiplyPoint3x4(Vector3.zero);
            var result = new Result();
            var a = Faces(first, origin, token, out result.FirstExcluded);
            var b = Faces(second, origin, token, out result.SecondExcluded);
            if (a.Length == 0 || b.Length == 0)
                throw new InvalidOperationException("所选槽没有可计算的有效三角面。");
            // Keep a small accessory check local even when the opposing body mesh is large.
            var low = a[0].Low;
            var high = a[0].High;
            foreach (var f in a) { low = Vector3.Min(low, f.Low); high = Vector3.Max(high, f.High); }
            int kept = 0;
            for (int i = 0; i < b.Length; i++)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                if (Overlap(low, high, b[i].Low, b[i].High)) b[kept++] = b[i];
            }
            if (kept == 0) return result;
            if (kept != b.Length) Array.Resize(ref b, kept);
            var order = new int[b.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            var axes = new[] { new AxisComparer(b, 0), new AxisComparer(b, 1), new AxisComparer(b, 2) };
            var tree = Build(b, order, axes, 0, b.Length, token);
            var samples = new SampleGrid(result, Vector3.Max(low, tree.Low), Vector3.Min(high, tree.High), origin);
            foreach (var face in a) Visit(tree, face, b, order, samples, token);
            samples.Finish();
            return result;
        }
    }
}

