using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Stopwatch=System.Diagnostics.Stopwatch;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    [InitializeOnLoad] public static class AuthorService
    {
        static readonly Queue<BuildJob> queue=new Queue<BuildJob>();
        static readonly Dictionary<string,BuildJob> recent=new Dictionary<string,BuildJob>();
        public static BuildJob Job(string id)=>id!=null && recent.TryGetValue(id,out var job)?job:null;
        public static BuildJob LastFor(AuthorTarget target)=>recent.Values.LastOrDefault(j=>j.target==target);
        static readonly Dictionary<string,List<PatchConflict>> reviews=new Dictionary<string,List<PatchConflict>>();
        static BuildJob active;
        static AuthorTransaction writing;
        public static BuildJob Last {get;private set;}
        internal static void ClearReview(AuthorTarget t){reviews.Remove(t.id);reviewInputs.Remove(t.id);}
        public static IReadOnlyList<PatchConflict> Conflicts(AuthorTarget t)=>reviews.TryGetValue(t.id,out var r)?r:new List<PatchConflict>();
        static AuthorService(){EditorApplication.update+=Tick;}
        public static AuthorProject Create(string name,GameObject outfit,GameObject sourceBody)
        {
            if(string.IsNullOrWhiteSpace(name)||!AuthorAssets.Prefab(outfit)||!AuthorAssets.Prefab(sourceBody))throw new ArgumentException("请填写名称并选择衣装和来源本体 Prefab。");
            var p=ScriptableObject.CreateInstance<AuthorProject>();p.productId=AuthorAssets.Id();p.productName=name.Trim();p.sourceOutfit=outfit;p.sourceBody=sourceBody;
            p.targets.Add(new AuthorTarget{id=AuthorAssets.Id(),body=sourceBody});
            AuthorAssets.Folder(AuthorAssets.ProjectDir(p));AssetDatabase.CreateAsset(p,AuthorAssets.ProjectDir(p)+"/Project.asset");AuthorAssets.Save(p);return p;
        }
        public static AuthorTarget AddTarget(AuthorProject p,GameObject body)
        {
            if(!AuthorAssets.Prefab(body)||p.targets.Any(x=>x.body==body))throw new ArgumentException("请选择尚未加入的本体 Prefab。");
            var t=new AuthorTarget{id=AuthorAssets.Id(),body=body};p.targets.Add(t);AuthorAssets.Save(p);return t;
        }
        public static void ReconnectBody(AuthorProject project, AuthorTarget target, GameObject body)
        {
            RequireEditable(project, target);
            if (target.body || !AuthorAssets.Prefab(body) || !AuthorBridge.IsAvatar(body) || project.targets.Any(t => t != target && t.body == body))
                throw new ArgumentException("请选择尚未关联的本体 Prefab。");
            target.body = body;
            AuthorAssets.Save(project);
        }
        public static string Validate(AuthorProject p,AuthorTarget t){try{AuthorBridge.Validate(p,t);return "";}catch(Exception ex){return ex.GetBaseException().Message;}}
        public static bool IsCurrent(AuthorProject p,AuthorTarget t)=>string.IsNullOrEmpty(Validate(p,t))&&AuthorAssets.Current(p,t);
        public static GameObject Output(AuthorProject p,AuthorTarget t)=>AssetDatabase.LoadAssetAtPath<GameObject>(AuthorAssets.Final(p,t));
        public static GameObject Baseline(AuthorProject p,AuthorTarget t)=>AssetDatabase.LoadAssetAtPath<GameObject>(AuthorAssets.Baseline(p,t));
        public static void Recover(){if(active!=null)throw new InvalidOperationException("请先取消正在运行的生成作业。");AuthorTransaction.Recover();}
        public static bool RecoveryPending=>active==null && AuthorTransaction.Pending;
        internal static void RequireEditable(AuthorProject p,AuthorTarget t)
        {
            if(!p||!p.targets.Contains(t))throw new InvalidOperationException("目标不属于该项目。");
            if(active!=null&&active.project==p)throw new InvalidOperationException("该项目正在生成，可取消后修改。");
        }
        public static BuildJob StartBuild(AuthorProject p,AuthorTarget t)
        {
            if(!p||t==null||!p.targets.Contains(t))throw new ArgumentException("请选择项目内的目标。");
            if(active?.target==t)return active;
            var prior=queue.FirstOrDefault(x=>x.target==t);if(prior!=null)return prior;
            var j=new BuildJob{id=AuthorAssets.Id(),project=p,target=t,state=BuildState.Queued};queue.Enqueue(j);Last=j;recent[j.id]=j;
            foreach(var key in recent.Where(kv=>kv.Value.progress==1).Select(kv=>kv.Key).Take(Math.Max(0,recent.Count-48)).ToArray())recent.Remove(key);
            return j;
        }
        internal static BuildJob QueueReview(AuthorProject p,AuthorTarget t)
        {
            var job=StartBuild(p,t);
            if(job.approval!=null)throw new InvalidOperationException("正在提交已确认的候选。");
            job.reviewOnly=true;return job;
        }
        internal static BuildJob QueueReviewedCommit(AuthorProject p,AuthorTarget t,AuthorUpdateReport report)
        {
            RequireEditable(p,t);
            var job=StartBuild(p,t);job.reviewOnly=false;job.approval=report;return job;
        }
        internal static BuildJob AcceptForReview(AuthorProject p,AuthorTarget t,string jobId,GameObject outfit)
        {
            return AcceptManual(p,t,jobId,outfit,true);
        }
        public static void Cancel(BuildJob job){if(job!=null)job.cancelRequested=true;}
        public static BuildJob AcceptManualOutput(AuthorProject p,AuthorTarget t,string jobId,GameObject outfit) => AcceptManual(p,t,jobId,outfit,false);
        static BuildJob AcceptManual(AuthorProject p,AuthorTarget t,string jobId,GameObject outfit,bool review)
        {
            RequireEditable(p,t);AuthorBridge.Validate(p,t);
            if(string.IsNullOrEmpty(jobId)||t.waitingJob!=jobId||t.waitingFor!=AuthorAssets.SourceKey(p,t))throw new InvalidOperationException("待转换作业或输入已改变，请重新生成。");
            if(!AuthorAssets.Prefab(outfit)||!AuthorBridge.HasMesh(outfit)||AuthorBridge.IsAvatar(outfit)||outfit==p.sourceOutfit||AuthorAssets.AssetPath(outfit).StartsWith(AuthorAssets.Root+"/",StringComparison.Ordinal))throw new InvalidOperationException("请选择本次官方转换实际输出的独立衣装 Prefab。");
            var elapsed=t.waitingSinceUtc>0?Math.Max(0,(DateTime.UtcNow.Ticks-t.waitingSinceUtc)/TimeSpan.TicksPerMillisecond):0;
            long runtime=AuthorUpdateConversionTiming.Take(jobId,outfit);
            if(review){t.reviewConverted=outfit;t.reviewConvertedFor=t.waitingFor;t.reviewOfficialWaitMs=elapsed;t.reviewOfficialRunMs=runtime;}
            else{t.converted=outfit;t.convertedFor=t.waitingFor;t.reviewConverted=null;t.reviewConvertedFor="";}
            t.waitingJob="";t.waitingFor="";t.waitingSinceUtc=0;AuthorAssets.Save(p);
            var job=StartBuild(p,t);recent.Remove(job.id);job.id=jobId;recent[jobId]=job;job.officialWaitMs=elapsed;job.officialRunMs=runtime;job.reviewOnly=review;return job;
        }
        static List<PatchConflict> CurrentReview(AuthorProject p,AuthorTarget t,PatchConflict c)
        {
            RequireEditable(p,t);
            if(!reviews.TryGetValue(t.id,out var list)||!list.Contains(c)||c.patch==null||!t.patches.entries.Contains(c.patch)||reviewInputs[t.id]!=AuthorUpdateReview.InputForReview(p,t))throw new InvalidOperationException("输入或修正已改变，请重新比较。");
            return list;
        }
        public static void Rebind(AuthorProject p,AuthorTarget t,PatchConflict c)
        {
            var list=CurrentReview(p,t,c);
            if(!c.CanRebind)throw new InvalidOperationException("当前修正没有唯一、可读的绑定。");
            t.patches.entries[t.patches.entries.IndexOf(c.patch)]=c.proposedBinding;
            t.patches.resolutions.Add(c.patch.Key+" | explicit rebind | "+c.patch.identity+" -> "+c.proposedBinding.identity);
            list.Remove(c);reviewInputs[t.id]=AuthorUpdateReview.InputForReview(p,t);AuthorAssets.Save(p);
        }
        public static void Resolve(AuthorProject p,AuthorTarget t,PatchConflict c,bool keepAuthor)
        {
            var list=CurrentReview(p,t,c);
            if(keepAuthor && c.incoming==null)throw new InvalidOperationException("定位发生变化，请采用源值并重新选定对象。");
            t.patches.resolutions.Add(c.patch.Key+" | "+c.patch.oldValue+" | "+c.incoming+" | "+c.patch.authorValue+" | "+(keepAuthor?"author":"source"));
            if(keepAuthor)c.patch.oldValue=c.incoming;else t.patches.entries.Remove(c.patch);
            list.Remove(c);reviewInputs[t.id]=AuthorUpdateReview.InputForReview(p,t);AuthorAssets.Save(p);
        }
        static readonly Dictionary<string,string> reviewInputs=new Dictionary<string,string>();
        public static void Tick()
        {
            if(EditorApplication.isCompiling||EditorApplication.isUpdating)return;
            if(active==null){if(queue.Count==0)return;active=queue.Dequeue();}
            var j=active;var p=j.project;var t=j.target;
            var check=Stopwatch.StartNew();
            var original=t.converted;var originalFor=t.convertedFor;
            bool usingDraft=false;
            try{
                usingDraft=(j.reviewOnly||j.approval!=null) && AuthorUpdateReview.ValidDraft(p,t);
                if(usingDraft){t.converted=t.reviewConverted;t.convertedFor=t.reviewConvertedFor;j.officialWaitMs=t.reviewOfficialWaitMs;j.officialRunMs=t.reviewOfficialRunMs;}
                if(j.cancelRequested){End(BuildState.Cancelled,"已在写入边界取消。");return;}
                if(j.state==BuildState.Queued){
                    if(j.approval!=null && (!j.approval.pending || !j.approval.canCommit || !AuthorUpdateReview.Matches(p,t,j.approval))) {End(BuildState.NeedsReview,"候选或输入已改变，请重新比较。");return;}
                    if(AuthorTransaction.Pending)AuthorTransaction.Recover();
                    AuthorBridge.Validate(p,t);reviews.Remove(t.id);
                    if(t.body!=p.sourceBody && (!t.converted || t.convertedFor!=AuthorAssets.SourceKey(p,t))){
                        var key=AuthorAssets.SourceKey(p,t);
                        if(t.waitingFor==key && !string.IsNullOrEmpty(t.waitingJob)){recent.Remove(j.id);j.id=t.waitingJob;recent[j.id]=j;}
                        if(t.waitingFor!=key || t.waitingSinceUtc<=0)t.waitingSinceUtc=DateTime.UtcNow.Ticks;
                        j.checkMs=check.ElapsedMilliseconds;t.waitingJob=j.id;t.waitingFor=key;AuthorAssets.Save(p);
                        if(j.reviewOnly)AuthorUpdateReview.ObserveOfficial(p,t);
                        End(BuildState.NeedsManualStep,"请在 MochiFitter 中完成转换，然后选择本次输出。");return;
                    }
                    if(AuthorAssets.Current(p,t)){
                        j.checkMs=check.ElapsedMilliseconds;
                        if(j.reviewOnly && !File.Exists(AuthorUpdateReview.LastCard(p,t)+".json")){
                            using(var seed=new AuthorTransaction(p,t)){AuthorUpdateReview.Freeze(p,t,seed,AuthorAssets.Input(p,t));seed.Commit();}
                        }
                        End(BuildState.Reused,"已复用当前衣装。");return;
                    }
                    j.input=AuthorAssets.Input(p,t);j.checkMs=check.ElapsedMilliseconds;writing=new AuthorTransaction(p,t);
                    AuthorBridge.MakeBaseline(p,t,t.body==p.sourceBody?p.sourceOutfit:t.converted,writing.Stage+"/New.prefab");
                    j.state=BuildState.Generating;j.progress=.55f;return;
                }
                var raw=writing.Stage+"/New.prefab";var final=writing.Stage+"/Final.prefab";
                if(j.input!=AuthorAssets.Input(p,t)){End(BuildState.NeedsReview,"生成期间输入已改变，请重新生成。");return;}
                if(j.approval!=null && !AuthorUpdateReview.Matches(p,t,j.approval)){End(BuildState.NeedsReview,"上次输出或输入已改变，请重新比较。");return;}
                var replay=Stopwatch.StartNew();
                var candidate=AssetDatabase.LoadAssetAtPath<GameObject>(raw);
                AuthorBridge.ValidateSkinBindings(candidate);
                var conflicts=AuthorPatches.Compare(p,t,candidate,out var satisfied,out var remapped);
                if(conflicts.Count>0){
                    reviews[t.id]=conflicts;reviewInputs[t.id]=j.input;
                    if(!j.reviewOnly){End(BuildState.NeedsReview,"有 "+conflicts.Count+" 项修正需要处理，上次衣装保留。");return;}
                }
                var instance=PrefabUtility.LoadPrefabContents(raw);
                try{
                    if(!j.reviewOnly && t.body!=p.sourceBody){AuthorBridge.MapConvertedMeshes(instance,AuthorAssets.Dir(p,t),writing);AuthorBridge.Save(instance,raw);}
                    foreach(var patch in t.patches.entries.Except(satisfied).Except(conflicts.Select(c=>c.patch)))
                        AuthorPatches.Apply(instance,patch,(key,src)=>MaterialCopy(j.reviewOnly?writing.Stage:AuthorAssets.Dir(p,t),key,src));
                    AuthorBridge.Save(instance,final);
                }finally{PrefabUtility.UnloadPrefabContents(instance);}
                j.replayMs=replay.ElapsedMilliseconds;
                if(j.input!=AuthorAssets.Input(p,t)){End(BuildState.NeedsReview,"提交前输入已改变，请重新生成。");return;}
                if(j.reviewOnly){
                    AuthorUpdateReview.Review(j,candidate,AssetDatabase.LoadAssetAtPath<GameObject>(final),conflicts,satisfied);
                    // Only staging files were written. Dispose releases the target immediately.
                    writing.Commit();End(conflicts.Count==0?BuildState.AwaitingCommit:BuildState.NeedsReview,
                        conflicts.Count==0?"候选已准备，请比较后提交。":"有 "+conflicts.Count+" 项修正需要处理，上次衣装保留。");return;
                }
                var save=Stopwatch.StartNew();
                var previous=AuthorAssets.ReadManifest(p,t);
                StablePrefab.Publish(raw,AuthorAssets.Baseline(p,t),writing);
                string[] changes=StablePrefab.Publish(final,AuthorAssets.Final(p,t),writing);
                if(!AuthorBridge.HasMesh(Output(p,t))||AssetDatabase.GetDependencies(AuthorAssets.Final(p,t)).Any(x=>x.StartsWith(writing.Stage+"/",StringComparison.Ordinal)))throw new IOException("最终衣装含无效引用。");
                writing.Track(AuthorAssets.AssetPath(p));writing.Track(AuthorAssets.Manifest(p,t));
                foreach(var item in satisfied)t.patches.entries.Remove(item);
                foreach(var pair in remapped) {
                    pair.Key.identity=pair.Value.identity;
                    pair.Key.structure=pair.Value.structure;
                }
                if(usingDraft){t.reviewConverted=null;t.reviewConvertedFor="";}
                t.patches.baselineVersion=AuthorAssets.Dep(Baseline(p,t));t.patches.targetId=t.id;AuthorAssets.Save(p);
                var m=new AuthorBuildManifest{productId=p.productId,targetId=t.id,generator=AuthorAssets.Generator,input=AuthorAssets.Input(p,t),output=AuthorAssets.Dep(Output(p,t)),baseline=t.patches.baselineVersion,finalPath=AuthorAssets.Final(p,t),previous=writing.PreviousSnapshot(previous?.output),upgradeChanges=changes,route=t.body==p.sourceBody?"Native MA":"MochiFitter / manual",state="Ready",assetMap=new[]{AuthorAssets.ObjectId(Baseline(p,t)),AuthorAssets.ObjectId(Output(p,t))}};
                File.WriteAllText(AuthorAssets.Manifest(p,t),JsonUtility.ToJson(m,true));AssetDatabase.ImportAsset(AuthorAssets.Manifest(p,t));
                AuthorUpdateReview.Freeze(p,t,writing,m.input);
                writing.Commit();j.saveMs=save.ElapsedMilliseconds;End(BuildState.Ready,"衣装已生成。");
                if(j.approval!=null)try{AuthorUpdateReview.Completed(j);}catch(IOException ex){j.issue+=" 更新摘要未能保存："+ex.Message;}
            }catch(Exception ex){Debug.LogException(ex);if(active!=null)End(BuildState.Failed,ex.GetBaseException().Message);}
            finally{if(usingDraft && j.state!=BuildState.Ready){t.converted=original;t.convertedFor=originalFor;}}
        }
        static Material MaterialCopy(string folder,string key,Material src)
        {
            var path=folder+"/Color-"+AuthorAssets.Hash(key).Substring(0,16)+".mat";
            writing.Track(path);var copy=AssetDatabase.LoadAssetAtPath<Material>(path);
            if(!copy){copy=new Material(src);AssetDatabase.CreateAsset(copy,path);}else EditorUtility.CopySerialized(src,copy);
            return copy;
        }
        static void End(BuildState state,string message)
        {
            var job=active;
            try{writing?.Dispose();}
            catch(Exception ex){Debug.LogException(ex);state=BuildState.Failed;message="恢复日志保留，请恢复上次衣装："+ex.GetBaseException().Message;}
            finally{writing=null;job.state=state;job.issue=message;job.progress=1;Last=job;active=null;}
        }
    }
}
