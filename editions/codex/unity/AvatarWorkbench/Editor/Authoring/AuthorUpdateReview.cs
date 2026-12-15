using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Stopwatch = System.Diagnostics.Stopwatch;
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
        public bool pending, canCommit, fastMaterial, menuBindingConflict;
        public string previousImage, candidateImage, notice, input, outputStamp, candidateId;
        public List<AuthorUpdateRow> rows = new List<AuthorUpdateRow>();
        public long checkMs, officialWaitMs, officialRunMs, replayMs, saveMs, candidateMs, commitMs, baselineRecordMs;
        public string fastMaterialStamp, shapeSyncNotice;
        public int imageSlot;
    }

    public enum AuthorBaselineRecordStatus
    {
        Unsupported, Recorded, EditorBusy, NeedsCurrentBuild, NeedsReview, ReadFailed, ReceiptBusy, WriteFailed
    }

    public readonly struct AuthorBaselineRecordResult
    {
        public AuthorBaselineRecordStatus Status { get; }
        public string Message { get; }

        internal AuthorBaselineRecordResult(AuthorBaselineRecordStatus status, string message)
        {
            Status = status;
            Message = message;
        }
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
                report=ReadStored(p,t,out bool cacheable);
                if(cacheable)reports[key]=report;
            }
            return report;
        }

        internal static AuthorUpdateReport ReadStored(AuthorProject p,AuthorTarget t,out bool cacheable)
        {
            var path=Folder(p,t)+"/review.json";
            var report=File.Exists(path)?JsonUtility.FromJson<AuthorUpdateReport>(File.ReadAllText(path)):null;
            cacheable=true;
            if(report?.pending!=true || !report.canCommit)return report;

            // A manifest inside an unfinished transaction can still be rolled back.
            if(AuthorTransaction.Pending)
            {
                cacheable=false;
                return report;
            }
            try
            {
                var manifest=AuthorAssets.ReadManifest(p,t);
                if(manifest?.state!="Ready")return report;
                if(manifest.publishedReviewKey==PublicationKey(report))
                {
                    MarkPublished(report);
                    report.notice+=" 已根据成品的提交记录恢复摘要。";
                }
                else if(string.IsNullOrEmpty(report.candidateId) && !Matches(p,t,report))
                {
                    report.pending=false;report.canCommit=false;
                    report.notice="这份旧候选已与当前输入或成品不符。请重新生成候选。";
                }
            }
            catch(Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                cacheable=false;
            }
            return report;
        }

        internal static void InvalidateAfterRecovery()=>reports.Clear();

        internal static string PublicationKey(AuthorUpdateReport report)
        {
            if(!string.IsNullOrEmpty(report.candidateId))return report.candidateId;
            // These fields were already persisted for candidates made before candidate IDs.
            return "legacy-"+AuthorAssets.Hash(string.Join("\n",report.input,report.outputStamp,
                report.fastMaterialStamp,report.previousImage,report.candidateImage,
                report.imageSlot.ToString(CultureInfo.InvariantCulture),
                report.candidateMs.ToString(CultureInfo.InvariantCulture)));
        }

        static void MarkPublished(AuthorUpdateReport report)
        {
            report.pending=false;report.canCommit=false;
            report.notice=("已提交此候选。 "+report.notice).Trim();
        }

        static AuthorUpdateReport Copy(AuthorUpdateReport report)
        {
            return JsonUtility.FromJson<AuthorUpdateReport>(JsonUtility.ToJson(report));
        }

        static void Store(AuthorProject p,AuthorTarget t,AuthorUpdateReport report)
        {
            WriteSummary(p,t,report);
            reports[Key(p,t)]=report;
        }

        static void WriteSummary(AuthorProject p,AuthorTarget t,AuthorUpdateReport report)
        {
            try
            {
                AuthorAssets.WriteAtomicText(Folder(p,t)+"/review.json",JsonUtility.ToJson(report,true));
            }
            catch(IOException error) when (AuthorAssets.IsFileBusy(error))
            {
                throw new IOException("更新记录仍被占用，请重试。 "+error.Message,error.HResult);
            }
        }

        public static void ObserveOfficial(AuthorProject p,AuthorTarget t)=>AuthorUpdateConversionTiming.Observe(p,t);
        public static BuildJob Prepare(AuthorProject p,AuthorTarget t)
        {
            return AuthorService.QueueReview(p,t);
        }

        public static bool SeedFastMaterial(AuthorProject p,AuthorTarget t) =>
            RecordFastMaterialBaseline(p,t).Status==AuthorBaselineRecordStatus.Recorded;

        public static AuthorBaselineRecordResult RecordFastMaterialBaseline(AuthorProject p,AuthorTarget t)
        {
            AuthorService.RequireEditable(p,t);
            return AuthorFastMaterialGuard.Seed(p,t);
        }

        public static BuildJob PrepareFastMaterial(AuthorProject p,AuthorTarget t)
        {
            return AuthorService.QueueMaterialReview(p,t,true);
        }

        public static BuildJob PrepareFullConversion(AuthorProject p,AuthorTarget t)
        {
            return AuthorService.QueueMaterialReview(p,t,false);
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
        public static GameObject CandidateSource(AuthorProject p,AuthorTarget t)
        {
            if(t.body==p.sourceBody)return p.sourceOutfit;
            var report=Get(p,t);
            return t.reviewConverted && !(report?.pending==true && report.fastMaterial) ? t.reviewConverted : t.converted;
        }
        internal static string InputForReview(AuthorProject p,AuthorTarget t)
        {
            var report=Get(p,t);
            if(report?.pending==true && report.fastMaterial)return AuthorAssets.Input(p,t);
            return ManualReviewInput(p,t);
        }
        static string ManualReviewInput(AuthorProject p,AuthorTarget t)
        {
            if(!ValidDraft(p,t))return AuthorAssets.Input(p,t);
            var old=t.converted;var receipt=t.convertedFor;
            try{t.converted=t.reviewConverted;t.convertedFor=t.reviewConvertedFor;return AuthorAssets.Input(p,t);}
            finally{t.converted=old;t.convertedFor=receipt;}
        }

        internal static bool Matches(AuthorProject p,AuthorTarget t,AuthorUpdateReport report)
        {
            var current=report.fastMaterial ? AuthorAssets.Input(p,t) : ManualReviewInput(p,t);
            return report.input==current && report.outputStamp==OutputStamp(p,t) && !AuthorAssets.Current(p,t);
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
            var discarded=Copy(report);
            discarded.pending=false;discarded.canCommit=false;
            discarded.notice="已放弃候选，仍使用上次成品。";
            Store(p,t,discarded);
            AuthorService.ClearReview(t);
            t.reviewConverted=null;t.reviewConvertedFor="";AuthorAssets.Save(p);
        }

        internal static void InvalidatePending(AuthorProject p,AuthorTarget t,string reason)
        {
            var report=Get(p,t);
            if(report?.pending!=true)return;
            var invalidated=Copy(report);
            invalidated.pending=false;
            invalidated.canCommit=false;
            invalidated.notice=reason;
            Store(p,t,invalidated);
        }

        internal static void BlockFastMaterial(BuildJob job,string reason,string field="来源与转换衣装的材质映射")
        {
            var p=job.project;var t=job.target;
            var report=new AuthorUpdateReport{pending=true,canCommit=false,fastMaterial=true,
                notice="快速材质更新已暂停，仍使用上次有效衣装。",
                input=AuthorAssets.Input(p,t),outputStamp=OutputStamp(p,t),checkMs=job.checkMs};
            var image=LastCard(p,t)+".png";
            if(File.Exists(image))report.previousImage=image;
            report.rows.Add(new AuthorUpdateRow{category="需要你处理",field=field,
                before="上次验证的绑定",after="当前映射需核对",reason=reason});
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
            var report=new AuthorUpdateReport{pending=true,canCommit=conflicts.Count==0,input=job.input,candidateId=AuthorAssets.Id(),
                outputStamp=OutputStamp(p,t),imageSlot=Get(p,t)?.imageSlot==0?1:0,checkMs=job.checkMs,replayMs=job.replayMs,
                officialWaitMs=job.officialWaitMs,officialRunMs=job.officialRunMs,
                fastMaterial=!string.IsNullOrEmpty(job.fastMaterialStamp),fastMaterialStamp=job.fastMaterialStamp};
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
            if(job.toggleBindings!=null)
            {
                report.rows.AddRange(job.toggleBindings.Issues);
                report.menuBindingConflict=job.toggleBindings.BlocksCommit;
                if(report.menuBindingConflict)report.canCommit=false;
            }
            if(p.sourceBody!=t.body)report.shapeSyncNotice=AuthorBridge.ShapeSyncNotice(p.sourceOutfit,raw);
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
            if(report.fastMaterial)report.notice=("本次只更新已验证的材质属性，复用上次转换几何。 "+report.notice).Trim();
            report.candidateMs=job.ElapsedMs;
            Store(p,t,report);
            AuthorFootwearReview.SupplyCandidate(job,report,candidate);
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
            if(job.state!=BuildState.Ready || job.approval==null)return;
            var completed=Copy(job.approval);
            MarkPublished(completed);
            completed.saveMs=job.saveMs;
            // The clothing transaction is complete even if the summary cannot be replaced.
            reports[Key(job.project,job.target)]=completed;
            if(job.reusedStandaloneMeshes>0)
                completed.notice+=" 沿用 "+job.reusedStandaloneMeshes+" 份已校验的独立网格。";

            if(completed.fastMaterial)
            {
                var clock=Stopwatch.StartNew();
                var result=AuthorFastMaterialGuard.Seed(job.project,job.target);
                completed.baselineRecordMs=clock.ElapsedMilliseconds;
                if(result.Status==AuthorBaselineRecordStatus.Recorded)
                    completed.notice+=" 已记录本次结果，下一次可直接快速更新阴影强度。";
                else
                {
                    const string action="下一次修改源材质前，请处理提示并点击「记录当前有效转换」。";
                    job.issue+=" 快速材质基线待记录。"+action;
                    completed.notice+="\n快速材质基线待记录。"+result.Message+"\n"+action;
                }
            }
            completed.commitMs=job.ElapsedMs;
            WriteSummary(job.project,job.target,completed);
        }
    }
}
