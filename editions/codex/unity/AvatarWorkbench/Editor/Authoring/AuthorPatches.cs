using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    public sealed class PatchConflict
    {
        public PropertyPatch patch;
        public string incoming, issue;
        internal PropertyPatch proposedBinding;
        public bool CanRebind => proposedBinding != null;
    }

    public static class AuthorPatches
    {
        public const float Tolerance=0.00001f;
        static readonly CultureInfo Culture=CultureInfo.InvariantCulture;
        internal static string Numbers(params float[] values)=>string.Join(",",values.Select(x=>x.ToString("R",Culture)));
        internal static float[] Parse(string s,int count)
        {
            var v=(s??"").Split(',').Select(x=>float.Parse(x,NumberStyles.Float,Culture)).ToArray();
            if(v.Length!=count || v.Any(x=>float.IsNaN(x)||float.IsInfinity(x))) throw new ArgumentException("数值数量或范围无效。");
            return v;
        }
        internal static Transform Find(Transform root,string path)
        {
            if(string.IsNullOrEmpty(path))return root;
            foreach(string name in path.Split('/')){
                var hits=root.Cast<Transform>().Where(x=>x.name==name).Take(2).ToArray();
                if(hits.Length!=1)throw new InvalidOperationException("对象缺失或路径不唯一："+path);
                root=hits[0];
            }
            return root;
        }
        static Renderer RendererOf(Transform node)
        {
            var rs=node.GetComponents<Renderer>();
            if(rs.Length!=1)throw new InvalidOperationException("此对象需要一个明确的 Renderer。");
            return rs[0];
        }
        internal static int Slot(Renderer r,string field)
        {
            if(!int.TryParse(field.Split(':')[0],out var i)||i<0||i>=r.sharedMaterials.Length)throw new InvalidOperationException("材质槽已改变。");
            return i;
        }
        static SkinnedMeshRenderer Skin(Transform node,string shape,out int index)
        {
            var skin=RendererOf(node) as SkinnedMeshRenderer;
            index=skin && skin.sharedMesh ? skin.sharedMesh.GetBlendShapeIndex(shape) : -1;
            if(index<0)throw new InvalidOperationException("形态键已缺失："+shape);
            return skin;
        }
        static SerializedObject Menu(Transform node)
        {
            if(node.name!=AuthorBridge.MenuNode)throw new InvalidOperationException("只支持修改作者工具创建的菜单。");
            var c=node.GetComponent(AuthorBridge.Ma("ModularAvatarMenuItem"));
            return c?new SerializedObject(c):throw new InvalidOperationException("衣装菜单组件已缺失。");
        }
        internal static string Structure(Transform node,PatchKind kind,bool legacy=false)
        {
            var components=string.Join(",",node.GetComponents<Component>().Select(x=>x?x.GetType().FullName:"missing"));
            var skin=node.GetComponent<SkinnedMeshRenderer>();
            string Geometry(Mesh mesh) => mesh ? AuthorAssets.ObjectId(mesh)+":"+mesh.vertexCount+":"+mesh.subMeshCount+":"+mesh.bindposes.Length+":"+
                (legacy ? AuthorAssets.Dep(mesh) : AuthorBridge.FileStamp(AuthorAssets.AssetPath(mesh))) : "";
            var geometry = Geometry(skin ? skin.sharedMesh : null);
            foreach (var filter in node.GetComponents<MeshFilter>())
                geometry += "|MeshFilter:" + Geometry(filter.sharedMesh);
            return AuthorAssets.Hash(components+"|"+geometry);
        }
        static Transform StructureNode(AuthorProject p,AuthorTarget t,string path,Transform fallback)
        {
            if(t.body==p.sourceBody || path==AuthorBridge.MenuNode)return fallback;
            return Find(t.converted.transform,path);
        }
        static string Identity(AuthorProject p,AuthorTarget t,string path)
        {
            var src=t.body==p.sourceBody?p.sourceOutfit:t.converted;
            if(path==AuthorBridge.MenuNode && p.managedToggle)return "managed:"+t.id;
            return AuthorAssets.ObjectId(Find(src.transform,path));
        }
        static PropertyPatch Capture(AuthorProject p,AuthorTarget t,Transform node,string path,PatchKind kind,string field,string authorValue)
        {
            var source = StructureNode(p,t,path,node);
            var patch = new PropertyPatch { path=path, kind=kind, field=field, authorValue=authorValue,
                oldValue=Read(node,kind,field), identity=Identity(p,t,path), structure=Structure(source,kind),
                conversionBinding=ConvertedPatchBinding.Capture(p,t,source,kind) };
            if (kind == PatchKind.MaterialColor)
            {
                var renderer = RendererOf(node);
                var material = renderer.sharedMaterials[Slot(renderer,field)];
                var prop = ColorField(field);
                var shader = material.shader;
                int index = shader.FindPropertyIndex(prop);
                if (index < 0) throw new InvalidOperationException("Shader 缺少颜色属性 "+prop);
                patch.sourceMaterialId = AuthorAssets.ObjectId(material);
                var flags = shader.GetPropertyFlags(index) & (UnityEngine.Rendering.ShaderPropertyFlags.HDR | UnityEngine.Rendering.ShaderPropertyFlags.Gamma);
                patch.colorProperty = string.Join("|",AuthorAssets.ObjectId(shader),prop,shader.GetPropertyType(index).ToString(),flags.ToString());
            }
            return patch;
        }
        internal static string Read(Transform n,PatchKind kind,string field)
        {
            switch(kind){
                case PatchKind.Position:var a=n.localPosition;return Numbers(a.x,a.y,a.z);
                case PatchKind.Scale:var b=n.localScale;return Numbers(b.x,b.y,b.z);
                case PatchKind.Rotation:var q=n.localRotation;return Numbers(q.x,q.y,q.z,q.w);
                case PatchKind.BlendShape:var skin=Skin(n,field,out var i);return Numbers(skin.GetBlendShapeWeight(i));
                case PatchKind.MaterialSlot:var r=RendererOf(n);return AuthorAssets.ObjectId(r.sharedMaterials[Slot(r,field)]);
                case PatchKind.MaterialColor:var rr=RendererOf(n);var m=rr.sharedMaterials[Slot(rr,field)];var prop=ColorField(field);
                    if(!m||!m.HasColor(prop))throw new InvalidOperationException("材质缺少颜色属性 "+prop);
                    var color=m.GetColor(prop);return Numbers(color.r,color.g,color.b,color.a);
                case PatchKind.MenuLabel:return Menu(n).FindProperty("label").stringValue;
                case PatchKind.MenuDefault:return Menu(n).FindProperty("isDefault").boolValue.ToString();
                default:throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }
        internal static string ColorField(string field){int i=field.IndexOf(':'); if(i<0||i==field.Length-1)throw new ArgumentException("颜色属性格式为 槽号:Shader属性。");return field.Substring(i+1);}
        internal static bool Same(PatchKind k,string a,string b)
        {
            if(a==b)return true;
            if(k==PatchKind.MaterialSlot||k==PatchKind.MenuLabel||k==PatchKind.MenuDefault)return false;
            int size=k==PatchKind.Rotation||k==PatchKind.MaterialColor?4:k==PatchKind.BlendShape?1:3;
            var x=Parse(a,size);var y=Parse(b,size);
            if(k==PatchKind.Rotation) return Mathf.Abs(Quaternion.Dot(new Quaternion(x[0],x[1],x[2],x[3]).normalized,new Quaternion(y[0],y[1],y[2],y[3]).normalized))>=1-Tolerance;
            return x.Zip(y,(m,n)=>Mathf.Abs(m-n)<=Tolerance).All(v=>v);
        }
        public static string BaselineValue(AuthorProject p,AuthorTarget t,string path,PatchKind kind,string field)
        {
            var g=AssetDatabase.LoadAssetAtPath<GameObject>(AuthorAssets.Baseline(p,t));if(!g)throw new InvalidOperationException("先生成此目标的衣装基线。");
            return Read(Find(g.transform,path),kind,field);
        }
        public static void Save(AuthorProject p,AuthorTarget t,string path,PatchKind kind,string field,string value)
        {
            AuthorService.RequireEditable(p,t);
            SetValue(p,t,path,kind,field,value);
            AuthorAssets.Save(p);
        }

        internal static void SaveDraft(AuthorProject project,AuthorTarget target,IEnumerable<PropertyPatch> changes)
        {
            AuthorService.RequireEditable(project,target);
            string previous=JsonUtility.ToJson(target.patches);
            try {
                foreach(var patch in changes)
                    SetValue(project,target,patch.path,patch.kind,patch.field,patch.authorValue);
                AuthorAssets.Save(project);
            } catch {
                JsonUtility.FromJsonOverwrite(previous,target.patches);
                throw;
            }
        }

        static void SetValue(AuthorProject p,AuthorTarget t,string path,PatchKind kind,string field,string value)
        {
            if (!Enum.IsDefined(typeof(PatchKind),kind)) throw new ArgumentOutOfRangeException(nameof(kind));
            var g=AssetDatabase.LoadAssetAtPath<GameObject>(AuthorAssets.Baseline(p,t));
            if(!g)throw new InvalidOperationException("先生成衣装基线。");
            field=field??"";
            var existing=t.patches.entries.FirstOrDefault(x=>x.path==path && x.kind==kind && x.field==field);
            if(kind==PatchKind.MaterialSlot && !(AuthorAssets.Resolve(value) is Material))throw new ArgumentException("请选择已有材质资产。");
            if(kind==PatchKind.MenuDefault)value=bool.Parse(value).ToString();
            if(kind==PatchKind.MenuLabel && string.IsNullOrWhiteSpace(value))throw new ArgumentException("菜单名称不能为空。");
            if(kind!=PatchKind.MaterialSlot && kind!=PatchKind.MenuLabel && kind!=PatchKind.MenuDefault) {
                var v=Parse(value,kind==PatchKind.BlendShape?1:(kind==PatchKind.Rotation||kind==PatchKind.MaterialColor)?4:3);
                if(kind==PatchKind.Rotation){var q=new Quaternion(v[0],v[1],v[2],v[3]);if(Quaternion.Dot(q,q)<Tolerance)throw new ArgumentException("四元数长度为零。");q=q.normalized;value=Numbers(q.x,q.y,q.z,q.w);}
            }
            // Changing the author's value must not rebind an old correction against today's source.
            var item=existing ?? Capture(p,t,Find(g.transform,path),path,kind,field,value);
            if((kind==PatchKind.MaterialSlot||kind==PatchKind.MaterialColor)&&t.patches.entries.Any(x=>x.Key!=item.Key&&x.path==path&&(x.kind==PatchKind.MaterialSlot||x.kind==PatchKind.MaterialColor)&&x.field.Split(':')[0]==field.Split(':')[0]))
                throw new InvalidOperationException("同一材质槽请使用一份专属材质，或清除原有修正。");
            if(Same(kind,item.oldValue,value)) t.patches.entries.Remove(item);
            else if(existing==null) t.patches.entries.Add(item);
            else item.authorValue=value;
            t.patches.targetId=t.id;
        }
        public static void Clear(AuthorProject p,AuthorTarget t,string key){AuthorService.RequireEditable(p,t);t.patches.entries.RemoveAll(x=>x.Key==key);AuthorAssets.Save(p);}
        internal static List<PatchConflict> Compare(AuthorProject p,AuthorTarget t,GameObject incoming,out List<PropertyPatch> satisfied,
            out Dictionary<PropertyPatch,PropertyPatch> remapped)
        {
            var conflicts=new List<PatchConflict>();
            satisfied=new List<PropertyPatch>();
            remapped=new Dictionary<PropertyPatch,PropertyPatch>();
            foreach(var a in t.patches.entries){
                try{
                    var n=Find(incoming.transform,a.path);
                    var candidate=Capture(p,t,n,a.path,a.kind,a.field,a.authorValue);
                    bool sameIdentity=a.identity==candidate.identity;
                    bool strict=sameIdentity && (a.structure==candidate.structure || a.structure==Structure(StructureNode(p,t,a.path,n),a.kind,true));
                    bool equivalent=!strict && ConvertedPatchBinding.DifferentPrefab(a.identity,candidate.identity) &&
                        !string.IsNullOrEmpty(a.conversionBinding) && a.conversionBinding==candidate.conversionBinding;
                    string issue=null;
                    if(a.kind==PatchKind.MaterialColor && (string.IsNullOrEmpty(a.sourceMaterialId)||string.IsNullOrEmpty(a.colorProperty)))
                        issue="旧颜色修正缺少原材质或属性绑定，请核对当前绑定。";
                    else if(a.kind==PatchKind.MaterialColor && (a.sourceMaterialId!=candidate.sourceMaterialId || a.colorProperty!=candidate.colorProperty))
                        issue="颜色所在材质或 Shader 属性已改变。";
                    else if((!strict && !equivalent) || (!string.IsNullOrEmpty(a.conversionBinding) && a.conversionBinding!=candidate.conversionBinding))
                        issue="对象身份、网格或组件结构发生变化。";
                    if(issue!=null){
                        bool canSelect=t.body==p.sourceBody || sameIdentity || !string.IsNullOrEmpty(candidate.conversionBinding);
                        conflicts.Add(new PatchConflict{patch=a,issue=issue,proposedBinding=canSelect?candidate:null});
                        continue;
                    }
                    var next=candidate.oldValue;
                    if(Same(a.kind,next,a.authorValue))satisfied.Add(a);
                    else if(!Same(a.kind,next,a.oldValue))conflicts.Add(new PatchConflict{patch=a,incoming=next,issue="源与作者修改了同一属性"});
                    else if(equivalent)remapped.Add(a,candidate);
                }catch(Exception ex){conflicts.Add(new PatchConflict{patch=a,issue=ex.Message});}
            }
            return conflicts;
        }
        internal static void Apply(GameObject final,PropertyPatch patch,Func<string,Material,Material> ownMaterial)
        {
            var n=Find(final.transform,patch.path);var v=patch.authorValue;var field=patch.field;
            switch(patch.kind){
                case PatchKind.Position: case PatchKind.Scale:
                    var t=Parse(v,3);var vec=new Vector3(t[0],t[1],t[2]);if(patch.kind==PatchKind.Position)n.localPosition=vec;else n.localScale=vec;break;
                case PatchKind.Rotation:var q=Parse(v,4);n.localRotation=new Quaternion(q[0],q[1],q[2],q[3]);break;
                case PatchKind.BlendShape:var s=Skin(n,field,out var i);s.SetBlendShapeWeight(i,Parse(v,1)[0]);break;
                case PatchKind.MaterialSlot:case PatchKind.MaterialColor:
                    var r=RendererOf(n);var mats=r.sharedMaterials;var j=Slot(r,field);
                    if(patch.kind==PatchKind.MaterialSlot)mats[j]=AuthorAssets.Resolve(v) as Material ?? throw new InvalidOperationException("替换材质已缺失。");
                    else{var m=ownMaterial(patch.Key,mats[j]);var c=Parse(v,4);m.SetColor(ColorField(field),new Color(c[0],c[1],c[2],c[3]));EditorUtility.SetDirty(m);AssetDatabase.SaveAssetIfDirty(m);mats[j]=m;}
                    r.sharedMaterials=mats;break;
                case PatchKind.MenuLabel:case PatchKind.MenuDefault:
                    var so=Menu(n);if(patch.kind==PatchKind.MenuLabel)so.FindProperty("label").stringValue=v;else so.FindProperty("isDefault").boolValue=bool.Parse(v);so.ApplyModifiedPropertiesWithoutUndo();break;
                default:throw new ArgumentOutOfRangeException();
            }
        }
    }
}
