using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorNativeFootPose
    {
        internal sealed class Option
        {
            internal string Name;
            internal int Index, Moved;
            internal float Weight;
            internal bool Left, Right;
            internal double FootShare;
        }

        internal static List<Option> Find(Animator avatar, SkinnedMeshRenderer body)
        {
            if (!avatar || !avatar.isHuman || !avatar.avatar || !avatar.avatar.isValid || !body ||
                !body.transform.IsChildOf(avatar.transform) || !body.sharedMesh)
                throw new InvalidOperationException("请在同一人形角色下选择带蒙皮的身体网格。");
            var vertices=VertexSides(avatar,body);
            var mesh=body.sharedMesh;
            var snapshot = AuthorMeshFold.Capture(mesh);
            return FindFrames(mesh, vertices, snapshot);
        }

        internal static byte[] VertexSides(Animator avatar,SkinnedMeshRenderer body)
        {
            var left = avatar.GetBoneTransform(HumanBodyBones.LeftFoot);
            var right = avatar.GetBoneTransform(HumanBodyBones.RightFoot);
            if (!left || !right || left == right) throw new InvalidOperationException("找不到唯一的左右脚骨。");
            var mesh = body.sharedMesh;
            var bones = body.bones;
            var side = bones.Select(b => !b ? 0 : b.IsChildOf(left) ? 1 : b.IsChildOf(right) ? 2 : 0).ToArray();
            var sizes = mesh.GetBonesPerVertex();
            var weights = mesh.GetAllBoneWeights();
            var vertices = new byte[mesh.vertexCount];
            if (sizes.Length != vertices.Length) throw new InvalidOperationException("身体的足部权重无法对应到顶点。");
            int cursor = 0;
            for (int i = 0; i < vertices.Length; i++)
            {
                float l = 0, r = 0;
                for (int j = 0; j < sizes[i]; j++)
                {
                    var w = weights[cursor++];
                    if ((uint)w.boneIndex >= (uint)side.Length) throw new InvalidOperationException("身体网格引用了缺失骨槽。");
                    if (side[w.boneIndex] == 1) l += w.weight;
                    if (side[w.boneIndex] == 2) r += w.weight;
                }
                if (l > .35f && r < .05f) vertices[i] = 1;
                else if (r > .35f && l < .05f) vertices[i] = 2;
            }
            return vertices;
        }

        internal static void RequireSideMotion(byte shoeSides,byte[] vertexSides,Vector3[] before,Vector3[] after,
            Matrix4x4 toWorld,bool requireEveryCoveredSide)
        {
            if(before.Length!=after.Length || vertexSides.Length!=before.Length)
                throw new InvalidOperationException("无法确认与原网格对应的足部位移。");
            double left=0,right=0;
            for(int i=0;i<before.Length;i++)
            {
                if(vertexSides[i]==0) continue;
                var d=toWorld.MultiplyVector(after[i]-before[i]);
                double sq=(double)d.x*d.x+(double)d.y*d.y+(double)d.z*d.z;
                if(!double.IsFinite(sq)) throw new InvalidOperationException("脚部形态含有无效位移。");
                if(vertexSides[i]==1) left=Math.Max(left,sq);
                else if(vertexSides[i]==2) right=Math.Max(right,sq);
            }
            // Allow at most floating-point baking noise on the unshod foot.
            byte moved=(byte)((left>1e-12?1:0)|(right>1e-12?2:0));
            if((moved&~shoeSides)!=0)
                throw new InvalidOperationException("所选脚型会改变未穿这只鞋的另一侧脚；请选择同侧脚型、成对鞋面或手动接管。");
            if(requireEveryCoveredSide && (shoeSides==0 || moved!=shoeSides))
                throw new InvalidOperationException("所选脚型没有实际作用在每只穿鞋的脚上；请选择侧别一致的脚型或手动接管。");
        }

        internal static void CheckBuiltSideBinding(Animator rig,SkinnedMeshRenderer body,Renderer shoe,int key,float worn)
        {
            byte covered=AuthorToeCoverageGeometry.ShoeSides(rig,shoe);
            var sides=VertexSides(rig,body);
            var mesh=body.sharedMesh;
            float rest=body.GetBlendShapeWeight(key);
            var frames=Enumerable.Range(0,mesh.GetBlendShapeFrameCount(key)).Select(i=>mesh.GetBlendShapeFrameWeight(key,i)).ToArray();
            var stops=AuthorToeCoverageVariant.NativeStops(mesh,key,rest,worn,frames);
            var baked=new Mesh();
            try
            {
                body.BakeMesh(baked,true);
                var initial=baked.vertices;
                var previous=initial;
                foreach(var stop in stops)
                {
                    body.SetBlendShapeWeight(key,stop);
                    body.BakeMesh(baked,true);
                    var next=baked.vertices;
                    RequireSideMotion(covered,sides,previous,next,body.localToWorldMatrix,false);
                    previous=next;
                }
                RequireSideMotion(covered,sides,initial,previous,body.localToWorldMatrix,true);
            }
            finally { body.SetBlendShapeWeight(key,rest);UnityEngine.Object.DestroyImmediate(baked); }
        }

        internal static List<Option> FindFrames(Mesh mesh, byte[] footSide, AuthorMeshFold.Snapshot snapshot)
        {
            if (footSide.Length != mesh.vertexCount) throw new ArgumentException("脚部映射与网格不一致。");
            var options = new List<Option>();
            if (!footSide.Any(v => v != 0)) return options;
            var deltas = new Vector3[mesh.vertexCount];
            for (int shape = 0; shape < mesh.blendShapeCount; shape++)
            for (int frame = 0; frame < mesh.GetBlendShapeFrameCount(shape); frame++)
            {
                var at = mesh.GetBlendShapeFrameWeight(shape, frame);
                if (at == 0 || !float.IsFinite(at)) continue;
                mesh.GetBlendShapeFrameVertices(shape, frame, deltas, null, null);
                double total = 0, foot = 0, peak = 0;
                for (int i = 0; i < deltas.Length; i++)
                {
                    double sq = deltas[i].sqrMagnitude;
                    total += sq;
                    if (footSide[i] == 0) continue;
                    foot += sq; peak = Math.Max(peak,sq);
                }
                if (foot <= 0 || !double.IsFinite(total) || foot < .80 * total) continue;
                bool left = false, right = false;
                int moved = 0;
                // Count vertices moving at least 1% of this frame's largest foot displacement.
                for (int i = 0; i < deltas.Length; i++)
                {
                    if (footSide[i] == 0 || deltas[i].sqrMagnitude < peak * .0001) continue;
                    moved++; left |= footSide[i] == 1; right |= footSide[i] == 2;
                }
                if (moved < 3 || RemovesMostMovingFaces(snapshot,footSide,deltas,peak)) continue;
                options.Add(new Option { Name = mesh.GetBlendShapeName(shape), Index = shape, Weight = at,
                    Moved = moved, Left = left, Right = right, FootShare = foot/total });
            }
            return options.OrderByDescending(x=>x.FootShare).ThenByDescending(x=>x.Moved)
                .ThenBy(x=>x.Index).ThenBy(x=>x.Weight).ToList();
        }

        // Geometry-only filter for deletion shapes that flatten almost all of the affected foot surface.
        // Intent and compatibility with a particular shoe still require a worn preview.
        static bool RemovesMostMovingFaces(AuthorMeshFold.Snapshot mesh, byte[] sides, Vector3[] deltas, double peak)
        {
            int moved = 0, flat = 0;
            foreach (var part in mesh.Indices)
            for (int k=0; k<part.Length; k+=3)
            {
                int i=part[k], j=part[k+1], h=part[k+2];
                if (sides[i]==0 || sides[j]!=sides[i] || sides[h]!=sides[i]) continue;
                if (Math.Max(deltas[i].sqrMagnitude, Math.Max(deltas[j].sqrMagnitude, deltas[h].sqrMagnitude)) < peak*.0001) continue;
                var ab=mesh.Positions[j]-mesh.Positions[i]; var ac=mesh.Positions[h]-mesh.Positions[i];
                var area=Vector3.Cross(ab,ac).sqrMagnitude;
                if (area==0) continue;
                var edited=Vector3.Cross(ab+(deltas[j]-deltas[i]), ac+(deltas[h]-deltas[i])).sqrMagnitude;
                moved++;
                if (edited <= area*1e-6f) flat++;
            }
            return moved==0 || flat >= .90*moved;
        }
    }
}
