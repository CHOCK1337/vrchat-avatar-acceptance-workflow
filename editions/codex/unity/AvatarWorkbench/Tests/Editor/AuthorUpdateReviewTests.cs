using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorUpdateReviewTests
    {
        string folder;
        AuthorProject project;
        Material fabric;
        AuthorTarget Target=>project.targets[0];

        [SetUp] public void Setup()
        {
            var descriptor=AuthorBridge.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor");
            if(descriptor==null||AuthorBridge.MergeType==null)Assert.Ignore("需要 SDK 与 MA。");
            folder="Assets/AWUpdateTest-"+Guid.NewGuid().ToString("N");AuthorAssets.Folder(folder);
            var body=new GameObject("Body");GameObject avatar;
            try{body.AddComponent(descriptor);avatar=PrefabUtility.SaveAsPrefabAsset(body,folder+"/Body.prefab");}
            finally{Object.DestroyImmediate(body);}
            var shirt=GameObject.CreatePrimitive(PrimitiveType.Cube);
            try{
                fabric=new Material(Shader.Find("Standard"));AssetDatabase.CreateAsset(fabric,folder+"/Cloth.mat");
                shirt.GetComponent<Renderer>().sharedMaterial=fabric;
                var outfit=PrefabUtility.SaveAsPrefabAsset(shirt,folder+"/Shirt.prefab");
                project=AuthorService.Create("Shirt",outfit,avatar);
            }finally{Object.DestroyImmediate(shirt);}
            Assert.That(Run(AuthorService.StartBuild(project,Target)).state,Is.EqualTo(BuildState.Ready));
        }
        [TearDown] public void TearDown()
        {
            if(project){
                var generated=AuthorAssets.Root+"/Generated/"+project.productId;
                if(AssetDatabase.IsValidFolder(generated))AssetDatabase.DeleteAsset(generated);
                var dir=AuthorAssets.ProjectDir(project);AssetDatabase.DeleteAsset(dir);
            }
            if(AssetDatabase.IsValidFolder(folder))AssetDatabase.DeleteAsset(folder);
        }
        static BuildJob Run(BuildJob job){for(int i=0;i<6 && job.progress<1;i++)AuthorService.Tick();return job;}
        void Shadow(float value){fabric.SetFloat("_Glossiness",value);EditorUtility.SetDirty(fabric);AssetDatabase.SaveAssetIfDirty(fabric);}
        [Test] public void CandidateDoesNotPublishPrivateColorAndExplainsPublicChange()
        {
            AuthorPatches.Save(project,Target,"",PatchKind.MaterialColor,"0:_Color","0.2,0.4,0.6,1");
            Assert.That(Run(AuthorService.StartBuild(project,Target)).Good,Is.True);
            var old=AuthorService.Output(project,Target).GetComponent<Renderer>().sharedMaterial;
            var oldMat=AuthorAssets.FileHash(AssetDatabase.GetAssetPath(old));var oldPrefab=AuthorAssets.FileHash(AuthorAssets.Final(project,Target));
            var oldCard=File.ReadAllBytes(AuthorUpdateReview.LastCard(project,Target)+".json");
            Shadow(.8125f);
            Assert.That(Run(AuthorUpdateReview.Prepare(project,Target)).state,Is.EqualTo(BuildState.AwaitingCommit));
            var review=AuthorUpdateReview.Get(project,Target);
            Assert.That(review.rows.Any(x=>x.category=="接收源更新"&&x.field=="0:_Glossiness"&&x.after=="0.8125"),Is.True);
            Assert.That(review.rows.Any(x=>x.category=="保留作者修正"&&x.field=="0:_Color"),Is.True);
            Assert.That(AuthorAssets.FileHash(AssetDatabase.GetAssetPath(old)),Is.EqualTo(oldMat));
            Assert.That(AuthorAssets.FileHash(AuthorAssets.Final(project,Target)),Is.EqualTo(oldPrefab));
            CollectionAssert.AreEqual(oldCard,File.ReadAllBytes(AuthorUpdateReview.LastCard(project,Target)+".json"));
            Assert.That(AuthorService.RecoveryPending,Is.False);
            if(!string.IsNullOrEmpty(review.previousImage))CollectionAssert.AreEqual(File.ReadAllBytes(AuthorUpdateReview.LastCard(project,Target)+".png"),File.ReadAllBytes(review.previousImage));
            Assert.That(Run(AuthorUpdateReview.Commit(project,Target)).state,Is.EqualTo(BuildState.Ready));
            var output=AuthorService.Output(project,Target).GetComponent<Renderer>().sharedMaterial;
            Assert.That(output.GetFloat("_Glossiness"),Is.EqualTo(.8125f));Assert.That(output.color.r,Is.EqualTo(.2f).Within(.00001));
            Assert.That(AuthorUpdateReview.Get(project,Target).pending,Is.False);
        }

        [Test] public void DuplicateBoundNodesGroupChangesUnderNeedsReviewOnlyAtTheBlockedPath()
        {
            void AddNamedChildren()
            {
                var path=AssetDatabase.GetAssetPath(project.sourceOutfit);
                var asset=PrefabUtility.LoadPrefabContents(path);
                try
                {
                    foreach(var name in new[]{"Hand.L","Decoration"})new GameObject(name).transform.SetParent(asset.transform,false);
                    var cuff=asset.transform.Find("Arm/Cuff");
                    var arm=new GameObject("Arm");arm.transform.SetParent(asset.transform,false);
                    if(!cuff)new GameObject("Cuff").transform.SetParent(arm.transform,false);
                    else cuff.localScale=Vector3.one*1.1f;
                    PrefabUtility.SaveAsPrefabAsset(asset,path);
                }
                finally{PrefabUtility.UnloadPrefabContents(asset);}
            }
            AddNamedChildren();
            Assert.That(Run(AuthorService.StartBuild(project,Target)).Good,Is.True);
            AuthorPatches.Save(project,Target,"Hand.L",PatchKind.Position,"","0.006,0,0");
            AuthorPatches.Save(project,Target,"Arm/Cuff",PatchKind.Position,"","0.008,0,0");
            Assert.That(Run(AuthorService.StartBuild(project,Target)).Good,Is.True);
            AddNamedChildren();
            Assert.That(Run(AuthorUpdateReview.Prepare(project,Target)).state,Is.EqualTo(BuildState.NeedsReview));
            var report=AuthorUpdateReview.Get(project,Target);
            foreach(var field in new[]{"局部旋转","局部缩放"})
            {
                var hand=report.rows.Single(x=>x.path=="Hand.L" && x.field==field);
                Assert.That(hand.category,Is.EqualTo("需要你处理"));
                Assert.That(hand.reason,Does.Contain("2 个同名候选"));
                Assert.That(hand.detail,Does.Contain("Hand.L"));
                var decoration=report.rows.Single(x=>x.path=="Decoration" && x.field==field);
                Assert.That(decoration.category,Is.EqualTo("接收源更新"));
            }
            var nested=report.rows.Single(x=>x.path=="Arm/Cuff" && x.field=="局部缩放");
            Assert.That(nested.category,Is.EqualTo("需要你处理"));
            Assert.That(nested.reason,Does.Contain("2 个同名候选"));
            Assert.That(report.canCommit,Is.False);
        }

        [Test] public void UnsupportedMaterialTrial_UsesRegularReviewAndReportsCandidateAndCommitTimes()
        {
            Assert.That(AuthorFastMaterialGuard.SupportsTarget(project,Target),Is.False);
            Assert.That(AuthorUpdateReview.SeedFastMaterial(project,Target),Is.False);
            Assert.That(AuthorUpdateReview.RecordFastMaterialBaseline(project,Target).Status,Is.EqualTo(AuthorBaselineRecordStatus.Unsupported));
            Shadow(.6f);
            var j=Run(AuthorUpdateReview.PrepareFastMaterial(project,Target));
            Assert.That(j.state,Is.EqualTo(BuildState.AwaitingCommit),j.issue);
            var review=AuthorUpdateReview.Get(project,Target);
            Assert.That(review.fastMaterial,Is.False);
            Assert.That(review.candidateMs,Is.GreaterThan(0));
            Assert.That(review.candidateMs,Is.GreaterThanOrEqualTo(review.replayMs));
            Assert.That(review.officialWaitMs,Is.Zero);
            Assert.That(review.officialRunMs,Is.Zero);
            Assert.That(Run(AuthorUpdateReview.Commit(project,Target)).state,Is.EqualTo(BuildState.Ready));
            var saved=AuthorUpdateReview.Get(project,Target);
            Assert.That(saved.pending,Is.False);
            Assert.That(saved.commitMs,Is.GreaterThan(0));
            Assert.That(saved.commitMs,Is.GreaterThanOrEqualTo(saved.saveMs));
            Assert.That(saved.baselineRecordMs,Is.Zero);
            Assert.That(AuthorService.Output(project,Target).GetComponent<Renderer>().sharedMaterial.GetFloat("_Glossiness"),Is.EqualTo(.6f));
            Assert.Throws<InvalidOperationException>(()=>AuthorUpdateReview.PrepareFullConversion(project,Target));
        }

        [Test] public void LockedReviewFileKeepsPendingCandidateAndCanBeDiscardedAfterRelease()
        {
            if(Application.platform!=RuntimePlatform.WindowsEditor)Assert.Ignore("用于验证 Windows 原子替换和文件共享。");
            Shadow(.6f);
            Assert.That(Run(AuthorUpdateReview.Prepare(project,Target)).state,Is.EqualTo(BuildState.AwaitingCommit));
            var report=AuthorUpdateReview.Get(project,Target);
            var path="Library/AvatarWorkbenchAuthor/Reviews/"+project.productId+"/"+Target.id+"/review.json";
            var bytes=File.ReadAllBytes(path);
            using(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                Assert.Throws<IOException>(()=>AuthorUpdateReview.Discard(project,Target));
            Assert.That(File.ReadAllBytes(path),Is.EqualTo(bytes));
            Assert.That(AuthorUpdateReview.Get(project,Target),Is.SameAs(report));
            Assert.That(report.pending,Is.True);
            Assert.That(report.canCommit,Is.True);
            Assert.That(Directory.GetFiles(Path.GetDirectoryName(path),"*.tmp"),Is.Empty);
            AuthorUpdateReview.Discard(project,Target);
            Assert.That(AuthorUpdateReview.Get(project,Target).pending,Is.False);
        }

        [Test] public void CommittedCandidateRecoversFromLockedSummaryAfterLaterBuild()
        {
            if(Application.platform!=RuntimePlatform.WindowsEditor)Assert.Ignore("用于验证 Windows 原子替换和文件共享。");
            Shadow(.625f);
            Assert.That(Run(AuthorUpdateReview.Prepare(project,Target)).state,Is.EqualTo(BuildState.AwaitingCommit));
            var pending=AuthorUpdateReview.Get(project,Target);
            var path="Library/AvatarWorkbenchAuthor/Reviews/"+project.productId+"/"+Target.id+"/review.json";
            var bytes=File.ReadAllBytes(path);
            Assert.That(pending.candidateId,Is.Not.Null.And.Not.Empty);

            using(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var committed=Run(AuthorUpdateReview.Commit(project,Target));
                Assert.That(committed.state,Is.EqualTo(BuildState.Ready),committed.issue);
                Assert.That(committed.issue,Does.Contain("释放后可生成下一份候选"));
                Assert.That(AuthorUpdateReview.Get(project,Target).pending,Is.False);
                Assert.That(pending.pending,Is.True);
                Assert.Throws<InvalidOperationException>(()=>AuthorUpdateReview.Commit(project,Target));
                Assert.That(AuthorAssets.ReadManifest(project,Target).publishedReviewKey,Is.EqualTo(pending.candidateId));

                Shadow(.75f);
                Assert.That(Run(AuthorService.StartBuild(project,Target)).state,Is.EqualTo(BuildState.Ready));
                var reloaded=AuthorUpdateReview.ReadStored(project,Target,out bool cacheable);
                Assert.That(cacheable,Is.True);
                Assert.That(reloaded.candidateId,Is.EqualTo(pending.candidateId));
                Assert.That(reloaded.pending,Is.False);
                Assert.That(reloaded.canCommit,Is.False);
                Assert.That(reloaded.notice,Does.Contain("恢复摘要"));
                CollectionAssert.AreEqual(bytes,File.ReadAllBytes(path));
            }

            Assert.That(Directory.GetFiles(Path.GetDirectoryName(path),"*.tmp"),Is.Empty);
            Shadow(.8125f);
            Assert.That(Run(AuthorUpdateReview.Prepare(project,Target)).state,Is.EqualTo(BuildState.AwaitingCommit));
            var next=AuthorUpdateReview.ReadStored(project,Target,out _);
            Assert.That(next.pending,Is.True);
            Assert.That(next.canCommit,Is.True);
            Assert.That(next.candidateId,Is.Not.EqualTo(pending.candidateId));
        }

        [Test] public void StaleLegacyCandidateCallsForAComparisonWithoutClaimingPublication()
        {
            Shadow(.625f);
            Assert.That(Run(AuthorUpdateReview.Prepare(project,Target)).state,Is.EqualTo(BuildState.AwaitingCommit));
            var pending=AuthorUpdateReview.Get(project,Target);
            var legacy=JsonUtility.FromJson<AuthorUpdateReport>(JsonUtility.ToJson(pending));
            legacy.candidateId=null;
            var path="Library/AvatarWorkbenchAuthor/Reviews/"+project.productId+"/"+Target.id+"/review.json";
            File.WriteAllText(path,JsonUtility.ToJson(legacy));
            var bytes=File.ReadAllBytes(path);
            Assert.That(AuthorUpdateReview.ReadStored(project,Target,out _).canCommit,Is.True);

            Shadow(.75f);
            var stale=AuthorUpdateReview.ReadStored(project,Target,out _);
            Assert.That(stale.pending,Is.False);
            Assert.That(stale.canCommit,Is.False);
            Assert.That(stale.notice,Does.Contain("重新生成候选"));
            CollectionAssert.AreEqual(bytes,File.ReadAllBytes(path));
        }

        [Test] public void FailedPublicationKeepsPendingReview()
        {
            Shadow(.625f);
            Assert.That(Run(AuthorUpdateReview.Prepare(project,Target)).state,Is.EqualTo(BuildState.AwaitingCommit));
            var report=AuthorUpdateReview.Get(project,Target);
            var commit=new BuildJob{project=project,target=Target,approval=report,state=BuildState.Failed};

            AuthorUpdateReview.Completed(commit);

            Assert.That(AuthorUpdateReview.Get(project,Target),Is.SameAs(report));
            Assert.That(report.pending,Is.True);
            Assert.That(report.canCommit,Is.True);
        }

        [Test] public void StaleOrDiscardedReviewCannotPublish()
        {
            Shadow(.625f);
            Assert.That(Run(AuthorUpdateReview.Prepare(project,Target)).state,Is.EqualTo(BuildState.AwaitingCommit));
            var old=AuthorAssets.FileHash(AuthorAssets.Final(project,Target));
            Shadow(.75f);
            Assert.Throws<InvalidOperationException>(()=>AuthorUpdateReview.Commit(project,Target));
            Assert.That(Run(AuthorUpdateReview.Prepare(project,Target)).state,Is.EqualTo(BuildState.AwaitingCommit));
            AuthorUpdateReview.Discard(project,Target);
            Assert.Throws<InvalidOperationException>(()=>AuthorUpdateReview.Commit(project,Target));
            Assert.That(AuthorAssets.FileHash(AuthorAssets.Final(project,Target)),Is.EqualTo(old));
        }
    }
}
