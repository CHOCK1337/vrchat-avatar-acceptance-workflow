using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    // The journal lives outside Assets, so Unity never sees a duplicate GUID.
    internal sealed class AuthorTransaction : IDisposable
    {
        const string Journal="Library/AvatarWorkbenchAuthor/transaction";
        [Serializable] sealed class Entry { public string path; public bool existed,meta,directory; }
        [Serializable] sealed class Record {public string product,target,id;public List<Entry> entries=new List<Entry>();}
        readonly Record record;
        readonly string generated,projectDir;
        bool committed;
        internal string Stage => AuthorAssets.Root+"/Staging/"+record.id;
        string Log => Journal+"/record-"+record.entries.Count.ToString("D5")+".json";
        internal AuthorTransaction(AuthorProject p,AuthorTarget t)
        {
            if(Directory.Exists(Journal)) Recover();
            record=new Record{product=AuthorAssets.SafeId(p.productId),target=AuthorAssets.SafeId(t.id),id=AuthorAssets.Id()};
            generated=AuthorAssets.Dir(p,t);projectDir=AuthorAssets.ProjectDir(p);
            Directory.CreateDirectory(Journal);WriteLog();
            try{EnsureFolder(Stage);EnsureFolder(generated);}catch{Dispose();throw;}
        }
        void WriteLog()
        {
            string tmp=Log+".new"; File.WriteAllText(tmp,JsonUtility.ToJson(record));
            File.Move(tmp,Log);
        }
        internal static bool Pending=>Directory.Exists(Journal);
        internal static void Recover()
        {
            if(!Pending)return;
            if(File.Exists(Journal+"/done")){var idDone=AuthorAssets.SafeId(File.ReadAllText(Journal+"/done"));var stageDone=AuthorAssets.Root+"/Staging/"+idDone;if(AssetDatabase.IsValidFolder(stageDone))AssetDatabase.DeleteAsset(stageDone);FinishCleanup();return;}
            var log=Directory.GetFiles(Journal,"record-*.json").OrderByDescending(x=>x,StringComparer.Ordinal).FirstOrDefault()??Journal+"/record.json";
            if(!File.Exists(log)){if(!Directory.EnumerateFileSystemEntries(Journal).Any()){Directory.Delete(Journal);return;}throw new IOException("作者恢复日志不完整："+Journal);}
            var r=JsonUtility.FromJson<Record>(File.ReadAllText(log));
            var product=AuthorAssets.SafeId(r.product);var target=AuthorAssets.SafeId(r.target);var id=AuthorAssets.SafeId(r.id);
            var g=AuthorAssets.Root+"/Generated/"+product+"/"+target;var d=AuthorAssets.Root+"/Projects/"+product;var stage=AuthorAssets.Root+"/Staging/"+id;
            for(int i=r.entries.Count-1;i>=0;i--){
                var e=r.entries[i];var path=e.path;
                if(!SafePath(path,g,d,stage))throw new IOException("无效恢复路径："+path);
                if(e.directory){if(!e.existed && Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()){Directory.Delete(path);if(!e.meta&&File.Exists(path+".meta"))File.Delete(path+".meta");}continue;}
                Restore(path,Journal+"/"+i+".asset",e.existed);Restore(path+".meta",Journal+"/"+i+".meta",e.meta);
            }
            if(AssetDatabase.IsValidFolder(stage))AssetDatabase.DeleteAsset(stage);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);FinishCleanup();
        }
        static bool SafePath(string path,string generated,string projectDir,string stage)
        {
            if(string.IsNullOrEmpty(path)||path.Contains("..")||path.Contains("\\")||Path.IsPathRooted(path))return false;
            return path.StartsWith(generated+"/",StringComparison.Ordinal)||path.StartsWith(projectDir+"/",StringComparison.Ordinal)||
                path==stage||path.StartsWith(stage+"/",StringComparison.Ordinal)||generated.StartsWith(path+"/",StringComparison.Ordinal)||stage.StartsWith(path+"/",StringComparison.Ordinal)||path==generated;
        }
        static void Restore(string path,string backup,bool exists)
        {
            if(exists)File.Copy(backup,path,true);else if(File.Exists(path))File.Delete(path);
        }
        static void FinishCleanup(){if(Directory.Exists(Journal))Directory.Delete(Journal,true);}
        void EnsureFolder(string path)
        {
            if(AssetDatabase.IsValidFolder(path)) return;
            EnsureFolder(path.Substring(0,path.LastIndexOf('/')));Track(path,true);AuthorAssets.Folder(path);
        }
        internal void Track(string path,bool directory=false)
        {
            if(!SafePath(path,generated,projectDir,Stage))throw new InvalidOperationException("写入不属于本目标："+path);
            if(record.entries.Any(x=>x.path==path))return;
            int index=record.entries.Count;var entry=new Entry{path=path,directory=directory,existed=directory?Directory.Exists(path):File.Exists(path),meta=File.Exists(path+".meta")};
            if(!directory&&entry.existed)File.Copy(path,Journal+"/"+index+".asset");
            if(entry.meta)File.Copy(path+".meta",Journal+"/"+index+".meta");
            record.entries.Add(entry);WriteLog();
        }
        internal string PreviousSnapshot(string digest)
        {
            if(string.IsNullOrEmpty(digest))return "";
            string previous="Library/AvatarWorkbenchAuthor/Previous/"+record.product+"/"+record.target+"/"+AuthorAssets.Hash(digest);
            if(File.Exists(previous+"/index.json"))return previous;
            Directory.CreateDirectory(previous);
            for(int i=0;i<record.entries.Count;i++){
                var item=record.entries[i];if(item.directory||!item.existed)continue;
                File.Copy(Journal+"/"+i+".asset",previous+"/"+i+".asset",true);
                if(item.meta)File.Copy(Journal+"/"+i+".meta",previous+"/"+i+".meta",true);
            }
            File.WriteAllText(previous+"/index.json",JsonUtility.ToJson(record,true));return previous;
        }
        internal void Commit(){File.WriteAllText(Journal+"/done",record.id);committed=true;}
        public void Dispose()
        {
            if(!committed && Pending){ // Remove owned candidates before parent-folder recovery.
                if(AssetDatabase.IsValidFolder(Stage))AssetDatabase.DeleteAsset(Stage);
                Recover();return;
            }
            if(AssetDatabase.IsValidFolder(Stage))AssetDatabase.DeleteAsset(Stage);
            FinishCleanup();
        }
    }
}
