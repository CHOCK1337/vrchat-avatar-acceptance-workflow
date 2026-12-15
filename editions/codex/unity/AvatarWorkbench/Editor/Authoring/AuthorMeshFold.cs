using System;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorMeshFold
    {
        // Areas are relative to each individual reference triangle, independent of import scale.
        internal const double CollapseAreaRatio = 0.0001;

        internal sealed class Snapshot
        {
            internal readonly Vector3[] Positions;
            internal readonly int[][] Indices;
            internal readonly string Name;
            internal readonly Hash128 FocusStamp;

            internal Snapshot(string name, Vector3[] positions, int[][] indices, Hash128 focusStamp)
            {
                Name = name;
                Positions = positions;
                Indices = indices;
                FocusStamp = focusStamp;
            }
        }

        internal struct Face
        {
            internal int Submesh, Triangle;
            internal double AreaRatio, Cosine;
        }

        internal sealed class Report
        {
            internal int Triangles, OriginalDegenerate, Collapsed, Turned;
            internal Face? WorstCollapse, WorstTurn;
            internal Snapshot Candidate;
        }

        internal static Snapshot Capture(Mesh mesh)
        {
            if (!mesh)
                throw new InvalidOperationException("请指定修正前或修正后的单个网格。");

            using (var dataArray = MeshUtility.AcquireReadOnlyMeshData(mesh))
            {
                var data = dataArray[0];
                var indices = new int[data.subMeshCount][];
                Vector3[] positions;
                if (!data.HasVertexAttribute(VertexAttribute.Position) || data.vertexCount == 0)
                    throw new InvalidOperationException($"网格 {mesh.name} 没有可比较的顶点坐标。");
                using (var buffer = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
                {
                    data.GetVertices(buffer);
                    positions = buffer.ToArray();
                }

                for (var i = 0; i < positions.Length; i++)
                {
                    var p = positions[i];
                    if (!Finite(p.x) || !Finite(p.y) || !Finite(p.z))
                        throw new InvalidOperationException($"网格 {mesh.name} 的顶点 {i} 含有无效坐标。请先检查该顶点。");
                }

                var hasTriangles = false;
                for (var slot = 0; slot < indices.Length; slot++)
                {
                    var submesh = data.GetSubMesh(slot);
                    if (submesh.topology != MeshTopology.Triangles || submesh.indexCount % 3 != 0)
                        throw new InvalidOperationException($"网格 {mesh.name} 的子网格 {slot} 不是完整三角面，无法对应比较。");
                    using (var buffer = new NativeArray<int>(submesh.indexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
                    {
                        data.GetIndices(buffer, slot, true);
                        indices[slot] = buffer.ToArray();
                    }
                    foreach (var index in indices[slot])
                        if ((uint)index >= (uint)positions.Length)
                            throw new InvalidOperationException($"子网格 {slot} 引用了越界顶点 {index}。请检查原始拓扑。");
                    hasTriangles |= indices[slot].Length != 0;
                }
                if (!hasTriangles)
                    throw new InvalidOperationException($"网格 {mesh.name} 没有可比较的三角面。");
                return new Snapshot(mesh.name, positions, indices, FocusStamp(data));
            }
        }

        internal static Report Compare(Snapshot original, Mesh edited)
        {
            if (original == null)
                throw new InvalidOperationException("请先记住修正前的网格。");

            var candidate = Capture(edited);
            if (original.Positions.Length != candidate.Positions.Length ||
                original.Indices.Length != candidate.Indices.Length)
                throw new InvalidOperationException("顶点数或子网格数已改变。请在拓扑一致的副本上比较，或手动核对衣片。");

            var result = new Report { Candidate = candidate };
            for (var slot = 0; slot < original.Indices.Length; slot++)
            {
                var indices = original.Indices[slot];
                if (!SameIndices(indices, candidate.Indices[slot]))
                    throw new InvalidOperationException($"子网格 {slot} 的索引数量或顺序已改变。请在拓扑一致的副本上比较，或手动核对衣片。");

                for (var i = 0; i < indices.Length; i += 3)
                {
                    result.Triangles++;
                    var a = indices[i];
                    var b = indices[i + 1];
                    var c = indices[i + 2];
                    var before = AreaNormal(original.Positions[a], original.Positions[b], original.Positions[c]);
                    var beforeLength = Math.Sqrt(before.Dot(before));
                    if (beforeLength == 0d)
                    {
                        result.OriginalDegenerate++;
                        continue;
                    }
                    var after = AreaNormal(candidate.Positions[a], candidate.Positions[b], candidate.Positions[c]);
                    var afterLength = Math.Sqrt(after.Dot(after));
                    var face = new Face { Submesh = slot, Triangle = i / 3, AreaRatio = afterLength / beforeLength };
                    if (face.AreaRatio <= CollapseAreaRatio)
                    {
                        result.Collapsed++;
                        if (!result.WorstCollapse.HasValue || face.AreaRatio < result.WorstCollapse.Value.AreaRatio)
                            result.WorstCollapse = face;
                        continue;
                    }
                    face.Cosine = Math.Max(-1d, Math.Min(1d, before.Dot(after) / (beforeLength * afterLength)));
                    if (face.Cosine < 0d)
                    {
                        result.Turned++;
                        if (!result.WorstTurn.HasValue || face.Cosine < result.WorstTurn.Value.Cosine)
                            result.WorstTurn = face;
                    }
                }
            }
            return result;
        }

        internal static bool SameGeometry(Snapshot checkedMesh, Mesh current)
        {
            using (var read = MeshUtility.AcquireReadOnlyMeshData(current))
                return read[0].HasVertexAttribute(VertexAttribute.Position) && FocusStamp(read[0]) == checkedMesh.FocusStamp;
        }

        // For live marker invalidation only. Hash native buffers directly, without copying large arrays on each check.
        private static Hash128 FocusStamp(Mesh.MeshData data)
        {
            var stamp = new Hash128();
            var stream = data.GetVertexAttributeStream(VertexAttribute.Position);
            stamp.Append(data.vertexCount);
            stamp.Append(data.GetVertexAttributeOffset(VertexAttribute.Position));
            stamp.Append((int)data.GetVertexAttributeFormat(VertexAttribute.Position));
            stamp.Append(data.GetVertexAttributeDimension(VertexAttribute.Position));
            stamp.Append(data.GetVertexBufferStride(stream));
            stamp.Append(data.GetVertexData<byte>(stream));
            stamp.Append((int)data.indexFormat);
            stamp.Append(data.GetIndexData<byte>());
            stamp.Append(data.subMeshCount);
            for (var slot = 0; slot < data.subMeshCount; slot++)
            {
                var sub = data.GetSubMesh(slot);
                stamp.Append((int)sub.topology);
                stamp.Append(sub.indexStart);
                stamp.Append(sub.indexCount);
                stamp.Append(sub.baseVertex);
            }
            return stamp;
        }

        private static bool SameIndices(int[] a, int[] b)
        {
            if (a.Length != b.Length) return false;
            for (var i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        // Cast before subtraction. Even a nondegenerate triangle on a small FBX may underflow in float.
        private static Normal AreaNormal(Vector3 a, Vector3 b, Vector3 c)
        {
            var ux = (double)b.x - a.x;
            var uy = (double)b.y - a.y;
            var uz = (double)b.z - a.z;
            var vx = (double)c.x - a.x;
            var vy = (double)c.y - a.y;
            var vz = (double)c.z - a.z;
            return new Normal { X = uy * vz - uz * vy, Y = uz * vx - ux * vz, Z = ux * vy - uy * vx };
        }

        private struct Normal
        {
            internal double X, Y, Z;
            internal double Dot(Normal other) => X * other.X + Y * other.Y + Z * other.Z;
        }
    }
}
