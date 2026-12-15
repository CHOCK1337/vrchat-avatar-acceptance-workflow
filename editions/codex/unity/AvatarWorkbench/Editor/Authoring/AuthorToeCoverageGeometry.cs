using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorToeCoverageGeometry
    {
        const float ToeRegionStart = .9f;
        internal sealed class Result
        {
            internal bool[] Marked;
            internal Vector3[] Deltas;
            internal Side[] Sides;
            internal int TriangleCount;
            internal string Summary;
        }

        internal sealed class Side
        {
            internal string Label;
            internal Vector3 OpeningWorld, ToeEndWorld;
            internal float FootLength, Opening, ToeEnd;
            internal int MarkedVertices, Triangles;
        }

        internal struct Frame
        {
            internal Vector3 Ankle, Forward, Up, Right;
            internal float Length;
            internal Vector3 Local(Vector3 point)
            {
                var d = point - Ankle;
                return new Vector3(Vector3.Dot(d,Right), Vector3.Dot(d,Up), Vector3.Dot(d,Forward));
            }

            internal static Frame From(Vector3 ankle, Vector3 toes, Vector3 shin)
            {
                var direction = toes - ankle;
                var upright = Vector3.ProjectOnPlane(shin-ankle,direction);
                if (direction.sqrMagnitude <= 0 || upright.sqrMagnitude <= (shin-ankle).sqrMagnitude * .0001f)
                    throw new InvalidOperationException("脚踝、趾骨和小腿关节无法确定足部方向，请检查姿势。");
                var forward = direction / direction.magnitude;
                var up = upright / upright.magnitude;
                return new Frame { Ankle=ankle, Forward=forward, Up=up, Right=Vector3.Cross(up,forward).normalized, Length=direction.magnitude };
            }
        }

        private sealed class Geometry
        {
            internal Vector3[] Points;
            internal int[] Faces;
            internal byte[] Sides;
        }

        internal static Result Measure(Animator target, SkinnedMeshRenderer body, Renderer shoe, bool closedToe, float openingBias=0f)
        {
            if (!closedToe) throw new InvalidOperationException("请先确认所选鞋具有封闭鞋头，露趾鞋与细带鞋需手动检查。");
            if (!target || !target.avatar || !target.avatar.isValid || !target.isHuman)
                throw new InvalidOperationException("请指定有有效 Humanoid 的目标本体。");
            if (!body || !shoe || body == shoe || !body.transform.IsChildOf(target.transform) || !shoe.transform.IsChildOf(target.transform))
                throw new InvalidOperationException("请在同一个目标副本内明确选择脚部网格和独立的鞋网格。");
            if (!(openingBias >= -.2f && openingBias <= .2f))
                throw new InvalidOperationException("鞋口微调应在脚踝至趾骨距离的 -20% 到 +20% 内。");
            var frames=FootFrames(target,out var feet,out var calves);
            var skin=Read(body,feet,frames,false);
            var shell=Read(shoe,calves,frames,true,new AuthorParentFollow(target.transform));
            var result=Measure(frames,skin,shell,openingBias);
            ToMeshDeltas(body,result);
            return result;
        }

        internal static bool StopsBeforeToeRegion(Animator rig, SkinnedMeshRenderer sock, Renderer shoe)
        {
            var follow = new AuthorParentFollow(rig.transform);
            var sample = SampleShoe(rig, shoe, follow);
            var layer = Read(sock, sample.Calves, sample.Frames, true, follow);
            return StopsBeforeToeRegion(sample.Frames, layer.Points, layer.Sides, sample.Covered);
        }

        internal static bool StopsBeforeToeRegion(Frame[] feet, Vector3[] points, byte[] sides, byte covered)
        {
            if (!sides.Any(side => (side & covered) != 0)) return false;
            for (int i = 0; i < feet.Length; i++)
            {
                byte side = (byte)(i + 1);
                if ((covered & side) == 0) continue;
                var frame = feet[i];
                for (int vertex = 0; vertex < points.Length; vertex++)
                    if ((sides[vertex] == 0 || sides[vertex] == side) &&
                        frame.Local(points[vertex]).z >= ToeRegionStart * frame.Length) return false;
            }
            return true;
        }

        private static Frame[] FootFrames(Animator target,out Transform[] feet,out Transform[] lower)
        {
            feet = new[] {target.GetBoneTransform(HumanBodyBones.LeftFoot), target.GetBoneTransform(HumanBodyBones.RightFoot)};
            var toes = new[] {target.GetBoneTransform(HumanBodyBones.LeftToes), target.GetBoneTransform(HumanBodyBones.RightToes)};
            lower = new[] {target.GetBoneTransform(HumanBodyBones.LeftLowerLeg), target.GetBoneTransform(HumanBodyBones.RightLowerLeg)};
            var frames = new Frame[2];
            for (int i=0;i<2;i++)
            {
                if (!feet[i] || !toes[i] || !lower[i] || !toes[i].IsChildOf(feet[i]) || !feet[i].IsChildOf(lower[i]))
                    throw new InvalidOperationException((i==0?"左":"右")+"脚需要可验证的 LowerLeg → Foot → Toes 人形骨链。");
                frames[i]=Frame.From(feet[i].position,toes[i].position,lower[i].position);
            }
            if (feet[0]==feet[1] || Vector3.Distance(feet[0].position,feet[1].position) < Mathf.Min(frames[0].Length,frames[1].Length)*.1f)
                throw new InvalidOperationException("左右脚锚点过近，无法确认鞋侧，请先采用双脚分开的姿势。");
            return frames;
        }

        // Check the actual forefoot surface of each side. A rig label alone can point to the
        // wrong foot after retargeting, and one far-away face is insufficient evidence of a shoe.
        internal static byte ShoeSides(Animator rig, Renderer shoe)
            => SampleShoe(rig, shoe).Covered;

        internal static (Frame[] Frames, Transform[] Calves, Vector3[] Points, byte[] Sides, byte Covered)
            SampleShoe(Animator rig, Renderer shoe, AuthorParentFollow follow = null)
        {
            if (!rig || !rig.avatar || !rig.avatar.isValid || !rig.isHuman || !shoe || !shoe.transform.IsChildOf(rig.transform))
                throw new InvalidOperationException("无法确认完整人形角色和所选鞋面的左右归属。");
            var frames=FootFrames(rig,out _,out var calves);
            var mesh=Read(shoe,calves,frames,true,follow ?? new AuthorParentFollow(rig.transform));
            return (frames, calves, mesh.Points, mesh.Sides, ShoeSides(frames,mesh.Points,mesh.Faces,mesh.Sides));
        }

        internal static Frame[] PreviewFootFrames(Animator rig)
        {
            if (!rig || !rig.avatar || !rig.avatar.isValid || !rig.isHuman) return null;
            try { return FootFrames(rig, out _, out _); }
            catch (InvalidOperationException) { return null; }
        }

        internal static byte ForefootSide(Vector3 point, Frame[] frames)
        {
            byte side = GeometricSide(point, frames);
            if (side == 0) return 0;
            var frame = frames[side - 1];
            var p = frame.Local(point) / frame.Length;
            return p.z >= .45f && p.z <= 1.9f && Mathf.Abs(p.x) < .9f && p.y >= -1.2f && p.y <= .45f ? side : (byte)0;
        }

        internal static byte ShoeSides(Frame[] frames,Vector3[] world,int[] faces,byte[] skinSides)
        {
            var area=new double[2];
            var local=Array.ConvertAll(frames,f=>Array.ConvertAll(world,f.Local));
            byte assigned=0;
            for(int i=0;i<faces.Length;i+=3)
            {
                int a=faces[i],b=faces[i+1],c=faces[i+2];
                byte id=skinSides[a];
                if(id<1 || id>2 || skinSides[b]!=id || skinSides[c]!=id)
                    throw new InvalidOperationException("鞋面有跨足或侧别不明的三角面，请单独选择鞋面或手动接管。");
                assigned|=id;
                var center=(world[a]+world[b]+world[c])/3f;
                byte physical=GeometricSide(center,frames);
                if(physical==0) continue;
                var points=local[physical-1];
                float length=frames[physical-1].Length;
                var p=(points[a]+points[b]+points[c])/(3*length);
                if(p.z<.35f || p.z>2.5f || Mathf.Abs(p.x)>.9f || p.y< -1.5f || p.y>1.2f) continue;
                if(physical!=id) throw new InvalidOperationException("鞋面的实际前足位置和蒙皮侧别相反，请先检查绑定。");
                var ab=(points[b]-points[a])/length; var ac=(points[c]-points[a])/length;
                area[id-1]+=Math.Abs((double)ab.x*ac.z-(double)ab.z*ac.x)*.5;
            }
            byte measured=(byte)((area[0]>.015?1:0)|(area[1]>.015?2:0));
            if(measured==0 || measured!=assigned)
                throw new InvalidOperationException("无法在所选鞋面上确认每一侧的前足覆盖，请分开双脚、单选鞋面或手动接管。");
            return measured;
        }

        private static Geometry Read(Renderer renderer, Transform[] sideRoots, Frame[] frames, bool isShoe,
            AuthorParentFollow follow = null)
        {
            var skin = renderer as SkinnedMeshRenderer;
            var filter = renderer.GetComponent<MeshFilter>();
            var source = skin ? skin.sharedMesh : filter ? filter.sharedMesh : null;
            if (!source) throw new InvalidOperationException(renderer.name+" 缺少可读取的网格。");
            Mesh baked = null;
            try
            {
                if (skin)
                {
                    baked = new Mesh();
                    skin.BakeMesh(baked,true);
                }
                using (var read = MeshUtility.AcquireReadOnlyMeshData(baked ? baked : source))
                {
                    var data=read[0];
                    Vector3[] points;
                    using (var vertices=new NativeArray<Vector3>(data.vertexCount,Allocator.Temp,NativeArrayOptions.UninitializedMemory))
                    {
                        data.GetVertices(vertices);
                        points=vertices.ToArray();
                    }
                    if (points.Length != source.vertexCount) throw new InvalidOperationException(renderer.name+" 的姿势顶点与源网格不同。");
                    var faces=new List<int>();
                    for(int s=0;s<data.subMeshCount;s++)
                    {
                        var desc=data.GetSubMesh(s);
                        if(desc.topology!=MeshTopology.Triangles)
                            throw new InvalidOperationException(renderer.name+" 含非三角面，无法确定鞋面边界。");
                        using(var idx=new NativeArray<int>(desc.indexCount,Allocator.Temp,NativeArrayOptions.UninitializedMemory))
                        {
                            data.GetIndices(idx,s,true);
                            foreach(int v in idx) faces.Add(v);
                        }
                    }
                    var toWorld=renderer.localToWorldMatrix;
                    for(int i=0;i<points.Length;i++)
                    {
                        points[i]=toWorld.MultiplyPoint3x4(points[i]);
                        if(!Finite(points[i].x) || !Finite(points[i].y) || !Finite(points[i].z))
                            throw new InvalidOperationException(renderer.name+" 含无效顶点位置。");
                    }
                    var sides=new byte[points.Length];
                    if(skin) AssignSkinSides(skin,sideRoots,sides,follow);
                    if(isShoe)
                        for(int i=0;i<points.Length;i++)
                            if(sides[i]==0) sides[i]=GeometricSide(points[i],frames);
                    return new Geometry { Points=points, Faces=faces.ToArray(), Sides=sides };
                }
            }
            finally { if(baked) UnityEngine.Object.DestroyImmediate(baked); }
        }

        // Shoes can contain a calf-weighted sock and laces on a private bone tree.
        // Body samples keep using foot roots so a clothing adjustment stays local to the foot.
        internal static byte BoneSide(Transform bone, Transform[] roots, AuthorParentFollow follow)
        {
            for (var node = bone; node; node = follow?.SourceOf(node) ?? node.parent)
            {
                if (node == roots[0]) return 1;
                if (node == roots[1]) return 2;
            }
            return 0;
        }

        private static void AssignSkinSides(SkinnedMeshRenderer renderer,Transform[] roots,byte[] sides,AuthorParentFollow follow)
        {
            var bones=renderer.bones;
            var boneSide=Array.ConvertAll(bones,bone=>BoneSide(bone,roots,follow));
            var mesh=renderer.sharedMesh;
            var counts=mesh.GetBonesPerVertex();
            var weights=mesh.GetAllBoneWeights();
            if(counts.Length!=sides.Length)
                throw new InvalidOperationException(renderer.name+" 缺少逐顶点蒙皮数据。");
            int cursor=0;
            for(int v=0;v<sides.Length;v++)
            {
                float left=0,right=0,total=0;
                int end=cursor+counts[v];
                for(;cursor<end;cursor++)
                {
                    var w=weights[cursor];
                    if(w.weight<=0) continue;
                    if((uint)w.boneIndex>=(uint)bones.Length || !bones[w.boneIndex])
                        throw new InvalidOperationException(renderer.name+" 的有效权重引用了缺失骨骼。");
                    total+=w.weight;
                    if(boneSide[w.boneIndex]==1) left+=w.weight;
                    if(boneSide[w.boneIndex]==2) right+=w.weight;
                }
                if(total<=0) continue;
                if(left >= .6f*total && right < .05f*total) sides[v]=1;
                if(right >= .6f*total && left < .05f*total) sides[v]=2;
            }
        }

        private static byte GeometricSide(Vector3 p,Frame[] frames)
        {
            float Dist(Frame f)
            {
                var local=f.Local(p);
                float z=local.z-Mathf.Clamp(local.z,-.35f*f.Length,1.8f*f.Length);
                return Mathf.Sqrt(local.x*local.x+z*z);
            }
            float a=Dist(frames[0]),b=Dist(frames[1]);
            if(Mathf.Abs(a-b)<Mathf.Min(frames[0].Length,frames[1].Length)*.08f) return 0;
            return (byte)(a<b?1:2);
        }

        private static Result Measure(Frame[] frames, Geometry body, Geometry shoe,float bias)
        {
            var marked=new bool[body.Points.Length];
            var deltas=new Vector3[body.Points.Length];
            var sides=new List<Side>();
            for(byte id=1;id<=2;id++)
            {
                var f=frames[id-1];
                var shoeFaces=SideFaces(shoe,id,true);
                if(shoeFaces.Length==0) continue;
                var skinFaces=SideFaces(body,id,false);
                if(skinFaces.Length==0)
                    throw new InvalidOperationException((id==1?"左":"右")+"侧待遮网格没有归属明确的足部三角面。");
                var localShoe=Array.ConvertAll(shoe.Points,f.Local);
                var localSkin=Array.ConvertAll(body.Points,f.Local);
                var eligible=Array.ConvertAll(body.Sides,b=>b==id);
                var side=MeasureSide(f,localSkin,skinFaces,eligible,localShoe,shoeFaces,bias,marked,deltas);
                side.Label=id==1?"左脚":"右脚";
                sides.Add(side);
            }
            if(sides.Count==0) throw new InvalidOperationException("所选网格缺少能唯一归属左右脚的鞋面。");
            int faces=0;
            for(int i=0;i<body.Faces.Length;i+=3)
            {
                int a=body.Faces[i],b=body.Faces[i+1],c=body.Faces[i+2];
                if(!marked[a] && !marked[b] && !marked[c]) continue;
                if(marked[a] && marked[b] && body.Sides[a]!=body.Sides[b] || marked[b] && marked[c] && body.Sides[b]!=body.Sides[c] ||
                    marked[a] && marked[c] && body.Sides[a]!=body.Sides[c]) throw new InvalidOperationException("受影响三角面跨越左右脚，请拆分部件后重试。");
                faces++;
            }
            if(faces==0) throw new InvalidOperationException("测量范围内没有需要调整的足部三角面，请核对鞋口。");
            string text=string.Join("；",sides.Select(s=>$"{s.Label}从足轴 {s.Opening/s.FootLength:P0} 至 {s.ToeEnd/s.FootLength:P0}，调整 {s.MarkedVertices} 个顶点，影响 {s.Triangles} 个面"));
            return new Result {Marked=marked,Deltas=deltas,Sides=sides.ToArray(),TriangleCount=faces,Summary=text+"。100% 为趾骨起点。请核对鞋口和外侧脚趾的连续过渡。"};
        }

        private static bool Finite(float value) => !float.IsInfinity(value) && !float.IsNaN(value);

        private static int[] SideFaces(Geometry g,byte side,bool shoe)
        {
            var result=new List<int>();
            for(int i=0;i<g.Faces.Length;i+=3)
            {
                int a=g.Faces[i],b=g.Faces[i+1],c=g.Faces[i+2];
                if(shoe && (g.Sides[a]==0 || g.Sides[b]==0 || g.Sides[c]==0 ||
                    g.Sides[a]!=g.Sides[b] || g.Sides[a]!=g.Sides[c]))
                    throw new InvalidOperationException("鞋面有三角形跨越两足或侧别不明，请分开双脚、选择单鞋或复核蒙皮。");
                if(g.Sides[a]==side && g.Sides[b]==side && g.Sides[c]==side)
                {
                    result.Add(a); result.Add(b); result.Add(c);
                }
            }
            return result.ToArray();
        }
    }
}
