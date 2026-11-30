using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorBridge
    {
        internal const string MenuNode = "AW Outfit Switch";
        internal static Type Find(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType(name,false)).FirstOrDefault(t=>t!=null);
        internal static Type Ma(string name) => Find("nadena.dev.modular_avatar.core."+name);
        internal static Type MergeType => Ma("ModularAvatarMergeArmature");
        internal static Type FitterType => Find("OutfitRetargetingSystem");
        internal static string ConverterFingerprint()
        {
            var executables=AssetDatabase.FindAssets("OutfitRetargetingSystem").Select(AssetDatabase.GUIDToAssetPath)
                .Where(x=>x.EndsWith("/SuperMochiFitter/Editor/OutfitRetargetingSystem.exe",StringComparison.OrdinalIgnoreCase))
                .Select(x=>AssetDatabase.AssetPathToGUID(x)+"/"+AssetDatabase.GetAssetDependencyHash(x)).OrderBy(x=>x,StringComparer.Ordinal);
            return string.Join("|",executables);
        }
        internal static bool HasMesh(GameObject root) => root && (root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(s=>s.sharedMesh && s.sharedMesh.vertexCount>0)
            || root.GetComponentsInChildren<MeshFilter>(true).Any(s=>s.sharedMesh && s.sharedMesh.vertexCount>0));
        internal static bool IsAvatar(GameObject root) => root && root.GetComponentsInChildren<Component>(true).Any(x=>x && x.GetType().Name=="VRCAvatarDescriptor");
        internal static void Validate(AuthorProject p,AuthorTarget t)
        {
            if (!p || p.schemaVersion!=1 || !p.targets.Contains(t) || p.targets.Count(z=>z.id==t.id)!=1) throw new InvalidOperationException("作者项目或目标标识无效。");
            AuthorAssets.SafeId(p.productId); AuthorAssets.SafeId(t.id);
            if (!AuthorAssets.Prefab(p.sourceOutfit) || !HasMesh(p.sourceOutfit) || IsAvatar(p.sourceOutfit)) throw new InvalidOperationException("请选择包含衣装网格的独立 Prefab。");
            if (!AuthorAssets.Prefab(p.sourceBody) || !IsAvatar(p.sourceBody) || !AuthorAssets.Prefab(t.body) || !IsAvatar(t.body)) throw new InvalidOperationException("来源和目标都需要带 Avatar Descriptor 的本体 Prefab。");
            if (MergeType==null) throw new InvalidOperationException("缺少 Modular Avatar。");
            if (p.sourceBody==t.body) return;
            if (FitterType==null) throw new InvalidOperationException("该目标缺少 MochiFitter。");
            Profile(t.reverseProfile,t.sourceProfileName,true,p.sourceBody);
            Profile(t.forwardProfile,t.targetProfileName,false,t.body);
        }
        // Profiles refer to files alongside the config and, for shared Template data, its parent.
        internal static string ProfileSignature(AuthorTarget t) => string.Join("|",new[]{t.reverseProfile,t.forwardProfile}.Select(profile=>{
            if (!profile) return "-";
            var files=ProfileFiles(profile).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase);
            return AuthorAssets.Dep(profile)+string.Join("|",files.Select(x=>x+":"+FileStamp(x)));
        }));
        private static readonly Dictionary<string,(long,long,string)> hashCache=new Dictionary<string,(long,long,string)>(StringComparer.OrdinalIgnoreCase);
        internal static string FileStamp(string p)
        {
            var f=new FileInfo(p); if(!f.Exists) return "missing";
            if(!hashCache.TryGetValue(p,out var v)||v.Item1!=f.Length||v.Item2!=f.LastWriteTimeUtc.Ticks)
                hashCache[p]=(f.Length,f.LastWriteTimeUtc.Ticks,AuthorAssets.FileHash(p));
            return hashCache[p].Item3;
        }
        static string Referenced(TextAsset profile,string rel)
        {
            if(string.IsNullOrWhiteSpace(rel) || Path.IsPathRooted(rel) || rel.Split('/','\\').Contains("..")) throw new InvalidOperationException("Profile 中存在无效文件路径。");
            var dir=Path.GetDirectoryName(AuthorAssets.AssetPath(profile)); var f=Path.Combine(dir,rel);
            return (File.Exists(f)?f:Path.Combine(Path.GetDirectoryName(dir),rel)).Replace('\\','/');
        }
        static IEnumerable<string> ProfileFiles(TextAsset profile)
        {
            var cfg=JObject.Parse(profile.text);
            foreach(var k in new[]{"poseDataPath","fieldDataPath","baseAvatarDataPath","clothingAvatarDataPath"}) yield return Referenced(profile,(string)cfg[k]);
            foreach(var field in cfg["blendShapeFields"] ?? new JArray()) if(field["path"]!=null) yield return Referenced(profile,(string)field["path"]);
            foreach(var k in new[]{"baseAvatarDataPath","clothingAvatarDataPath"}){
                var desc=Referenced(profile,(string)cfg[k]); if(!File.Exists(desc)) continue;
                var data=JObject.Parse(File.ReadAllText(desc));var pose=(string)data["basePose"];
                if(!string.IsNullOrEmpty(pose)) yield return Referenced(profile,pose);
                var model=(string)data["defaultFBXPath"]; if(!string.IsNullOrEmpty(model) && model.StartsWith("Assets/",StringComparison.Ordinal)) yield return model;
            }
        }
        static void Profile(TextAsset profile,string name,bool reverse,GameObject body)
        {
            var label=reverse?"来源反向 Profile":"目标正向 Profile";
            if(!profile) throw new InvalidOperationException("缺少"+label+"。");
            try {
                var cfg=JObject.Parse(profile.text);
                var clothing=JObject.Parse(File.ReadAllText(Referenced(profile,(string)cfg["clothingAvatarDataPath"])));
                var avatar=JObject.Parse(File.ReadAllText(Referenced(profile,(string)cfg["baseAvatarDataPath"])));
                var own=reverse?clothing:avatar;var other=reverse?avatar:clothing;
                if(!string.Equals((string)own["name"],name,StringComparison.OrdinalIgnoreCase)||!string.Equals((string)other["name"],"Template",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("本体名称或转换方向不匹配");
                if(!AssetDatabase.GetDependencies(AuthorAssets.AssetPath(body)).Contains((string)own["defaultFBXPath"],StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("Profile 的 FBX 与选定本体不匹配");
                foreach(var path in ProfileFiles(profile)) if(!File.Exists(path)) throw new FileNotFoundException(path);
            }catch(Exception ex){throw new InvalidOperationException(label+" "+profile.name+" 无法使用："+ex.Message,ex);}
        }

        internal static void MakeBaseline(AuthorProject p,AuthorTarget t,GameObject input,string path)
        {
            var scene=EditorSceneManager.NewPreviewScene();
            try {
                var avatar=(GameObject)PrefabUtility.InstantiatePrefab(t.body,scene);
                var outfit=(GameObject)PrefabUtility.InstantiatePrefab(input,avatar.transform);
                PrefabUtility.UnpackPrefabInstance(outfit,PrefabUnpackMode.Completely,InteractionMode.AutomatedAction);
                if(outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any() && !outfit.GetComponentInChildren(MergeType,true)){
                    var setup=Find("nadena.dev.modular_avatar.core.editor.SetupOutfit")?.GetMethod("SetupOutfitUI",new[]{typeof(GameObject)});
                    if(setup==null) throw new InvalidOperationException("安装的 MA 没有 Setup Outfit 入口。");
                    setup.Invoke(null,new object[]{outfit});
                    if(!outfit.GetComponentInChildren(MergeType,true)) throw new InvalidOperationException("MA 未生成 Merge Armature。请检查衣装骨架。");
                }
                if(p.managedToggle) InstallToggle(outfit,p.productName);
                outfit.transform.SetParent(null,false); outfit.name="Outfit";
                if(outfit.GetComponentsInChildren<Transform>(true).Any(x=>GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(x.gameObject)>0)) throw new InvalidOperationException("衣装含缺失脚本，请安装衣装声明的依赖。");
                Save(outfit,path);
            } finally{EditorSceneManager.ClosePreviewScene(scene);}
        }
        internal static void MapConvertedMeshes(GameObject outfit,string targetDir,AuthorTransaction transaction)
        {
            // OMOCHI mesh sub-assets need the converter's Editor importer. Publish real Unity meshes instead.
            var copies=new Dictionary<Mesh,Mesh>();
            var logicalKeys=new HashSet<string>();
            Mesh Standalone(Mesh src,Component owner)
            {
                if(!src||!AuthorAssets.AssetPath(src).EndsWith(".omochi",StringComparison.OrdinalIgnoreCase))return src;
                if(copies.TryGetValue(src,out var shared))return shared;
                var key=AnimationUtility.CalculateTransformPath(owner.transform,outfit.transform)+"|"+owner.GetType().Name;
                if(!logicalKeys.Add(key))throw new InvalidOperationException("转换网格对象定位重复："+key);
                string path=targetDir+"/Mesh-"+AuthorAssets.Hash(key).Substring(0,20)+".asset";
                transaction.Track(path);var mesh=AssetDatabase.LoadAssetAtPath<Mesh>(path);
                if(!mesh){mesh=UnityEngine.Object.Instantiate(src);mesh.name=src.name;AssetDatabase.CreateAsset(mesh,path);}
                else{EditorUtility.CopySerialized(src,mesh);EditorUtility.SetDirty(mesh);AssetDatabase.SaveAssetIfDirty(mesh);}
                if(mesh.vertexCount!=src.vertexCount||mesh.blendShapeCount!=src.blendShapeCount||mesh.subMeshCount!=src.subMeshCount)
                    throw new InvalidDataException("转换网格保存不完整："+src.name);
                copies[src]=mesh;return mesh;
            }
            foreach(var s in outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true))s.sharedMesh=Standalone(s.sharedMesh,s);
            foreach(var m in outfit.GetComponentsInChildren<MeshFilter>(true))m.sharedMesh=Standalone(m.sharedMesh,m);
            foreach(var c in outfit.GetComponentsInChildren<MeshCollider>(true))c.sharedMesh=Standalone(c.sharedMesh,c);
        }
        internal static void ValidateSkinBindings(GameObject outfit)
        {
            foreach (var skin in outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = skin.sharedMesh;
                if (!mesh) throw new InvalidDataException("衣片缺少网格：" + skin.name);
                var bones = skin.bones;
                var weights = mesh.GetAllBoneWeights();
                for (int i = 0; i < weights.Length; i++)
                {
                    var weight = weights[i];
                    if (weight.weight <= 0) continue;
                    int index = weight.boneIndex;
                    if (index < 0 || index >= bones.Length || !bones[index])
                        throw new InvalidDataException("衣片 " + skin.name + " 的有效权重引用缺失骨骼，索引 " + index + "。");
                }
            }
        }
        internal static void Save(GameObject obj,string path)
        {
            PrefabUtility.SaveAsPrefabAsset(obj,path,out bool ok);
            if(!ok) throw new IOException("无法保存衣装 "+path);
        }
        static void InstallToggle(GameObject outfit,string label)
        {
            if(outfit.transform.Find(MenuNode)) throw new InvalidOperationException("作者菜单节点名称与源衣装重复。");
            var node=new GameObject(MenuNode); node.transform.SetParent(outfit.transform,false);
            var menu=node.AddComponent(Ma("ModularAvatarMenuItem"));
            var ctrl=menu.GetType().GetField("Control");
            if(ctrl==null) throw new InvalidOperationException("MA 菜单缺少 VRChat SDK 支持。");
            var value=Activator.CreateInstance(ctrl.FieldType);
            var type=ctrl.FieldType.GetField("type");type.SetValue(value,Enum.Parse(type.FieldType,"Toggle"));
            ctrl.FieldType.GetField("value").SetValue(value,1f);ctrl.SetValue(menu,value);
            var so=new SerializedObject(menu);
            so.FindProperty("label").stringValue=label;so.FindProperty("isDefault").boolValue=true;so.FindProperty("automaticValue").boolValue=true;so.ApplyModifiedPropertiesWithoutUndo();
            node.AddComponent(Ma("ModularAvatarMenuInstaller"));
            var toggle=node.AddComponent(Ma("ModularAvatarObjectToggle"));
            // Keep the authored visible state. MA hides these pieces only when the switch is off.
            toggle.GetType().GetProperty("Inverted").SetValue(toggle,true);
            var objects=(System.Collections.IList)toggle.GetType().GetProperty("Objects").GetValue(toggle);
            var itemType=objects.GetType().GetGenericArguments()[0];
            var reference=itemType.GetField("Object");
            var renderers=outfit.GetComponentsInChildren<Renderer>(true).Where(x=>x.gameObject.activeSelf && x.gameObject!=outfit).Select(x=>x.gameObject).Distinct().ToArray();
            if(renderers.Length==0)throw new InvalidOperationException("没有可由衣装开关控制的衣片。");
            foreach(var part in renderers){
                var item=Activator.CreateInstance(itemType);var target=Activator.CreateInstance(reference.FieldType);
                reference.FieldType.GetMethod("Set",new[]{typeof(GameObject)}).Invoke(target,new object[]{part});
                reference.SetValue(item,target);itemType.GetField("Active").SetValue(item,false);objects.Add(item);
            }
        }
    }
}
