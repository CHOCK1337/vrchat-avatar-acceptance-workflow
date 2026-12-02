using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorGenericFit
    {
        // The same five positions are sampled on both bones, independent of vertex density and weight painting.
        internal static readonly float[] SectionLevels = { .2f, .35f, .5f, .65f, .8f };
        internal struct SectionAxis
        {
            private float positive, negative;
            private int positiveFacing, negativeFacing;

            internal void Hit(float distance, int facing)
            {
                if (distance > 0 && (positiveFacing == 0 || distance < positive))
                {
                    positive = distance;
                    positiveFacing = facing;
                }
                if (distance < 0 && (negativeFacing == 0 || distance > negative))
                {
                    negative = distance;
                    negativeFacing = facing;
                }
            }

            internal float Diameter => positiveFacing * negativeFacing < 0 ? positive - negative : 0f;
            internal float Center => (positive + negative) * .5f;
        }

        internal struct SectionSlice
        {
            internal SectionAxis X, Z;
            internal Vector2 Diameter => new Vector2(X.Diameter, Z.Diameter);
            internal Vector2 Center => new Vector2(X.Center, Z.Center);
        }

        private sealed class NeutralBody
        {
            internal Vector3[] Points;
            internal int[] Triangles;
        }

        private static NeutralBody ReadNeutralBody(Rig rig, SkinnedMeshRenderer body)
        {
            var mesh = body.sharedMesh;
            if (!mesh) throw new ReviewException($"身体 {body.name} 没有蒙皮网格。");
            var indexList = new List<int>();
            Vector3[] vertices;
            using (var dataArray = MeshUtility.AcquireReadOnlyMeshData(mesh))
            {
                var data = dataArray[0];
                using (var buffer = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
                {
                    data.GetVertices(buffer);
                    vertices = buffer.ToArray();
                }
                for (int i = 0; i < data.subMeshCount; i++)
                {
                    var sub = data.GetSubMesh(i);
                    if (sub.topology != MeshTopology.Triangles) continue;
                    using (var buffer = new NativeArray<int>(sub.indexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
                    {
                        data.GetIndices(buffer,i,true);
                        foreach (var index in buffer) indexList.Add(index);
                    }
                }
            }
            var bones = body.bones;
            var bindposes = mesh.bindposes;
            var weights = mesh.GetAllBoneWeights();
            var counts = mesh.GetBonesPerVertex();
            if (counts.Length != vertices.Length || bones.Length != bindposes.Length || indexList.Count == 0)
                throw new ReviewException($"身体 {body.name} 无法读取完整的三角网与蒙皮。");
            var matrices = new Matrix4x4[bones.Length];
            for (int i = 0; i < bones.Length; i++)
                if (bones[i]) matrices[i] = rig.Transform.worldToLocalMatrix * bones[i].localToWorldMatrix * bindposes[i];

            // Using neutral vertices avoids sampling an authored body-hide or shrink BlendShape on an equipped avatar.
            int cursor = 0;
            for (int v = 0; v < vertices.Length; v++)
            {
                var point = Vector3.zero;
                float sum = 0;
                int end = cursor + counts[v];
                if (end > weights.Length) throw new ReviewException($"身体 {body.name} 的逐顶点权重不完整。");
                for (; cursor < end; cursor++)
                {
                    var w = weights[cursor];
                    if (w.weight == 0f) continue;
                    if (!(w.weight > 0f) || !Finite(w.weight) || (uint)w.boneIndex >= (uint)bones.Length || !bones[w.boneIndex])
                        throw new ReviewException($"身体 {body.name} 的顶点 {v} 引用了无效蒙皮。");
                    point += w.weight * matrices[w.boneIndex].MultiplyPoint3x4(vertices[v]);
                    sum += w.weight;
                }
                if (!(sum > 0f)) throw new ReviewException($"身体 {body.name} 的顶点 {v} 缺少绑定。");
                vertices[v] = point / sum;
                if (!Finite(vertices[v])) throw new ReviewException($"身体 {body.name} 的顶点 {v} 含无效坐标。");
            }
            return new NeutralBody { Points = vertices, Triangles = indexList.ToArray() };
        }

        internal static SectionSlice[] TraceSections(Vector3[] points, int[] triangles, float length)
            => TraceSections(points, triangles, length, SectionLevels);

        internal static SectionSlice[] TraceSections(Vector3[] points, int[] triangles, float length, float[] levels)
        {
            var slices = new SectionSlice[levels.Length];
            for (int i = 0; i < triangles.Length; i += 3)
            {
                var a = points[triangles[i]];
                var b = points[triangles[i+1]];
                var c = points[triangles[i+2]];
                float minY = Mathf.Min(a.y,Mathf.Min(b.y,c.y));
                float maxY = Mathf.Max(a.y,Mathf.Max(b.y,c.y));
                if (maxY < length * levels[0] || minY > length * levels[levels.Length-1]) continue;
                bool crossesX = !(a.z > 0 && b.z > 0 && c.z > 0 || a.z < 0 && b.z < 0 && c.z < 0);
                bool crossesZ = !(a.x > 0 && b.x > 0 && c.x > 0 || a.x < 0 && b.x < 0 && c.x < 0);
                if (!crossesX && !crossesZ) continue;
                for (int j = 0; j < slices.Length; j++)
                {
                    float y = length * levels[j];
                    if (y < minY || y > maxY) continue;
                    if (crossesX) LineHit(a.y,a.z,a.x,b.y,b.z,b.x,c.y,c.z,c.x,y,ref slices[j].X);
                    if (crossesZ) LineHit(a.y,a.x,a.z,b.y,b.x,b.z,c.y,c.x,c.z,y,ref slices[j].Z);
                }
            }
            return slices;
        }

        // Intersect a line through (y,0) in the two projected coordinates; the third is its signed distance.
        private static void LineHit(float ay,float ar,float ad,float by,float br,float bd,float cy,float cr,float cd,
            float y,ref SectionAxis axis)
        {
            double dy1=(double)by-ay, dr1=(double)br-ar, dy2=(double)cy-ay, dr2=(double)cr-ar;
            double denominator=dy1*dr2-dr1*dy2;
            if (denominator==0d) return;
            double u=(((double)y-ay)*dr2+ar*dy2)/denominator;
            double v=(-dy1*ar-dr1*((double)y-ay))/denominator;
            const double edgeTolerance=1e-8;
            if (u < -edgeTolerance || v < -edgeTolerance || u+v > 1d+edgeTolerance) return;
            axis.Hit((float)(ad+u*((double)bd-ad)+v*((double)cd-ad)), denominator>0d ? 1 : -1);
        }

        internal static bool TrySectionScale(SectionSlice[] source, SectionSlice[] target, Vector2 skeletal,
            out Vector2 scale,out string reason)
        {
            scale = skeletal;
            var x = new List<float>(SectionLevels.Length);
            var z = new List<float>(SectionLevels.Length);
            for (int i = 0; i < source.Length; i++)
            {
                float sx = source[i].X.Diameter, sz = source[i].Z.Diameter;
                float tx = target[i].X.Diameter, tz = target[i].Z.Diameter;
                if (!(sx > 0 && sz > 0 && tx > 0 && tz > 0)) continue;
                x.Add(tx/sx);
                z.Add(tz/sz);
            }
            if (x.Count < 3) { reason = "双方完整的对应截面少于三个"; return false; }
            x.Sort(); z.Sort();
            int low = x.Count == 5 ? 1 : 0, high = x.Count - 1 - low;
            if (x[high] > x[low]*1.5f || z[high] > z[low]*1.5f)
            { reason = "相邻截面的比例不一致"; return false; }
            var measured = new Vector2(Median(x), Median(z));
            // A large departure from joint proportions can destroy a loose garment's silhouette even with no crossings.
            // Require author review rather than silently clamping a genuine unusual body shape.
            if (!Finite(measured.x) || !Finite(measured.y) || measured.x > skeletal.x*1.6f || measured.x < skeletal.x/1.6f ||
                measured.y > skeletal.y*1.6f || measured.y < skeletal.y/1.6f)
            {
                reason = $"截面比例 {measured.x:F2} / {measured.y:F2} 与骨架比例 {skeletal.x:F2} / {skeletal.y:F2} 差异过大";
                return false;
            }
            scale = measured;
            reason = null;
            return true;
        }

        private static bool TrySectionCenterLine(SectionSlice[] source, SectionSlice[] target, Vector2 scale,
            out Vector2 start, out Vector2 rise)
        {
            start = rise = Vector2.zero;
            var samples = new List<(float level, Vector2 offset)>(SectionLevels.Length);
            var sum = Vector2.zero;
            float levels = 0f;
            var radius = Vector2.one * float.PositiveInfinity;
            for (int i = 0; i < source.Length; i++)
            {
                var a = source[i].Diameter;
                var b = target[i].Diameter;
                if (!(a.x > 0 && a.y > 0 && b.x > 0 && b.y > 0)) continue;
                var offset = target[i].Center - Vector2.Scale(source[i].Center, scale);
                if (!Finite(offset.x) || !Finite(offset.y)) return false;
                float level = SectionLevels[i];
                samples.Add((level, offset));
                sum += offset;
                levels += level;
                radius = Vector2.Min(radius, b * .5f);
            }
            if (samples.Count < 3) return false;
            float meanLevel = levels / samples.Count;
            var mean = sum / samples.Count;
            var covariance = Vector2.zero;
            float variance = 0f;
            foreach (var sample in samples)
            {
                float along = sample.level - meanLevel;
                covariance += (sample.offset - mean) * along;
                variance += along * along;
            }
            var slope = covariance / variance;
            var intercept = mean - slope * meanLevel;

            // Treat disagreement across the cuts or an implausible extrapolation as an unreliable center line.
            bool Outside(Vector2 value, Vector2 limit) =>
                !(Mathf.Abs(value.x) <= limit.x && Mathf.Abs(value.y) <= limit.y);
            if (Outside(intercept, radius) || Outside(intercept + slope, radius)) return false;
            foreach (var sample in samples)
                if (Outside(intercept + slope * sample.level - sample.offset, radius * .35f)) return false;
            start = intercept;
            rise = slope;
            return true;
        }

        private static bool FollowsMeasuredCenter(HumanBodyBones role)
        {
            switch (role)
            {
                case HumanBodyBones.Chest:
                case HumanBodyBones.UpperChest:
                case HumanBodyBones.LeftUpperArm:
                case HumanBodyBones.LeftLowerArm:
                case HumanBodyBones.RightUpperArm:
                case HumanBodyBones.RightLowerArm:
                case HumanBodyBones.LeftUpperLeg:
                case HumanBodyBones.LeftLowerLeg:
                case HumanBodyBones.RightUpperLeg:
                case HumanBodyBones.RightLowerLeg:
                    return true;
                default:
                    return false;
            }
        }

        private static float Median(List<float> values)
        {
            int mid = values.Count / 2;
            return (values.Count & 1) == 1 ? values[mid] : (values[mid-1]+values[mid])*.5f;
        }

        private static int EstimateRadii(Rig src,SkinnedMeshRenderer sourceBody,Rig dst,SkinnedMeshRenderer targetBody,
            Dictionary<HumanBodyBones,Segment> segments,List<string> warnings)
        {
            var a = ReadNeutralBody(src, sourceBody);
            var b = ReadNeutralBody(dst, targetBody);
            var localA = new Vector3[a.Points.Length];
            var localB = new Vector3[b.Points.Length];
            int used = 0, centered = 0;
            foreach (var pair in segments)
            {
                var role = pair.Key;
                var segment = pair.Value;
                if (!segment.Measurable || !src.HasDirectWeight(role) || !dst.HasDirectWeight(role)) continue;
                var toA = Matrix4x4.TRS(segment.SourceOrigin,segment.SourceAxes,Vector3.one).inverse;
                var toB = Matrix4x4.TRS(segment.TargetOrigin,segment.TargetAxes,Vector3.one).inverse;
                for (int i=0;i<localA.Length;i++) localA[i] = toA.MultiplyPoint3x4(a.Points[i]);
                for (int i=0;i<localB.Length;i++) localB[i] = toB.MultiplyPoint3x4(b.Points[i]);
                var left = TraceSections(localA,a.Triangles,segment.SourceLength);
                var right = TraceSections(localB,b.Triangles,segment.TargetLength);
                if (!TrySectionScale(left,right,new Vector2(segment.Width,segment.Depth),out var measured,out var reason))
                {
                    warnings.Add($"{role} 已沿用骨架比例，{reason}。请复核该处轮廓。");
                    continue;
                }
                segment.Width = measured.x;
                segment.Depth = measured.y;
                if (FollowsMeasuredCenter(role) &&
                    TrySectionCenterLine(left, right, measured, out segment.CenterStart, out segment.CenterRise))
                    centered++;
                used++;
            }
            if (centered > 0)
                warnings.Add($"已依据 {centered} 个骨段的对应截面中心调整衣片位置（支持上胸和四肢）。");
            return used;
        }
    }
}
