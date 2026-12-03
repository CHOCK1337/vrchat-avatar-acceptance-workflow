using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorGenericFit
    {
        private static Part FitGeometry(Plan plan,SkinnedMeshRenderer skin, bool preserveLocal)
        {
            var original=skin.sharedMesh;
            Mesh copy=null, readable=null;
            try
            {
                // The Editor retains imported asset data. Enable CPU access on a private clone for
                // blendshape frames and variable-length skin weights (MeshData only exposes vertex/index streams).
                var source=original;
                if(!original.isReadable)
                {
                    readable=Object.Instantiate(original);
                    var serialized=new SerializedObject(readable);
                    var flag=serialized.FindProperty("m_IsReadable");
                    if(flag==null) throw new ReviewException($"无法从只读网格 {original.name} 取出蒙皮和形态帧。");
                    flag.boolValue=true;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                    if(!readable.isReadable) throw new ReviewException($"无法读取 {original.name} 的形态帧。");
                    source=readable;
                }
                var bones=skin.bones;
                var bindposes=source.bindposes;
                var weights=source.GetAllBoneWeights();
                var counts=source.GetBonesPerVertex();
                if(counts.Length!=source.vertexCount || source.vertexCount==0 || bones.Length!=bindposes.Length)
                    throw new ReviewException($"衣片 {skin.name} 的顶点、蒙皮或绑定矩阵数不一致。");
                var fitToWorld = skin.transform.localToWorldMatrix;
                var partToTarget=plan.Target.Transform.worldToLocalMatrix*fitToWorld;
                if(!Invertible(partToTarget)) throw new ReviewException($"衣片 {skin.name} 的层级含零缩放。");
                var targetToPart=partToTarget.inverse;
                var targetBones=preserveLocal ? bones : new Transform[bones.Length];
                var byBone=new Matrix4x4[bones.Length];
                var resolved=new bool[bones.Length];
                var transforms=new Matrix4x4[source.vertexCount];
                var normalMaps=new Matrix4x4[source.vertexCount];
                int cursor=0;
                for(int v=0;v<counts.Length;v++)
                {
                    int end=cursor+counts[v];
                    if(end>weights.Length) throw new ReviewException($"衣片 {skin.name} 的权重表在顶点 {v} 截断。");
                    var map=Matrix4x4.zero;
                    float total=0;
                    for(;cursor<end;cursor++)
                    {
                        var weight=weights[cursor];
                        if(weight.weight==0) continue;
                        int i=weight.boneIndex;
                        if(!Finite(weight.weight) || weight.weight<0 || (uint)i>=(uint)bones.Length || !bones[i])
                            throw new ReviewException($"衣片 {skin.name} 的顶点 {v} 引用了无效骨权重。");
                        total+=weight.weight;
                        if (preserveLocal) continue;
                        if(!resolved[i])
                        {
                            var binding=plan.Resolve(bones[i]);
                            targetBones[i]=binding.Bone;
                            var native= bones[i].IsChildOf(plan.Source.Transform) ? plan.Source.Transform : plan.Target.Transform;
                            byBone[i]=targetToPart*binding.Map*native.worldToLocalMatrix*bones[i].localToWorldMatrix*bindposes[i];
                            resolved[i]=true;
                        }
                        var part=byBone[i];
                        for(int row=0;row<3;row++)
                            for(int col=0;col<4;col++) map[row,col]+=weight.weight*part[row,col];
                    }
                    if(!Finite(total) || total<=0) throw new ReviewException($"衣片 {skin.name} 的顶点 {v} 没有有效骨权重。");
                    if (preserveLocal) continue;
                    for(int row=0;row<3;row++)
                        for(int col=0;col<4;col++) map[row,col]/=total;
                    map.m33=1;
                    if(!Invertible(map)) throw new ReviewException($"衣片 {skin.name} 的顶点 {v} 加权坐标退化，请检查休止姿态。");
                    transforms[v]=map;
                    normalMaps[v]=map.inverse.transpose;
                }
                if(cursor!=weights.Length) throw new ReviewException($"衣片 {skin.name} 的权重数与逐点记录不一致。");
                if (!preserveLocal)
                    for(int i=0;i<bones.Length;i++)
                        if(!resolved[i] && bones[i] && bones[i].IsChildOf(plan.Garment)) targetBones[i]=bones[i];
                var root=preserveLocal ? skin.rootBone : plan.ResolveRoot(skin.rootBone);
                copy=Object.Instantiate(source);
                copy.name=original.name;
                if (!preserveLocal) MapGeometry(source, copy, transforms, normalMaps, skin.name);
                var shapeWeights=new float[original.blendShapeCount];
                for(int i=0;i<shapeWeights.Length;i++) shapeWeights[i]=skin.GetBlendShapeWeight(i);
                var result=new Part {Mesh=copy,Bones=targetBones,RootBone=root,Owner=skin,ShapeWeights=shapeWeights,
                    FitToWorld=fitToWorld,PreserveLocalSkin=preserveLocal};
                copy=null;
                return result;
            }
            finally
            {
                if(copy) Object.DestroyImmediate(copy);
                if(readable) Object.DestroyImmediate(readable);
            }
        }

        private static void ReframeGeometry(Mesh mesh, Matrix4x4 fitted, Matrix4x4 current, string label)
        {
            if (!Invertible(current)) throw new ReviewException($"衣片 {label} 的最终坐标系有零缩放。");
            var correction = current.inverse * fitted;
            if (!Invertible(correction)) throw new ReviewException($"衣片 {label} 的挂点转换退化。");
            // The fitted geometry was measured before its parent moved. Write that same shape
            // in the final renderer frame, including every blendshape endpoint.
            var source = mesh.blendShapeCount > 0 ? Object.Instantiate(mesh) : mesh;
            try { MapGeometry(source, mesh, new[] { correction }, new[] { correction.inverse.transpose }, label); }
            finally { if (source != mesh) Object.DestroyImmediate(source); }
        }

        private static void MapGeometry(Mesh source, Mesh copy, Matrix4x4[] transforms, Matrix4x4[] normalMaps, string label)
        {
            bool uniform = transforms.Length == 1;
            var positions=source.vertices;
            var normals=source.HasVertexAttribute(VertexAttribute.Normal) ? source.normals : null;
            var tangents=source.HasVertexAttribute(VertexAttribute.Tangent) ? source.tangents : null;
            if(positions.Length!=source.vertexCount || normals!=null && normals.Length!=positions.Length ||
                tangents!=null && tangents.Length!=positions.Length) throw new ReviewException($"无法完整读取衣片 {label} 的网格通道。");
            var updated=new Vector3[positions.Length];
            var updatedNormals=normals==null ? null : new Vector3[positions.Length];
            var updatedTangents=tangents==null ? null : new Vector4[positions.Length];
            for(int i=0;i<positions.Length;i++)
            {
                int map = uniform ? 0 : i;
                updated[i]=transforms[map].MultiplyPoint3x4(positions[i]);
                if(!Finite(updated[i])) throw new ReviewException($"衣片 {label} 的顶点 {i} 含有无效坐标。");
                if(normals!=null) updatedNormals[i]=Direction(normalMaps[map].MultiplyVector(normals[i]));
                if(tangents==null) continue;
                var t=MapTangent(transforms[map],tangents[i],updatedNormals==null?Vector3.zero:updatedNormals[i]);
                updatedTangents[i]=new Vector4(t.x,t.y,t.z,tangents[i].w*Mathf.Sign(transforms[map].determinant));
            }
            copy.ClearBlendShapes();
            copy.vertices=updated;
            if(updatedNormals!=null) copy.normals=updatedNormals;
            if(updatedTangents!=null) copy.tangents=updatedTangents;
            copy.RecalculateBounds();
            var bounds=copy.bounds;
            var deltaP=new Vector3[positions.Length];
            var deltaN=normals==null ? null : new Vector3[positions.Length];
            var deltaT=tangents==null ? null : new Vector3[positions.Length];
            for(int shape=0;shape<source.blendShapeCount;shape++)
                for(int frame=0;frame<source.GetBlendShapeFrameCount(shape);frame++)
                {
                    source.GetBlendShapeFrameVertices(shape,frame,deltaP,deltaN,deltaT);
                    for(int i=0;i<positions.Length;i++)
                    {
                        int map = uniform ? 0 : i;
                        var p=transforms[map].MultiplyPoint3x4(positions[i]+deltaP[i]);
                        if(!Finite(p)) throw new ReviewException($"形态 {source.GetBlendShapeName(shape)} 的顶点 {i} 异常。");
                        bounds.Encapsulate(p);
                        deltaP[i]=p-updated[i];
                        var n=Vector3.zero;
                        if(normals!=null)
                        {
                            n=Direction(normalMaps[map].MultiplyVector(normals[i]+deltaN[i]));
                            deltaN[i]=n-updatedNormals[i];
                        }
                        if(tangents!=null)
                            deltaT[i]=MapTangent(transforms[map],(Vector3)tangents[i]+deltaT[i],n)-(Vector3)updatedTangents[i];
                    }
                    copy.AddBlendShapeFrame(source.GetBlendShapeName(shape),source.GetBlendShapeFrameWeight(shape,frame),deltaP,deltaN,deltaT);
                }
            copy.bounds=bounds;
        }

        private static Vector3 MapTangent(Matrix4x4 map,Vector3 tangent,Vector3 normal)
        {
            var dir=map.MultiplyVector(tangent);
            return Direction(dir-normal*Vector3.Dot(normal,dir));
        }

        private static Vector3 Direction(Vector3 v)
        {
            if(!Finite(v)) throw new ReviewException("网格法线或切线含有无效数值。");
            float magnitude=v.magnitude;
            return magnitude>0 ? v/magnitude : Vector3.zero;
        }

        private static bool Invertible(Matrix4x4 m)
        {
            double norm=(double)((Vector3)m.GetColumn(0)).magnitude*((Vector3)m.GetColumn(1)).magnitude*((Vector3)m.GetColumn(2)).magnitude;
            return Finite(m.determinant) && norm>0 && Math.Abs(m.determinant)>1e-7*norm;
        }

        private static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);
        private static bool Finite(float n) => !float.IsNaN(n) && !float.IsInfinity(n);
    }
}
