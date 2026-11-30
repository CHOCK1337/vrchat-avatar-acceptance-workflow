using System;
using System.IO;
using UnityEditor;

namespace AvatarWorkbench.Authoring
{
    public static class AuthorReview
    {
        static string PathFor(AuthorProject p,AuthorTarget t)=>AuthorAssets.ProjectDir(p)+"/"+AuthorAssets.SafeId(t.id)+"-review.json";
        public static VerificationRecord Current(AuthorProject p,AuthorTarget t)
        {
            string path=PathFor(p,t);if(!File.Exists(path)||!AuthorService.IsCurrent(p,t))return null;
            var r=UnityEngine.JsonUtility.FromJson<VerificationRecord>(File.ReadAllText(path));var m=AuthorAssets.ReadManifest(p,t);
            return r!=null&&r.input==m.input&&r.output==m.output&&File.Exists(r.evidence)?r:null;
        }
        public static VerificationRecord Record(AuthorProject p,AuthorTarget t,string capture,bool passed)
        {
            if(!AuthorService.IsCurrent(p,t))throw new InvalidOperationException("输入或衣装已更新，请重新预览。");
            var m=AuthorAssets.ReadManifest(p,t);var png=Path.GetFullPath(capture);
            var dir=Path.GetFullPath("Artifacts/AuthorWorkbench/Evidence")+Path.DirectorySeparatorChar;
            if(!png.StartsWith(dir,StringComparison.OrdinalIgnoreCase)||!png.EndsWith(".png",StringComparison.OrdinalIgnoreCase)||!File.Exists(png))throw new InvalidOperationException("请使用当前衣装的实际预览截图。");
            var record=UnityEngine.JsonUtility.FromJson<VerificationRecord>(File.ReadAllText(Path.ChangeExtension(png,".json")));
            if(record.input!=m.input||record.output!=m.output)throw new InvalidOperationException("截图属于另一输入或产物。");
            record.status=passed?"Passed":"Failed";record.evidence=png;
            File.WriteAllText(PathFor(p,t),UnityEngine.JsonUtility.ToJson(record,true));AssetDatabase.ImportAsset(PathFor(p,t));return record;
        }
    }
}
