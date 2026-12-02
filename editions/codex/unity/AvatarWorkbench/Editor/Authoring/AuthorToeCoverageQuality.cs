using System;
using System.Linq;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorToeCoverageQuality
    {
        internal sealed class Report
        {
            internal int Crossed, Collapsed, Checked, SourceDegenerate, WorstSlot = -1, WorstTriangle = -1;
            internal float WorstAt;
            internal bool NeedsReview => Crossed > 0 || Collapsed > 0 || Checked == 0;
            internal string Summary => $"当前身体形态下检查 {Checked} 个受影响面，穿鞋全过程转向超过 90° 的面 {Crossed} 个，接近零面积 {Collapsed} 个，原有零面积 {SourceDegenerate} 个。" +
                (WorstSlot < 0 ? "" : $" 优先查看子网格 {WorstSlot} 的面 {WorstTriangle}，穿鞋形态约 {WorstAt:P0}。");
        }

        internal static Report Check(Mesh mesh, Vector3[] delta, float[] activeWeights)
        {
            var basis = AuthorMeshFold.Capture(mesh);
            if (delta == null || delta.Length != basis.Positions.Length || activeWeights == null || activeWeights.Length != mesh.blendShapeCount)
                throw new ArgumentException("形态位移、当前权重与衣片不对应。");
            foreach (var d in delta)
                if (!float.IsFinite(d.x) || !float.IsFinite(d.y) || !float.IsFinite(d.z))
                    throw new ArgumentException("鞋型位移含有无效坐标。");
            if (activeWeights.Any(w => !float.IsFinite(w))) throw new ArgumentException("当前形态权重含有无效数值。");
            var rest = activeWeights.Any(w => w != 0) ? EvaluateShapes(mesh, basis.Positions, activeWeights) : basis.Positions;
            var result = new Report();
            double worst = 1;
            for (var slot = 0; slot < basis.Indices.Length; slot++)
            {
                var ids = basis.Indices[slot];
                for (int i = 0; i < ids.Length; i += 3)
                {
                    int a = ids[i], b = ids[i+1], c = ids[i+2];
                    if (delta[a].Equals(Vector3.zero) && delta[b].Equals(Vector3.zero) && delta[c].Equals(Vector3.zero)) continue;
                    var ab = new V(rest[b], rest[a]); var ac = new V(rest[c], rest[a]);
                    var de = new V(delta[b], delta[a]); var df = new V(delta[c], delta[a]);
                    var start = ab.Cross(ac); double size = start.Dot(start);
                    if (size == 0) { result.SourceDegenerate++; continue; }
                    result.Checked++;
                    // N(t) is quadratic under a linear BlendShape. A face can flip and recover between both ends.
                    var linear = ab.Cross(df) + de.Cross(ac); var quad = de.Cross(df);
                    double d = start.Dot(linear)/size, e = start.Dot(quad)/size;
                    double time = e > 0 ? Clamp(-d/(2*e)) : (d+e < 0 ? 1 : 0);
                    double projected = 1 + time*(d+e*time);
                    if (projected < 0) result.Crossed++;
                    var atArea = 0d;
                    var ratioSquared = MinimumArea(start, linear, quad, size, out atArea);
                    var collapsed = ratioSquared <= AuthorMeshFold.CollapseAreaRatio * AuthorMeshFold.CollapseAreaRatio;
                    if (collapsed) result.Collapsed++;
                    if ((projected < 0 || collapsed) && Math.Min(projected, ratioSquared) < worst)
                    {
                        worst = Math.Min(projected, ratioSquared);
                        result.WorstSlot = slot; result.WorstTriangle = i/3;
                        result.WorstAt = (float)(projected < 0 ? time : atArea);
                    }
                }
            }
            return result;
        }

        // Ask Unity to evaluate the author's active BlendShape frames, including signed or multi-frame channels.
        // The identity bone keeps the comparison in the renderer's mesh space, independently of rig or current pose.
        internal static Vector3[] EvaluateShapes(Mesh source, Vector3[] vertices, float[] weights)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var input = new Mesh(); var output = new Mesh();
            try
            {
                input.vertices = vertices;
                input.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1f }, vertices.Length).ToArray();
                input.bindposes = new[] { Matrix4x4.identity };
                var avatar = new GameObject("鞋型局部形态采样");
                SceneManager.MoveGameObjectToScene(avatar, scene);
                var layer = avatar.AddComponent<SkinnedMeshRenderer>();
                var positions = new Vector3[vertices.Length];
                for (var s = 0; s < weights.Length; s++)
                {
                    if (weights[s] == 0) continue;
                    for (int f = 0; f < source.GetBlendShapeFrameCount(s); f++)
                    {
                        source.GetBlendShapeFrameVertices(s, f, positions, null, null);
                        input.AddBlendShapeFrame(source.GetBlendShapeName(s), source.GetBlendShapeFrameWeight(s,f), positions, null, null);
                    }
                }
                layer.sharedMesh = input; layer.rootBone = avatar.transform; layer.bones = new[] { avatar.transform };
                for (var s = 0; s < weights.Length; s++)
                    if (weights[s] != 0) layer.SetBlendShapeWeight(input.GetBlendShapeIndex(source.GetBlendShapeName(s)), weights[s]);
                layer.BakeMesh(output, true);
                if (output.vertexCount != vertices.Length) throw new InvalidOperationException("无法在当前身体形态下验证鞋型过渡。");
                return output.vertices;
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); Object.DestroyImmediate(input); Object.DestroyImmediate(output); }
        }

        readonly struct V
        {
            readonly double x, y, z;
            internal V(Vector3 a, Vector3 b) : this((double)a.x-b.x, (double)a.y-b.y, (double)a.z-b.z) {}
            V(double x, double y, double z) { this.x=x; this.y=y; this.z=z; }
            internal double Dot(V b) => x*b.x + y*b.y + z*b.z;
            internal V Cross(V b) => new V(y*b.z-z*b.y, z*b.x-x*b.z, x*b.y-y*b.x);
            public static V operator +(V a, V b) => new V(a.x+b.x, a.y+b.y, a.z+b.z);
            public static V operator *(V a, double k) => new V(a.x*k, a.y*k, a.z*k);
        }
        static double Clamp(double t) => Math.Max(0,Math.Min(1,t));

        static double MinimumArea(V n, V b, V c, double size, out double at)
        {
            // Extrema of |N(t)|² occur at the roots of N(t)·N'(t), a cubic.
            double c0 = n.Dot(b)/size, c1 = (b.Dot(b)+2*n.Dot(c))/size;
            double c2 = 3*b.Dot(c)/size, c3 = 2*c.Dot(c)/size;
            double Derivative(double t) => c0+t*(c1+t*(c2+t*c3));
            double Sq(double t) { var v = n+(b+c*t)*t; return v.Dot(v)/size; }
            double best = 1, bestTime = 0;
            void Consider(double t) { var s=Sq(t); if(s<best){best=s;bestTime=t;} }
            void Interval(double lo,double hi)
            {
                if (hi <= lo) return;
                Consider(hi);
                var da=Derivative(lo); var db=Derivative(hi);
                if ((da<0)==(db<0) || da==0 || db==0) return;
                for(var i=0;i<43;i++)
                {
                    var mid=(lo+hi)*.5;
                    if ((Derivative(mid)<0)==(da<0)) lo=mid; else hi=mid;
                }
                Consider((lo+hi)*.5);
            }
            double t1=1, t2=1;
            if(c3>0)
            {
                double discriminant=c2*c2-3*c3*c1;
                if(discriminant>=0)
                {
                    var root=Math.Sqrt(discriminant);
                    t1=Clamp((-c2-root)/(3*c3)); t2=Clamp((-c2+root)/(3*c3));
                }
            }
            else if(c2!=0) t1=t2=Clamp(-c1/(2*c2));
            Interval(0,t1); Interval(t1,t2); Interval(t2,1);
            at=bestTime; return best;
        }
    }
}
