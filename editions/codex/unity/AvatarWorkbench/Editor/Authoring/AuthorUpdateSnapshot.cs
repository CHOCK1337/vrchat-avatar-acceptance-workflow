using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    [Serializable] internal sealed class AuthorUpdateSnapshot
    {
        [Serializable] internal sealed class Value { public string path,field,value; }
        public List<Value> values=new List<Value>();
        public string image,input,issue;
        public Vector3 cameraPivot;
        public float cameraDistance;
        static string Number(float f)=>f.ToString("R",CultureInfo.InvariantCulture);
        internal static AuthorUpdateSnapshot Read(string basename)=>File.Exists(basename+".json")?
            JsonUtility.FromJson<AuthorUpdateSnapshot>(File.ReadAllText(basename+".json")):null;

        static string ObjectKey(Object value)
        {
            if(!value)return "（无）";
            return AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value,out string guid,out long local)?guid+":"+local:value.name;
        }

        static string PropertyValue(Material m,Shader s,int i,string name)
        {
            switch(s.GetPropertyType(i))
            {
                case ShaderPropertyType.Color:
                    var c=m.GetColor(name);return AuthorPatches.Numbers(c.r,c.g,c.b,c.a);
                case ShaderPropertyType.Range:case ShaderPropertyType.Float:return Number(m.GetFloat(name));
                case ShaderPropertyType.Int:return m.GetInteger(name).ToString(CultureInfo.InvariantCulture);
                case ShaderPropertyType.Vector:var v=m.GetVector(name);return AuthorPatches.Numbers(v.x,v.y,v.z,v.w);
                case ShaderPropertyType.Texture:
                    var tiling=m.GetTextureScale(name); var offset=m.GetTextureOffset(name);
                    return ObjectKey(m.GetTexture(name))+" / "+AuthorPatches.Numbers(tiling.x,tiling.y,offset.x,offset.y);
                default:return null;
            }
        }

        void Add(string path,string field,string value) => values.Add(new Value{path=path,field=field,value=value});
        internal static AuthorUpdateSnapshot Parameters(GameObject garment)
        {
            var snapshot=new AuthorUpdateSnapshot();
            var cache=new Dictionary<Material,List<KeyValuePair<string,string>>>();
            foreach(var node in garment.GetComponentsInChildren<Transform>(true))
            {
                string path=AnimationUtility.CalculateTransformPath(node,garment.transform);
                var pos=node.localPosition;var rot=node.localRotation;var scale=node.localScale;
                snapshot.Add(path,"局部位置",AuthorPatches.Numbers(pos.x,pos.y,pos.z));
                snapshot.Add(path,"局部旋转",AuthorPatches.Numbers(rot.x,rot.y,rot.z,rot.w));
                snapshot.Add(path,"局部缩放",AuthorPatches.Numbers(scale.x,scale.y,scale.z));
                foreach(var renderer in node.GetComponents<Renderer>())
                {
                    var materials=renderer.sharedMaterials;
                    for(int slot=0;slot<materials.Length;slot++)
                    {
                        var m=materials[slot];string prefix=slot+":";
                        snapshot.Add(path,prefix+"材质",ObjectKey(m));
                        if(!m || !m.shader)continue;
                        if(!cache.TryGetValue(m,out var fields))
                        {
                            fields=new List<KeyValuePair<string,string>>{new KeyValuePair<string,string>("Shader",ObjectKey(m.shader))};
                            for(int i=0;i<m.shader.GetPropertyCount();i++)
                            {
                                var name=m.shader.GetPropertyName(i);
                                var value=PropertyValue(m,m.shader,i,name);
                                if(value!=null)fields.Add(new KeyValuePair<string,string>(name,value));
                            }
                            cache[m]=fields;
                        }
                        foreach(var f in fields)snapshot.Add(path,prefix+f.Key,f.Value);
                    }
                }
            }
            return snapshot;
        }

        internal static string Label(PropertyPatch patch)
        {
            switch(patch.kind)
            {
                case PatchKind.Position:return "局部位置";
                case PatchKind.Rotation:return "局部旋转";
                case PatchKind.Scale:return "局部缩放";
                case PatchKind.MaterialSlot:return patch.field+":材质";
                case PatchKind.MaterialColor:return patch.field;
                case PatchKind.MenuLabel:return "菜单名称";
                case PatchKind.MenuDefault:return "菜单默认状态";
                default:return patch.field;
            }
        }
        static string Key(string path,string field)=>path+"\0"+field;
        static Dictionary<string,Value[]> Index(AuthorUpdateSnapshot s)=>s.values.GroupBy(v=>Key(v.path,v.field))
            .ToDictionary(g=>g.Key,g=>g.ToArray());
        internal static void Changes(AuthorUpdateSnapshot old,AuthorUpdateSnapshot next,List<AuthorUpdateRow> rows,IEnumerable<PropertyPatch> patches,Dictionary<string,int> blockedPaths)
        {
            var a=Index(old);var b=Index(next);
            var patched=new HashSet<string>(patches.Select(p=>Key(p.path,Label(p))));
            foreach(var key in a.Keys.Union(b.Keys,StringComparer.Ordinal))
            {
                if(patched.Contains(key))continue;
                a.TryGetValue(key,out var prev);b.TryGetValue(key,out var curr);
                if(prev!=null && curr!=null && prev.Select(v=>v.value).SequenceEqual(curr.Select(v=>v.value))) continue;
                var value=(curr??prev)[0]; bool ambiguous=(prev?.Length??0)>1 || (curr?.Length??0)>1;
                bool blocked=blockedPaths.TryGetValue(value.path,out var count);
                rows.Add(new AuthorUpdateRow{category=blocked?"需要你处理":"接收源更新",path=value.path,field=value.field,
                    before=prev==null?"（无）":string.Join(" / ",prev.Select(v=>v.value)),
                    after=curr==null?"（无）":string.Join(" / ",curr.Select(v=>v.value)),
                    reason=blocked?"该修正路径出现 "+count+" 个同名候选，此字段无法逐项对应。":
                        ambiguous?"同路径包含多个来源对象，显示这一组的数值。":"候选衣装基线的值与上次提交时不同。",
                    detail=blocked?"对象路径 "+value.path+"。定位相关部件可查看各个候选。":"比较上次生成时冻结的参数与本次候选基线。"});
            }
        }

        internal static string Picture(GameObject garment,AuthorUpdateSnapshot previous,AuthorUpdateSnapshot next,string path)
        {
            if(SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null)return "无图形设备，未记录预览图。";
            try
            {
                using(var view=new WorkbenchPreview())
                {
                    view.Load(garment);view.Yaw=18;view.Pitch=4;
                    view.Zoom(0);
                    if(previous!=null && previous.cameraDistance>0)
                    {
                        view.Pivot=previous.cameraPivot;view.Distance=previous.cameraDistance;
                    }
                    next.cameraPivot=view.Pivot;next.cameraDistance=view.Distance;
                    view.Render(new Rect(0,0,480,540));var texture=view.Capture();
                    string temp=path+".tmp~";
                    try{
                        var bytes=texture.EncodeToPNG();if(bytes==null || bytes.Length==0)throw new IOException("PNG 编码失败。");
                        File.WriteAllBytes(temp,bytes);
                        if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
                    }finally{Object.DestroyImmediate(texture);if(File.Exists(temp))File.Delete(temp);}
                }
                return "";
            }
            catch(Exception ex){return "衣装固定机位预览失败："+ex.GetBaseException().Message;}
        }
    }
}
