using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    [Serializable] public sealed class AuthorUpdateRow
    {
        public string category, path, field, before, after, reason, detail;
    }

    [Serializable] public sealed class AuthorUpdateReport
    {
        public bool pending, canCommit;
        public string previousImage, candidateImage, notice, input, outputStamp;
        public List<AuthorUpdateRow> rows = new List<AuthorUpdateRow>();
        public long checkMs, officialWaitMs, officialRunMs, replayMs, saveMs;
        public int imageSlot;
    }

    public static class AuthorUpdateReview
    {
        static readonly Dictionary<string, AuthorUpdateReport> reports = new Dictionary<string, AuthorUpdateReport>();
        static string Key(AuthorProject p, AuthorTarget t) => AuthorAssets.SafeId(p.productId)+"/"+AuthorAssets.SafeId(t.id);
        static string Folder(AuthorProject p, AuthorTarget t) => "Library/AvatarWorkbenchAuthor/Reviews/"+Key(p,t);
        internal static string LastCard(AuthorProject p, AuthorTarget t) => AuthorAssets.ProjectDir(p)+"/"+t.id+"-snapshot";

        public static AuthorUpdateReport Get(AuthorProject p, AuthorTarget t)
        {
            if (!p || t==null) return null;
            var key=Key(p,t);
            if (!reports.TryGetValue(key,out var report))
            {
                var path=Folder(p,t)+"/review.json";
                report=File.Exists(path)?JsonUtility.FromJson<AuthorUpdateReport>(File.ReadAllText(path)):null;
                reports[key]=report;
            }
            return report;
        }

        static void Store(AuthorProject p,AuthorTarget t,AuthorUpdateReport report)
        {
            var dir=Folder(p,t);
            Directory.CreateDirectory(dir);
            var dest=dir+"/review.json"; var temp=dest+".tmp";
            File.WriteAllText(temp,JsonUtility.ToJson(report,true));
            if(File.Exists(dest))File.Replace(temp,dest,null);else File.Move(temp,dest);
            reports[Key(p,t)]=report;
        }

        public static void ObserveOfficial(AuthorProject p,AuthorTarget t)=>AuthorUpdateConversionTiming.Observe(p,t);
        public static BuildJob Prepare(AuthorProject p,AuthorTarget t)
        {
            return AuthorService.QueueReview(p,t);
        }

        public static BuildJob Accept(AuthorProject p,AuthorTarget t,string jobId,GameObject explicitOut)
        {
            return AuthorService.AcceptForReview(p,t,jobId,explicitOut);
        }

        public static BuildJob Commit(AuthorProject p,AuthorTarget t)
        {
            var report=Get(p,t);
            if(report==null || !report.pending || !report.canCommit)
                throw new InvalidOperationException("请先比较并处理待复核项。");
            if(!Matches(p,t,report)) throw new InvalidOperationException("输入或上次成品已改变，请重新比较。");
            return AuthorService.QueueReviewedCommit(p,t,report);
        }

        internal static bool ValidDraft(AuthorProject p,AuthorTarget t) => t.body!=p.sourceBody && t.reviewConverted && t.reviewConvertedFor==AuthorAssets.SourceKey(p,t);
        public static GameObject CandidateSource(AuthorProject p,AuthorTarget t) => t.body==p.sourceBody?p.sourceOutfit:(t.reviewConverted?t.reviewConverted:t.converted);
        internal static string InputForReview(AuthorProject p,AuthorTarget t)
        {
            if(!ValidDraft(p,t))return AuthorAssets.Input(p,t);
            var old=t.converted;var receipt=t.convertedFor;
            try{t.converted=t.reviewConverted;t.convertedFor=t.reviewConvertedFor;return AuthorAssets.Input(p,t);}
            finally{t.converted=old;t.convertedFor=receipt;}
        }

        internal static bool Matches(AuthorProject p,AuthorTarget t,AuthorUpdateReport report)
        {
            return report.input==InputForReview(p,t) && report.outputStamp==OutputStamp(p,t);
        }
        static string OutputStamp(AuthorProject p,AuthorTarget t)
        {
            var path=AuthorAssets.Final(p,t);
            return File.Exists(path)?AuthorBridge.FileStamp(path)+"/"+AuthorAssets.Dep(AuthorService.Output(p,t)):"";
        }

        public static void Discard(AuthorProject p,AuthorTarget t)
        {
            AuthorService.RequireEditable(p,t);
            var report=Get(p,t);
            if(report==null || !report.pending)return;
            AuthorService.ClearReview(t);
            t.reviewConverted=null;t.reviewConvertedFor="";AuthorAssets.Save(p);
            report.pending=false; report.canCommit=false;
            report.notice="已放弃候选，仍使用上次成品。";
            Store(p,t,report);
        }

        internal static void Review(BuildJob job,GameObject raw,GameObject candidate,List<PatchConflict> conflicts,List<PropertyPatch> satisfied)
        {
            var p=job.project; var t=job.target;
            var dir=Folder(p,t);Directory.CreateDirectory(dir);
            var previous=LastCard(p,t);
            var old=AuthorUpdateSnapshot.Read(previous);
            if(old!=null && old.input!=AuthorAssets.ReadManifest(p,t)?.input)old=null;
            var current=AuthorUpdateSnapshot.Parameters(raw);
            var report=new AuthorUpdateReport{pending=true,canCommit=conflicts.Count==0,input=job.input,
                outputStamp=OutputStamp(p,t),imageSlot=Get(p,t)?.imageSlot==0?1:0,checkMs=job.checkMs,replayMs=job.replayMs,
                officialWaitMs=job.officialWaitMs,officialRunMs=job.officialRunMs};
            if(old!=null)
            {
                var blockedPaths=new Dictionary<string,int>(StringComparer.Ordinal);
                foreach(var conflict in conflicts)
                {
                    var matches=AuthorReviewLocations.Find(raw.transform,conflict.patch.path,out var match);
                    if(match==ReviewLocationMatch.Ambiguous)blockedPaths[conflict.patch.path]=matches.Length;
                }
                AuthorUpdateSnapshot.Changes(old,current,report.rows,t.patches.entries,blockedPaths);
                if(!string.IsNullOrEmpty(old.image) && File.Exists(previous+".png"))
                {
                    report.previousImage=dir+"/previous-"+report.imageSlot+".png";
                    File.Copy(previous+".png",report.previousImage,true);
                }
            }
            else report.notice="此目标没有已冻结的旧版快照。";
            var image=dir+"/candidate-"+report.imageSlot+".png";
            var issue=AuthorUpdateSnapshot.Picture(candidate,old,current,image);
            if(string.IsNullOrEmpty(issue))report.candidateImage=image;
            else report.notice=(report.notice+" "+issue).Trim();
            foreach(var patch in t.patches.entries)
            {
                var conflict=conflicts.Find(c=>c.patch==patch);
                bool done=satisfied.Contains(patch);
                var incoming=conflict?.incoming ?? conflict?.proposedBinding?.oldValue;
                report.rows.Add(new AuthorUpdateRow{
                    category=conflict!=null?"需要你处理":done?"接收源更新":"保留作者修正",
                    path=patch.path,field=AuthorUpdateSnapshot.Label(patch),before=patch.authorValue,
                    after=conflict!=null?(incoming??"无法定位"):patch.authorValue,
                    reason=conflict!=null?conflict.issue:done?"来源已包含该值，提交后清除重复修正。":"对象与属性绑定验证通过，重放此目标的作者值。",
                    detail="源基线 "+patch.oldValue+"  作者值 "+patch.authorValue+"\n对象 "+patch.identity+
                        (string.IsNullOrEmpty(patch.sourceMaterialId)?"":"\n材质 "+patch.sourceMaterialId+"\n属性 "+patch.colorProperty)
                });
            }
            if(conflicts.Count>0)report.notice=(report.notice+" 候选图包含已验证的修正，待处理字段显示候选源状态。").Trim();
            if(report.rows.Count==0)report.notice=(report.notice+(old==null?" 首次记录衣装参数。":" 已比较的材质、层级和局部姿态数值相同。")).Trim();
            Store(p,t,report);
        }

        internal static void Freeze(AuthorProject p,AuthorTarget t,AuthorTransaction tx,string input)
        {
            var dest=LastCard(p,t);
            var old=AuthorUpdateSnapshot.Read(dest);
            var current=AuthorUpdateSnapshot.Parameters(AuthorService.Baseline(p,t));
            current.input=input;
            tx?.Track(dest+".png"); tx?.Track(dest+".json");
            current.issue=AuthorUpdateSnapshot.Picture(AuthorService.Output(p,t),old,current,dest+".png");
            current.image=string.IsNullOrEmpty(current.issue)?dest+".png":null;
            File.WriteAllText(dest+".json",JsonUtility.ToJson(current));
        }

        internal static void Completed(BuildJob job)
        {
            var report=job.approval;
            if(report==null)return;
            report.pending=false;report.canCommit=false;report.saveMs=job.saveMs;
            report.notice="已提交此候选。 "+report.notice;
            Store(job.project,job.target,report);
        }
    }
}
