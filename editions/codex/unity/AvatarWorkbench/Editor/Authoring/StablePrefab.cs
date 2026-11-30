using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static class StablePrefab
    {
        static readonly Regex References=new Regex(@"(?m)(?<head>^--- !u!\d+ &)(?<id>-?\d+)|(?<ref>\{fileID: )(?<id>-?\d+)(?=\})");
        static Dictionary<string,List<long>> Objects(GameObject root)
        {
            var result=new Dictionary<string,List<long>>();
            foreach(var n in root.GetComponentsInChildren<Transform>(true)){
                var path=AnimationUtility.CalculateTransformPath(n,root.transform);
                foreach(var obj in new UnityEngine.Object[]{n.gameObject}.Concat(n.GetComponents<Component>())){
                    if(!obj||!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj,out string guid,out long id))throw new InvalidDataException("衣装对象缺少可保存的身份："+path);
                    var key=path+"|"+obj.GetType().FullName;if(!result.TryGetValue(key,out var ids))result[key]=ids=new List<long>();ids.Add(id);
                }
            }
            return result;
        }
        internal static string[] Publish(string candidate,string target,AuthorTransaction transaction)
        {
            if(AssetDatabase.GetDependencies(candidate).Any(p=>p!=candidate&&p.StartsWith(AuthorAssets.Root+"/Staging/",StringComparison.Ordinal)))throw new InvalidDataException("候选包含暂存资产引用。");
            transaction.Track(target);
            var previous=AssetDatabase.LoadAssetAtPath<GameObject>(target);
            if(!previous){if(!AssetDatabase.CopyAsset(candidate,target))throw new IOException("无法生成 "+target);return Array.Empty<string>();}
            var before=Objects(previous);var after=Objects(AssetDatabase.LoadAssetAtPath<GameObject>(candidate));
            var map=new Dictionary<long,long>();var preserved=new Dictionary<string,long[]>();
            foreach(var pair in before){
                if(!after.TryGetValue(pair.Key,out var ids))continue;
                if(ids.Count>1||pair.Value.Count>1){
                    if(!ids.OrderBy(x=>x).SequenceEqual(pair.Value.OrderBy(x=>x)))throw new InvalidDataException("无法安全保留重复节点或组件的文件身份："+pair.Key);
                }else map[ids[0]]=pair.Value[0];
                preserved[pair.Key]=pair.Value.OrderBy(x=>x).ToArray();
            }
            var local=after.Values.SelectMany(x=>x).Select(x=>map.TryGetValue(x,out var v)?v:x).ToArray();
            if(local.Distinct().Count()!=local.Length)throw new InvalidDataException("候选内部文件标识冲突。");
            var source=File.ReadAllText(candidate);
            if(!source.StartsWith("%YAML",StringComparison.Ordinal))throw new InvalidDataException("稳定升级需要在 Force Text 工程中生成 Prefab。");
            var content=References.Replace(source,m=>{
                var val=long.Parse(m.Groups["id"].Value);return map.TryGetValue(val,out var stable)?(m.Groups["head"].Success?m.Groups["head"].Value:m.Groups["ref"].Value)+stable:m.Value;});
            File.WriteAllText(target,content,new UTF8Encoding(false));AssetDatabase.ImportAsset(target,ImportAssetOptions.ForceSynchronousImport|ImportAssetOptions.ForceUpdate);
            var updated=Objects(AssetDatabase.LoadAssetAtPath<GameObject>(target));
            foreach(var kv in preserved)if(!updated.TryGetValue(kv.Key,out var actual)||!actual.OrderBy(x=>x).SequenceEqual(kv.Value))throw new InvalidDataException("提交后文件身份验证失败："+kv.Key);
            return before.Keys.Except(after.Keys).Select(x=>"Removed: "+x).Concat(after.Keys.Except(before.Keys).Select(x=>"Added: "+x)).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        }
    }
}
