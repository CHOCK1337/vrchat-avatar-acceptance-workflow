using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    [Serializable] public sealed class ExportEntry
    {
        public string path,guid,category,hash;
    }
    [Serializable] public sealed class ExportManifest
    {
        public string productId,targetId,version,input,output,fingerprint,packageHash,prefab;
        public bool localOnly;
        public List<ExportEntry> assets=new List<ExportEntry>();
        public string[] included,dependencies,upgradeChanges;
    }
    public static class AuthorExport
    {
        public static string[] Dependencies(AuthorProject p,AuthorTarget t)
        {
            var path=AuthorAssets.Final(p,t);
            return AssetDatabase.GetDependencies(path,true).Where(x=>x!=path && !x.StartsWith("Resources/",StringComparison.Ordinal) && !x.StartsWith("Library/",StringComparison.Ordinal)).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        }
        public static string Export(AuthorProject p,AuthorTarget t,string release)
        {
            AuthorService.RequireEditable(p,t);
            if(!Regex.IsMatch(release??"",@"\A[0-9]+\.[0-9]+\.[0-9]+(?:[-.][A-Za-z0-9]+)*\z")||release.Length>64)throw new ArgumentException("发行版本应类似 1.0.0 或 1.0.0-test。");
            if(!AuthorService.IsCurrent(p,t))throw new InvalidOperationException("当前衣装已过期或缺少依赖，请重新生成。");
            AuthorBridge.ValidateSkinBindings(AuthorService.Output(p,t));
            var built=AuthorAssets.ReadManifest(p,t);var path=AuthorAssets.Final(p,t);
            var sale=new HashSet<string>(p.includedAssets.Select(AuthorAssets.AssetPath));
            var test=new HashSet<string>(p.localTestAssets.Select(AuthorAssets.AssetPath));
            var external=new HashSet<string>(p.externalAssets.Select(AuthorAssets.AssetPath));
            var protectedAssets=new HashSet<string>(p.targets.Select(z=>z.body).Concat(new[]{p.sourceBody}).Where(x=>x).SelectMany(x=>AssetDatabase.GetDependencies(AuthorAssets.AssetPath(x))),StringComparer.Ordinal);
            var profiles=new HashSet<string>(p.targets.SelectMany(z=>new[]{AuthorAssets.AssetPath(z.reverseProfile),AuthorAssets.AssetPath(z.forwardProfile)}));
            var manifest=new ExportManifest{productId=p.productId,targetId=t.id,version=release,input=built.input,output=built.output,prefab=path,localOnly=!p.distributionRightsConfirmed,upgradeChanges=built.upgradeChanges};
            var listed=new List<string>();var declared=new SortedSet<string>(StringComparer.Ordinal);
            foreach(var asset in new[]{path}.Concat(Dependencies(p,t))){
                string category;bool include=false;
                if(asset==path|| (asset.StartsWith(AuthorAssets.Dir(p,t)+"/Color-",StringComparison.Ordinal)&&asset.EndsWith(".mat",StringComparison.Ordinal)) ||
                    (asset.StartsWith(AuthorAssets.Dir(p,t)+"/Mesh-",StringComparison.Ordinal)&&asset.EndsWith(".asset",StringComparison.Ordinal)&&AssetDatabase.GetMainAssetTypeAtPath(asset)==typeof(Mesh))){category="generated";include=true;}
                else if(asset.StartsWith(AuthorAssets.Root+"/",StringComparison.Ordinal)||profiles.Contains(asset)||BlockedType(asset))
                    throw new InvalidDataException("商品引用了作者端、测试、场景或转换配置："+asset);
                else if(asset.StartsWith("Packages/",StringComparison.Ordinal)){
                    var name=asset.Split('/')[1];if(name=="com.codex.avatar-workbench"||!p.externalPackages.Contains(name))throw new InvalidDataException("请声明所需外部包："+name);
                    var pkg=UnityEditor.PackageManager.PackageInfo.FindForAssetPath(asset);declared.Add(name+" @ "+(pkg?.version??"unknown"));category="package";
                }else{
                    var bodyAsset=protectedAssets.Contains(asset);
                    if(bodyAsset&&(asset.EndsWith(".fbx",StringComparison.OrdinalIgnoreCase)||asset.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase)||AssetDatabase.GetMainAssetTypeAtPath(asset)==typeof(Mesh)))
                        throw new InvalidDataException("衣装引用本体模型："+asset);
                    int choices=(sale.Contains(asset)?1:0)+(test.Contains(asset)?1:0)+(external.Contains(asset)?1:0);
                    if(choices!=1)throw new InvalidDataException("请为依赖选择唯一来源："+asset);
                    if(external.Contains(asset)){category="external";declared.Add(asset+" (GUID "+AssetDatabase.AssetPathToGUID(asset)+")");}
                    else{
                        if(bodyAsset)throw new InvalidDataException("本体资源须由买家预装："+asset);
                        include=true;category=test.Contains(asset)?"local-test":"author-licensed";manifest.localOnly|=test.Contains(asset);
                    }
                }
                if(include)listed.Add(asset);
                manifest.assets.Add(new ExportEntry{path=asset,guid=AssetDatabase.AssetPathToGUID(asset),category=category,hash=AssetDatabase.GetAssetDependencyHash(asset).ToString()});
            }
            manifest.included=listed.OrderBy(x=>x,StringComparer.Ordinal).ToArray();manifest.dependencies=declared.ToArray();
            // Upgrade notes describe the transition, not the bytes of this immutable release.
            var changeNotes=manifest.upgradeChanges;manifest.upgradeChanges=null;
            manifest.fingerprint=AuthorAssets.Hash(JsonUtility.ToJson(manifest));manifest.upgradeChanges=changeNotes;
            var parent=Path.GetFullPath("Artifacts/AuthorWorkbench/"+AuthorAssets.SafeId(p.productId)+"/"+release);
            var folder=Path.Combine(parent,AuthorAssets.SafeId(t.id));const string file="Outfit.unitypackage";
            if(Directory.Exists(folder)){
                var old=JsonUtility.FromJson<ExportManifest>(File.ReadAllText(Path.Combine(folder,"ExportManifest.json")));
                bool sameInputs=old.productId==manifest.productId && old.targetId==manifest.targetId && old.version==release && old.input==manifest.input &&
                    old.output==manifest.output && old.localOnly==manifest.localOnly && old.prefab==manifest.prefab && old.included.SequenceEqual(manifest.included) &&
                    old.dependencies.SequenceEqual(manifest.dependencies) && old.assets.Select(x=>JsonUtility.ToJson(x)).SequenceEqual(manifest.assets.Select(x=>JsonUtility.ToJson(x)));
                if(!sameInputs||old.packageHash!=AuthorAssets.FileHash(Path.Combine(folder,file)))throw new IOException("此发行版本已有不同内容或包已损坏，请使用新版本。");
                return Path.Combine(folder,file);
            }
            Directory.CreateDirectory(parent);string tmp=Path.Combine(parent,".pending-"+AuthorAssets.Id());Directory.CreateDirectory(tmp);
            try{
                var package=Path.Combine(tmp,file);AssetDatabase.ExportPackage(manifest.included,package,ExportPackageOptions.Default);
                var actual=PackagePaths(package).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
                if(!actual.SequenceEqual(manifest.included))throw new InvalidDataException("包内实际路径与发行清单不同："+string.Join(", ",actual.Except(manifest.included).Concat(manifest.included.Except(actual))));
                manifest.packageHash=AuthorAssets.FileHash(package);
                File.WriteAllText(Path.Combine(tmp,"ExportManifest.json"),JsonUtility.ToJson(manifest,true));
                File.WriteAllText(Path.Combine(tmp,"INSTALL.txt"),p.productName+" "+release+" / "+t.body.name+"\n"+(manifest.localOnly?"仅供本地测试\n":"")+"1. 安装目标本体及以下依赖。\n"+string.Join("\n",declared)+"\n2. 导入 Outfit.unitypackage，将 "+path+" 拖到本体根节点。\n3. 升级时导入新版本，保留已有 Prefab 实例和 .meta。\n");
                Directory.Move(tmp,folder);return Path.Combine(folder,file);
            }finally{if(Directory.Exists(tmp))Directory.Delete(tmp,true);}
        }
        static bool BlockedType(string p) => p.EndsWith(".unity",StringComparison.OrdinalIgnoreCase)||p.IndexOf("/Editor/",StringComparison.OrdinalIgnoreCase)>=0&&!p.StartsWith("Packages/",StringComparison.Ordinal)||p.IndexOf("/Tests/",StringComparison.OrdinalIgnoreCase)>=0 || p.EndsWith(".npz",StringComparison.OrdinalIgnoreCase);
        // Unity packages are gzip-compressed tar archives. Verify the actual pathname entries, including unexpected ones.
        public static List<string> PackagePaths(string path)
        {
            var output=new List<string>();var slab=new byte[65536];var header=new byte[512];
            using(var stream=File.OpenRead(path))using(var gz=new GZipStream(stream,CompressionMode.Decompress)){
                while(true){
                    ReadFully(gz,header,512);if(header.All(x=>x==0))break;
                    string name=Encoding.UTF8.GetString(header,0,100).TrimEnd('\0');
                    long len=Convert.ToInt64(Encoding.ASCII.GetString(header,124,12).Trim('\0',' '),8);
                    bool pathname=name.EndsWith("/pathname",StringComparison.Ordinal);
                    if(pathname&&len>32768)throw new InvalidDataException("包路径过长。");
                    long bytes=len;while(bytes>0){int n=(int)Math.Min(bytes,slab.Length);ReadFully(gz,slab,n);if(pathname)output.Add(Encoding.UTF8.GetString(slab,0,n).TrimEnd('\0','\r','\n'));bytes-=n;}
                    int pad=(int)((512-len%512)%512);if(pad>0)ReadFully(gz,slab,pad);
                }
            }return output;
        }
        static void ReadFully(Stream s,byte[] b,int count){int pos=0;while(pos<count){int n=s.Read(b,pos,count-pos);if(n==0)throw new EndOfStreamException();pos+=n;}}
    }
}
