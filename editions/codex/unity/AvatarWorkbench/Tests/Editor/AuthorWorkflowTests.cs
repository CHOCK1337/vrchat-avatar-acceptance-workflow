using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorWorkflowTests
    {
        string folder;
        AuthorProject p;
        AuthorTarget T=>p.targets[0];
        GameObject outfit,body;
        Material shared;
        [SetUp] public void SetUp()
        {
            if(AuthorBridge.MergeType==null||AuthorBridge.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor")==null)Assert.Ignore("需要 MA 与 VRChat SDK。");
            folder="Assets/AWAuthorTest-"+Guid.NewGuid().ToString("N");AuthorAssets.Folder(folder);
            var avatar=new GameObject("Fixture Avatar");
            try{avatar.AddComponent<Animator>();avatar.AddComponent(AuthorBridge.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor"));body=PrefabUtility.SaveAsPrefabAsset(avatar,folder+"/Body.prefab");}finally{Object.DestroyImmediate(avatar);}
            var mesh=new Mesh{name="Sleeve Mesh",vertices=new[]{Vector3.zero,Vector3.right,Vector3.up},triangles=new[]{0,1,2}};
            mesh.AddBlendShapeFrame("Bend",100,new[]{Vector3.up,Vector3.zero,Vector3.zero},null,null);AssetDatabase.CreateAsset(mesh,folder+"/Sleeve.asset");
            shared=new Material(Shader.Find("Standard"));AssetDatabase.CreateAsset(shared,folder+"/Fabric.mat");
            var g=new GameObject("Garment");try{g.AddComponent(AuthorBridge.MergeType);var child=new GameObject("Sleeve");child.transform.SetParent(g.transform,false);
                var skin=child.AddComponent<SkinnedMeshRenderer>();skin.sharedMesh=mesh;skin.sharedMaterial=shared;
                outfit=PrefabUtility.SaveAsPrefabAsset(g,folder+"/Source.prefab");
            }finally{Object.DestroyImmediate(g);}
            p=AuthorService.Create("Fixture",outfit,body);
        }
        [TearDown] public void TearDown(){
            if(p){var generated=AuthorAssets.Root+"/Generated/"+p.productId;var project=AuthorAssets.ProjectDir(p);
                if(AssetDatabase.IsValidFolder(generated))AssetDatabase.DeleteAsset(generated);AssetDatabase.DeleteAsset(project);}
            if(!string.IsNullOrEmpty(folder)&&AssetDatabase.IsValidFolder(folder))AssetDatabase.DeleteAsset(folder);
        }
        BuildJob Build(){var j=AuthorService.StartBuild(p,T);for(int i=0;i<4 && j.progress<1;i++)AuthorService.Tick();return j;}
        void Ready(){var j=Build();Assert.That(j.Good,Is.True,j.issue);}
        static string Id(Object o)=>AuthorAssets.ObjectId(o);
        static string Bytes(GameObject g){var a=AssetDatabase.GetAssetPath(g);return AuthorAssets.FileHash(a)+AuthorAssets.FileHash(a+".meta");}
        float Cuff()=>AuthorService.Output(p,T).transform.Find("Sleeve").localPosition.x;
        void Patch()=>AuthorPatches.Save(p,T,"Sleeve",PatchKind.Position,"","0.01,0,0");
        void Edit(Action<GameObject> mutate){
            var a=AssetDatabase.GetAssetPath(outfit);var g=PrefabUtility.LoadPrefabContents(a);try{mutate(g);PrefabUtility.SaveAsPrefabAsset(g,a);}finally{PrefabUtility.UnloadPrefabContents(g);}
        }
        [Test] public void MissingTarget_CanReconnectWithoutLosingThePreviousGarmentOrPatch()
        {
            Ready(); Patch(); Ready();
            string targetId = T.id;
            string previous = Bytes(AuthorService.Output(p,T));
            T.body = null;
            AuthorAssets.Save(p);
            Assert.That(AuthorService.Validate(p,T), Is.Not.Empty);
            Assert.Throws<ArgumentException>(() => AuthorService.ReconnectBody(p,T,outfit));
            AuthorService.ReconnectBody(p,T,body);
            Ready();
            Assert.That(T.id, Is.EqualTo(targetId));
            Assert.That(T.patches.entries.Count, Is.EqualTo(1));
            Assert.That(Bytes(AuthorService.Output(p,T)), Is.EqualTo(previous));
        }
        [Test] public void SkinBindings_AllowUnusedSlotsAndRejectMissingWeightedBones()
        {
            var g = new GameObject("Sleeve");
            var mesh = new Mesh { vertices = new[] { Vector3.zero }, bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity } };
            try
            {
                var skin = g.AddComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = mesh;
                skin.bones = new Transform[] { g.transform, null };
                mesh.boneWeights = new[] { new BoneWeight { boneIndex0 = 0, weight0 = 1f } };
                Assert.DoesNotThrow(() => AuthorBridge.ValidateSkinBindings(g));
                mesh.boneWeights = new[] { new BoneWeight { boneIndex0 = 1, weight0 = 1f } };
                StringAssert.Contains("Sleeve", Assert.Throws<InvalidDataException>(() => AuthorBridge.ValidateSkinBindings(g)).Message);
            }
            finally { Object.DestroyImmediate(g); Object.DestroyImmediate(mesh); }
        }
        [Test] public void NativeRoute_UsesExistingAssembly(){
            Ready();Assert.That(AuthorService.Output(p,T).GetComponentsInChildren(AuthorBridge.MergeType,true).Length,Is.EqualTo(1));
            Assert.That(AuthorAssets.ReadManifest(p,T).route,Is.EqualTo("Native MA"));Assert.That(string.IsNullOrEmpty(T.waitingJob));
        }
        [Test] public void Build_DoesNotMutateInputs(){
            var o=Bytes(outfit);var b=Bytes(body);var material=AuthorAssets.Dep(shared);Ready();Patch();Ready();
            Assert.That(Bytes(outfit),Is.EqualTo(o));Assert.That(Bytes(body),Is.EqualTo(b));Assert.That(AuthorAssets.Dep(shared),Is.EqualTo(material));
        }
        [Test] public void RepeatedBuild_IsSemanticallyIdempotent(){
            Ready();var output=AuthorService.Output(p,T);string id=Id(output.transform.Find("Sleeve"));var count=output.GetComponentsInChildren<Component>(true).Length;
            Assert.That(Build().state,Is.EqualTo(BuildState.Reused));Assert.That(Id(AuthorService.Output(p,T).transform.Find("Sleeve")),Is.EqualTo(id));
            Assert.That(AuthorService.Output(p,T).GetComponentsInChildren<Component>(true).Length,Is.EqualTo(count));
        }
        [Test] public void SavedPatch_ReplaysAfterReopen_AndClearInvalidatesOutput(){
            Ready();Patch();Assert.That(AuthorService.IsCurrent(p,T),Is.False);Ready();Assert.That(Cuff(),Is.EqualTo(.01f));
            AssetDatabase.ImportAsset(AssetDatabase.GetAssetPath(p),ImportAssetOptions.ForceUpdate);
            p=AssetDatabase.LoadAssetAtPath<AuthorProject>(AssetDatabase.GetAssetPath(p));Assert.That(T.patches.entries.Single().authorValue,Is.EqualTo("0.01,0,0"));
            Assert.That(AuthorService.Baseline(p,T).transform.Find("Sleeve").localPosition.x,Is.Zero);
            AuthorPatches.Clear(p,T,T.patches.entries[0].Key);Assert.That(AuthorService.IsCurrent(p,T),Is.False);Ready();Assert.That(Cuff(),Is.Zero);
        }
        [Test] public void UnchangedSourceField_PreservesAuthorPatch(){
            Ready();Patch();Ready();Edit(g=>g.transform.localScale=Vector3.one*1.25f);Ready();Assert.That(Cuff(),Is.EqualTo(.01f));
            Assert.That(AuthorService.Output(p,T).transform.localScale.x,Is.EqualTo(1.25f));
        }
        [Test] public void SameFieldChange_ProducesConflict_AndResolutionExpires(){
            Ready();Patch();Ready();string previous=Bytes(AuthorService.Output(p,T));Edit(g=>g.transform.Find("Sleeve").localPosition=Vector3.right*.02f);
            Assert.That(Build().state,Is.EqualTo(BuildState.NeedsReview));Assert.That(Bytes(AuthorService.Output(p,T)),Is.EqualTo(previous));var c=AuthorService.Conflicts(T).Single();
            Assert.That(c.incoming,Is.EqualTo("0.02,0,0"));AuthorService.Resolve(p,T,c,true);Ready();Assert.That(Cuff(),Is.EqualTo(.01f));
            Edit(g=>g.transform.Find("Sleeve").localPosition=Vector3.right*.03f);Assert.That(Build().state,Is.EqualTo(BuildState.NeedsReview));
            AuthorService.Resolve(p,T,AuthorService.Conflicts(T).Single(),false);Ready();Assert.That(Cuff(),Is.EqualTo(.03f));
        }
        [Test] public void SourceAlreadyContainsPatch_ResolvesWithoutConflict(){
            Ready();Patch();Ready();Edit(g=>g.transform.Find("Sleeve").localPosition=Vector3.right*.01f);Ready();Assert.That(T.patches.entries,Is.Empty);Assert.That(Cuff(),Is.EqualTo(.01f));
        }
        [Test] public void MissingOrAmbiguousBinding_RequiresReview(){
            Ready();Patch();Ready();Edit(g=>g.transform.Find("Sleeve").name="Cuff");Assert.That(Build().state,Is.EqualTo(BuildState.NeedsReview));Assert.That(Cuff(),Is.EqualTo(.01f));
            Assert.That(AuthorService.Conflicts(T).Single().incoming,Is.Null);
        }
        [Test] public void CancelledJob_PreservesLastGoodOutput_AndCanRetry(){
            Ready();var old=Bytes(AuthorService.Output(p,T));Patch();var j=AuthorService.StartBuild(p,T);Assert.That(AuthorService.StartBuild(p,T),Is.SameAs(j));
            AuthorService.Tick();Assert.That(j.state,Is.EqualTo(BuildState.Generating));AuthorService.Cancel(j);AuthorService.Tick();Assert.That(j.state,Is.EqualTo(BuildState.Cancelled));
            Assert.That(Bytes(AuthorService.Output(p,T)),Is.EqualTo(old));Ready();Assert.That(Cuff(),Is.EqualTo(.01f));
        }
        [Test] public void InterruptedCommit_RestoresPrefabAndMeta(){
            Ready();var stable=AuthorAssets.Final(p,T);var before=Bytes(AuthorService.Output(p,T));var tx=new AuthorTransaction(p,T);
            tx.Track(stable);File.WriteAllText(stable,"interrupted write");AuthorService.Recover();
            Assert.That(Bytes(AuthorService.Output(p,T)),Is.EqualTo(before));Assert.That(AuthorService.RecoveryPending,Is.False);
        }
        [Test] public void InputChangedDuringBuild_DoesNotCommitStaleCandidate(){
            Ready();var old=Bytes(AuthorService.Output(p,T));Patch();var j=AuthorService.StartBuild(p,T);AuthorService.Tick();
            Edit(g=>g.transform.localScale=Vector3.one*1.2f);AuthorService.Tick();Assert.That(j.state,Is.EqualTo(BuildState.NeedsReview));
            Assert.That(Bytes(AuthorService.Output(p,T)),Is.EqualTo(old));
        }
        [Test] public void BlendShapeAndMaterial_AreIsolated_UnsupportedEditsRejected(){
            Ready();var color=shared.color;
            AuthorPatches.Save(p,T,"Sleeve",PatchKind.BlendShape,"Bend","45");AuthorPatches.Save(p,T,"Sleeve",PatchKind.MaterialColor,"0:_Color","0.1,0.2,0.3,1");Ready();
            var skin=AuthorService.Output(p,T).transform.Find("Sleeve").GetComponent<SkinnedMeshRenderer>();Assert.That(skin.GetBlendShapeWeight(0),Is.EqualTo(45));
            Assert.That(skin.sharedMaterial,Is.Not.SameAs(shared));Assert.That(shared.color,Is.EqualTo(color));
            Assert.Throws<ArgumentOutOfRangeException>(()=>AuthorPatches.Save(p,T,"Sleeve",(PatchKind)999,"","0"));
            Assert.Throws<InvalidOperationException>(()=>AuthorPatches.Save(p,T,"Sleeve",PatchKind.BlendShape,"NoSuchShape","100"));
        }
        [Test] public void Route_MissingProfile_BlocksBeforeMutation(){
            var second=AssetDatabase.GenerateUniqueAssetPath(folder+"/TargetB.prefab");AssetDatabase.CopyAsset(AuthorAssets.AssetPath(body),second);
            var b=AuthorService.AddTarget(p,AssetDatabase.LoadAssetAtPath<GameObject>(second));Assert.That(AuthorService.Validate(p,b),Is.Not.Empty);
            Assert.That(File.Exists(AuthorAssets.Final(p,b)),Is.False);Ready();Assert.That(AuthorService.Output(p,b),Is.Null);
        }
        [Test] public void ProfileFileChanges_InvalidateFingerprintWithoutARename(){
            File.WriteAllText(folder+"/pose.json","{}");File.WriteAllBytes(folder+"/field.bytes",new byte[]{12,24});
            File.WriteAllText(folder+"/desc.json","{}");
            File.WriteAllText(folder+"/profile.json","{\"poseDataPath\":\"pose.json\",\"fieldDataPath\":\"field.bytes\",\"clothingAvatarDataPath\":\"desc.json\",\"baseAvatarDataPath\":\"desc.json\"}");
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            T.reverseProfile=AssetDatabase.LoadAssetAtPath<TextAsset>(folder+"/profile.json");
            string before=AuthorBridge.ProfileSignature(T);File.WriteAllBytes(folder+"/field.bytes",new byte[]{12,24,36});
            Assert.That(AuthorBridge.ProfileSignature(T),Is.Not.EqualTo(before));
        }
        [Test] public void Values_UseTypedToleranceAndEquivalentQuaternionSigns(){
            Assert.That(AuthorPatches.Same(PatchKind.Position,"1,0,0","1.000001,0,0"));
            Assert.That(AuthorPatches.Same(PatchKind.Position,"1,0,0","1.001,0,0"),Is.False);
            Assert.That(AuthorPatches.Same(PatchKind.Rotation,"0,0,0,1","0,0,0,-1"));
        }
        [Test] public void Export_RejectsUndeclaredExternalReferences(){
            Ready();var error=Assert.Throws<InvalidDataException>(()=>AuthorExport.Export(p,T,"1.0.0"));
            Assert.That(error.Message,Does.Contain("声明").Or.Contain("来源"));Assert.Throws<ArgumentException>(()=>AuthorExport.Export(p,T,"../test"));
        }
        [Test] public void Export_ExcludesBody_AndProtectsPreviousRelease(){
            Ready();foreach(var d in AuthorExport.Dependencies(p,T)){if(d.StartsWith("Packages/")){var name=d.Split('/')[1];if(!p.externalPackages.Contains(name))p.externalPackages.Add(name);}else p.includedAssets.Add(AssetDatabase.LoadMainAssetAtPath(d));}
            string package=AuthorExport.Export(p,T,"1.0.0");
            try{var actual=AuthorExport.PackagePaths(package);Assert.That(actual,Does.Contain(AuthorAssets.Final(p,T)));Assert.That(actual,Does.Not.Contain(AuthorAssets.AssetPath(body)));Assert.That(actual,Does.Not.Contain(AuthorAssets.AssetPath(outfit)));
                Assert.That(AuthorExport.Export(p,T,"1.0.0"),Is.EqualTo(package));var digest=AuthorAssets.FileHash(package);Patch();Ready();Assert.Throws<IOException>(()=>AuthorExport.Export(p,T,"1.0.0"));Assert.That(AuthorAssets.FileHash(package),Is.EqualTo(digest));}
            finally{var owned=Path.GetFullPath("Artifacts/AuthorWorkbench/"+p.productId);if(Directory.Exists(owned))Directory.Delete(owned,true);}
        }
    }
}
