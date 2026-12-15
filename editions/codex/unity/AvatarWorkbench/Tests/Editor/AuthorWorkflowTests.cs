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
        const string TintValue = "0.25,0.5,0.75,1";
        Material SecondMaterial()
        {
            var material = new Material(shared);
            AssetDatabase.CreateAsset(material, folder + "/Other.mat");
            return material;
        }
        void SaveTint()
        {
            AuthorPatches.Save(p,T,"Sleeve",PatchKind.MaterialColor,"0:_Color",TintValue);
            Ready();
        }
        [TestCase(false)]
        [TestCase(true)]
        public void MaterialColor_EqualColorReplacementOrSwap_RequiresReview(bool swap)
        {
            var other = SecondMaterial();
            Edit(g => g.transform.Find("Sleeve").GetComponent<Renderer>().sharedMaterials = new[] { shared, other });
            Ready(); SaveTint();
            var output = AuthorService.Output(p,T);
            var frozen = Bytes(output);
            var privateMaterial = output.transform.Find("Sleeve").GetComponent<Renderer>().sharedMaterial;
            var frozenMaterial = AuthorAssets.FileHash(AssetDatabase.GetAssetPath(privateMaterial));
            Edit(g => g.transform.Find("Sleeve").GetComponent<Renderer>().sharedMaterials = swap ? new[] { other, shared } : new[] { other, other });
            Assert.That(Build().state, Is.EqualTo(BuildState.NeedsReview));
            Assert.That(Bytes(AuthorService.Output(p,T)), Is.EqualTo(frozen));
            Assert.That(AuthorAssets.FileHash(AssetDatabase.GetAssetPath(privateMaterial)), Is.EqualTo(frozenMaterial));
            Assert.That(T.patches.entries.Single().authorValue, Is.EqualTo(TintValue));
        }
        [Test] public void MeshFilter_ReplacementAtSameNode_RequiresReview()
        {
            var mesh = outfit.transform.Find("Sleeve").GetComponent<SkinnedMeshRenderer>().sharedMesh;
            var other = Object.Instantiate(mesh);
            AssetDatabase.CreateAsset(other,folder+"/OtherMesh.asset");
            Edit(g => {
                var pad = new GameObject("Pad"); pad.transform.SetParent(g.transform,false);
                pad.AddComponent<MeshFilter>().sharedMesh = mesh; pad.AddComponent<MeshRenderer>().sharedMaterial = shared;
            });
            Ready(); AuthorPatches.Save(p,T,"Pad",PatchKind.Position,"","0.01,0,0"); Ready();
            var previous = Bytes(AuthorService.Output(p,T));
            Edit(g => g.transform.Find("Pad").GetComponent<MeshFilter>().sharedMesh = other);
            Assert.That(Build().state, Is.EqualTo(BuildState.NeedsReview));
            Assert.That(Bytes(AuthorService.Output(p,T)), Is.EqualTo(previous));
            Assert.That(AuthorService.Output(p,T).transform.Find("Pad").GetComponent<MeshFilter>().sharedMesh, Is.EqualTo(mesh));
        }
        [Test] public void LegacyColor_UnknownOriginDoesNotAdoptCurrentMaterial()
        {
            Ready(); SaveTint();
            var saved = T.patches.entries.Single();
            T.patches.entries[0] = new PropertyPatch { path=saved.path, kind=saved.kind, field=saved.field,
                identity=saved.identity, structure=saved.structure, oldValue=saved.oldValue, authorValue=saved.authorValue };
            AuthorAssets.Save(p);
            var frozen = Bytes(AuthorService.Output(p,T));
            var replacement = SecondMaterial();
            Edit(g => g.transform.Find("Sleeve").GetComponent<Renderer>().sharedMaterial=replacement);
            AuthorPatches.Save(p,T,"Sleeve",PatchKind.MaterialColor,"0:_Color",TintValue);
            Assert.That(Build().state, Is.EqualTo(BuildState.NeedsReview));
            Assert.That(T.patches.entries.Single().authorValue, Is.EqualTo(TintValue));
            Assert.That(Bytes(AuthorService.Output(p,T)), Is.EqualTo(frozen));
        }
        [Test] public void ExplicitRebind_PreservesLegacyAuthorValue()
        {
            Ready(); SaveTint();
            var original=T.patches.entries.Single();
            original.sourceMaterialId=null;
            original.colorProperty=null;
            AuthorAssets.Save(p);
            Assert.That(Build().state,Is.EqualTo(BuildState.NeedsReview));
            var stale=AuthorService.Conflicts(T).Single();
            var second=SecondMaterial();
            Edit(g=>g.transform.Find("Sleeve").GetComponent<Renderer>().sharedMaterial=second);
            Assert.Throws<InvalidOperationException>(()=>AuthorService.Rebind(p,T,stale));
            Assert.That(Build().state,Is.EqualTo(BuildState.NeedsReview));
            var current=AuthorService.Conflicts(T).Single();
            Assert.That(current.CanRebind,Is.True);
            AuthorService.Rebind(p,T,current);
            Ready();
            var rebound=T.patches.entries.Single();
            Assert.That(rebound.authorValue,Is.EqualTo(TintValue));
            Assert.That(rebound.sourceMaterialId,Is.EqualTo(AuthorAssets.ObjectId(second)));
            Assert.That(second.color,Is.EqualTo(Color.white));
            var output=AuthorService.Output(p,T).transform.Find("Sleeve").GetComponent<Renderer>().sharedMaterial;
            Assert.That(output.color.r,Is.EqualTo(.25f).Within(AuthorPatches.Tolerance));
        }
        [Test] public void MaterialColor_UnrelatedSourceFieldPropagatesToOwnedMaterial()
        {
            Ready(); SaveTint();
            var sourceKey=AuthorAssets.SourceKey(p,T);
            var correction=T.patches.entries.Single();
            Assert.That(correction.sourceMaterialId,Is.EqualTo(Id(shared)));
            Assert.That(correction.colorProperty,Does.Contain("_Color").And.Contain("Color"));
            shared.SetFloat("_Glossiness",.625f);
            EditorUtility.SetDirty(shared);AssetDatabase.SaveAssetIfDirty(shared);
            Assert.That(AuthorAssets.SourceKey(p,T),Is.Not.EqualTo(sourceKey));
            Ready();
            var result=AuthorService.Output(p,T).transform.Find("Sleeve").GetComponent<Renderer>().sharedMaterial;
            Assert.That(result,Is.Not.EqualTo(shared));
            Assert.That(result.GetFloat("_Glossiness"),Is.EqualTo(.625f));
            Assert.That(result.color.b,Is.EqualTo(.75f).Within(AuthorPatches.Tolerance));
            Assert.That(shared.color,Is.EqualTo(Color.white));
        }
        [Test] public void MaterialColor_SameMaterialDifferentShader_RequiresReview()
        {
            Ready(); SaveTint();var last=Bytes(AuthorService.Output(p,T));
            var replacement=Shader.Find("Standard (Specular setup)");
            Assert.That(replacement,Is.Not.Null);
            shared.shader=replacement;
            EditorUtility.SetDirty(shared);AssetDatabase.SaveAssetIfDirty(shared);
            Assert.That(Build().state,Is.EqualTo(BuildState.NeedsReview));
            Assert.That(Bytes(AuthorService.Output(p,T)),Is.EqualTo(last));
        }
        [Test] public void OldMeshFilterHash_DoesNotCertifyMeshPresentToday()
        {
            var mesh=outfit.transform.Find("Sleeve").GetComponent<SkinnedMeshRenderer>().sharedMesh;
            Edit(g=>{
                var pad=new GameObject("Pad");pad.transform.SetParent(g.transform,false);
                pad.AddComponent<MeshFilter>().sharedMesh=mesh;pad.AddComponent<MeshRenderer>().sharedMaterial=shared;
            });
            Ready(); AuthorPatches.Save(p,T,"Pad",PatchKind.Position,"","0.01,0,0"); Ready();
            var last=Bytes(AuthorService.Output(p,T));
            var node=outfit.transform.Find("Pad");
            T.patches.entries.Single().structure=AuthorAssets.Hash(string.Join(",",node.GetComponents<Component>().Select(c=>c.GetType().FullName))+"|");
            AuthorAssets.Save(p);
            Assert.That(Build().state,Is.EqualTo(BuildState.NeedsReview));
            Assert.That(T.patches.entries.Single().authorValue,Is.EqualTo("0.01,0,0"));
            Assert.That(Bytes(AuthorService.Output(p,T)),Is.EqualTo(last));
        }
        [Test] public void DuplicatePath_CannotRebindOrReplay()
        {
            Ready();Patch();Ready();var last=Bytes(AuthorService.Output(p,T));
            Edit(g=>{var duplicate=new GameObject("Sleeve");duplicate.transform.SetParent(g.transform,false);});
            Assert.That(Build().state,Is.EqualTo(BuildState.NeedsReview));
            var conflict=AuthorService.Conflicts(T).Single();
            Assert.That(conflict.CanRebind,Is.False);
            Assert.Throws<InvalidOperationException>(()=>AuthorService.Rebind(p,T,conflict));
            Assert.That(Bytes(AuthorService.Output(p,T)),Is.EqualTo(last));
        }
        [Test] public void MaterialSlot_StillComparesTheSourceMaterialIdentity()
        {
            Ready();var second=SecondMaterial();
            AuthorPatches.Save(p,T,"Sleeve",PatchKind.MaterialSlot,"0",Id(second));Ready();
            Assert.That(T.patches.entries.Single().oldValue,Is.EqualTo(Id(shared)));
            Edit(g=>g.transform.Find("Sleeve").GetComponent<Renderer>().sharedMaterial=second);
            Ready();Assert.That(T.patches.entries,Is.Empty);
        }
        [Test] public void MaterialColor_NewMaterialAlreadyAtAuthorColor_StillRequiresReview()
        {
            Ready(); SaveTint();
            var old=Bytes(AuthorService.Output(p,T));
            var other=SecondMaterial();
            other.color=new Color(.25f,.5f,.75f,1f);
            EditorUtility.SetDirty(other);AssetDatabase.SaveAssetIfDirty(other);
            Edit(g=>g.transform.Find("Sleeve").GetComponent<Renderer>().sharedMaterial=other);
            Assert.That(Build().state,Is.EqualTo(BuildState.NeedsReview));
            Assert.That(T.patches.entries.Single().authorValue,Is.EqualTo(TintValue));
            Assert.That(Bytes(AuthorService.Output(p,T)),Is.EqualTo(old));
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
        [Test] public void CancelByIdStopsPersistedWaitAndLeavesOtherTargetsAndOutfit()
        {
            Ready();
            Patch();
            var saved=Bytes(AuthorService.Output(p,T));
            var id=AuthorAssets.Id();
            var second=folder+"/OtherBody.prefab";
            Assert.That(AssetDatabase.CopyAsset(AuthorAssets.AssetPath(body),second),Is.True);
            var other=AuthorService.AddTarget(p,AssetDatabase.LoadAssetAtPath<GameObject>(second));
            other.waitingJob=AuthorAssets.Id();
            T.waitingJob=id;T.waitingFor="previous-input";T.waitingSinceUtc=10;
            T.waitingReviewStartedUtc=11;T.waitingCheckMs=12;
            AuthorAssets.Save(p);

            Assert.That(AuthorService.Job(id),Is.Null);
            Assert.Throws<InvalidOperationException>(()=>AuthorService.StopWaitingForConversion(p,T,other.waitingJob));
            var path=AssetDatabase.GetAssetPath(p);
            var cancel="{\"op\":\"cancel\",\"project\":\""+path+"\",\"target\":\""+T.id+"\",\"job\":\""+id+"\"}";
            Assert.That(AuthorApi.Invoke(cancel),Does.Contain("Cancelled"));
            Assert.That(AuthorService.Job(id).state,Is.EqualTo(BuildState.Cancelled));
            Assert.That(T.waitingJob,Is.Empty);
            Assert.That(T.waitingFor,Is.Empty);
            Assert.That(T.waitingSinceUtc,Is.Zero);
            Assert.That(T.waitingReviewStartedUtc,Is.Zero);
            Assert.That(T.waitingCheckMs,Is.Zero);
            Assert.That(other.waitingJob,Is.Not.Empty);
            Assert.That(File.ReadAllText(path),Does.Not.Contain(id));
            Assert.That(Bytes(AuthorService.Output(p,T)),Is.EqualTo(saved));
            Assert.That(T.patches.entries.Single().authorValue,Is.EqualTo("0.01,0,0"));
            Assert.Throws<InvalidOperationException>(()=>AuthorService.AcceptManualOutput(p,T,id,outfit));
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
        static void SetObjectTarget(GameObject owner, string path, GameObject target)
        {
            var toggle=owner.AddComponent(AuthorBridge.Ma("ModularAvatarObjectToggle"));
            using(var data=new SerializedObject(toggle))
            {
                var entries=data.FindProperty("m_objects");entries.arraySize=1;
                var item=entries.GetArrayElementAtIndex(0);
                var reference=item.FindPropertyRelative("Object");
                reference.FindPropertyRelative("referencePath").stringValue=path;
                reference.FindPropertyRelative("targetObject").objectReferenceValue=target;
                item.FindPropertyRelative("Active").boolValue=false;
                data.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ObjectToggleSurvivesOutfitRenameAndPrefabReload(bool pointsAtSource)
        {
            var instance=PrefabUtility.LoadPrefabContents(AssetDatabase.GetAssetPath(outfit));
            GameObject converted;
            try
            {
                SetObjectTarget(instance,pointsAtSource?"FormerClothingRoot/Sleeve":"Converted/Sleeve",
                    pointsAtSource?outfit.transform.Find("Sleeve").gameObject:null);
                converted=PrefabUtility.SaveAsPrefabAsset(instance,folder+"/Converted.prefab");
            }
            finally{PrefabUtility.UnloadPrefabContents(instance);}
            var oldStamp=AuthorAssets.Dep(converted);
            var resultPath=folder+"/Result.prefab";
            var checks=AuthorBridge.MakeBaseline(p,T,converted,resultPath);
            Assert.That(checks.Issues,Is.Empty);
            var result=PrefabUtility.LoadPrefabContents(resultPath);
            try
            {
                var toggle=result.GetComponent(AuthorBridge.Ma("ModularAvatarObjectToggle"));
                using(var data=new SerializedObject(toggle))
                {
                    var item=data.FindProperty("m_objects").GetArrayElementAtIndex(0);
                    var reference=item.FindPropertyRelative("Object");
                    Assert.That(reference.FindPropertyRelative("referencePath").stringValue,Is.EqualTo("Outfit/Sleeve"));
                    Assert.That(reference.FindPropertyRelative("targetObject").objectReferenceValue,
                        Is.EqualTo(result.transform.Find("Sleeve").gameObject));
                    Assert.That(item.FindPropertyRelative("Active").boolValue,Is.False);
                }
            }
            finally{PrefabUtility.UnloadPrefabContents(result);}
            Assert.That(AuthorAssets.Dep(converted),Is.EqualTo(oldStamp));
        }

        [Test] public void AmbiguousObjectToggleBlocksCommitAndDiscardReleasesTheTarget()
        {
            Ready();
            var original=AuthorAssets.Dep(AuthorService.Output(p,T));
            var src=AssetDatabase.GetAssetPath(outfit);
            var edit=PrefabUtility.LoadPrefabContents(src);
            try
            {
                new GameObject("Sleeve").transform.SetParent(edit.transform,false);
                SetObjectTarget(edit,edit.name+"/Sleeve",null);
                PrefabUtility.SaveAsPrefabAsset(edit,src);
            }
            finally{PrefabUtility.UnloadPrefabContents(edit);}
            var job=AuthorUpdateReview.Prepare(p,T);
            for(int i=0;i<5&&job.progress<1;i++)AuthorService.Tick();
            Assert.That(job.state,Is.EqualTo(BuildState.NeedsReview),job.issue);
            var review=AuthorUpdateReview.Get(p,T);
            Assert.That(review.rows.Any(r=>r.field=="MA 对象开关"&&r.reason.Contains("同名")));
            Assert.That(review.canCommit,Is.False);
            Assert.Throws<InvalidOperationException>(()=>AuthorUpdateReview.Commit(p,T));
            AuthorUpdateReview.Discard(p,T);
            Assert.DoesNotThrow(()=>AuthorService.RequireEditable(p,T));
            Assert.That(AuthorAssets.Dep(AuthorService.Output(p,T)),Is.EqualTo(original));
        }

        [Test] public void BodyTargetAndMissingExternalPathAreNeverReboundByLeafName()
        {
            var avatar=new GameObject("Body");
            var outside=new GameObject("Sleeve");outside.transform.SetParent(avatar.transform,false);
            var clothing=new GameObject("Converted");clothing.transform.SetParent(avatar.transform,false);
            var local=new GameObject("Sleeve");local.transform.SetParent(clothing.transform,false);
            try
            {
                SetObjectTarget(clothing,"Sleeve",null);
                SetObjectTarget(local,"LostExternal/Sleeve",null);
                var checks=AuthorObjectToggleBindings.Prepare(clothing,outfit);
                Assert.That(checks.Issues.Count,Is.EqualTo(1));
                Assert.That(checks.Issues[0].before,Is.EqualTo("LostExternal/Sleeve"));
                Assert.That(checks.BlocksCommit,Is.False);
                foreach(var owner in new[]{clothing,local})
                    using(var data=new SerializedObject(owner.GetComponent(AuthorBridge.Ma("ModularAvatarObjectToggle"))))
                    {
                        var item=data.FindProperty("m_objects").GetArrayElementAtIndex(0).FindPropertyRelative("Object");
                        Assert.That(item.FindPropertyRelative("targetObject").objectReferenceValue,Is.Null);
                        Assert.That(item.FindPropertyRelative("referencePath").stringValue,
                            Is.EqualTo(owner==clothing?"Sleeve":"LostExternal/Sleeve"));
                    }
            }
            finally{Object.DestroyImmediate(avatar);}
        }

        [Test] public void OutfitOffTargetsAlsoCoverHiddenVariantsWithoutActivatingThem()
        {
            var path=AssetDatabase.GetAssetPath(outfit);
            var edit=PrefabUtility.LoadPrefabContents(path);
            try
            {
                var alt=Object.Instantiate(edit.transform.Find("Sleeve").gameObject,edit.transform);
                alt.name="Alternate Sleeve";
                alt.SetActive(false);
                PrefabUtility.SaveAsPrefabAsset(edit,path);
            }
            finally{PrefabUtility.UnloadPrefabContents(edit);}
            p.managedToggle=true;
            Ready();
            var output=AuthorService.Output(p,T);
            var toggle=output.transform.Find(AuthorBridge.MenuNode)
                .GetComponent(AuthorBridge.Ma("ModularAvatarObjectToggle"));
            Assert.That((bool)toggle.GetType().GetProperty("Inverted").GetValue(toggle),Is.True);
            using(var data=new SerializedObject(toggle))
            {
                var entries=data.FindProperty("m_objects");
                var targets=Enumerable.Range(0,entries.arraySize).Select(i=>{
                    var item=entries.GetArrayElementAtIndex(i);
                    Assert.That(item.FindPropertyRelative("Active").boolValue,Is.False);
                    return item.FindPropertyRelative("Object").FindPropertyRelative("targetObject").objectReferenceValue;
                }).ToArray();
                CollectionAssert.AreEquivalent(new[]{output.transform.Find("Sleeve").gameObject,
                    output.transform.Find("Alternate Sleeve").gameObject},targets);
            }
            Assert.That(output.transform.Find("Alternate Sleeve").gameObject.activeSelf,Is.False);
            Assert.That(output.transform.Find("Sleeve").gameObject.activeSelf,Is.True);
        }

        [Test] public void ConvertedShapeSyncNoticeCountsMissingLinksWithoutChangingTheOutfit()
        {
            GameObject Example(int count)
            {
                var part=new GameObject("Boot");
                part.AddComponent<SkinnedMeshRenderer>();
                var sync=part.AddComponent(AuthorBridge.Ma("ModularAvatarBlendshapeSync"));
                using(var data=new SerializedObject(sync))
                {
                    var entries=data.FindProperty("Bindings");
                    entries.arraySize=count;
                    for(int i=0;i<count;i++)entries.GetArrayElementAtIndex(i).FindPropertyRelative("Blendshape").stringValue="Heel";
                    data.ApplyModifiedPropertiesWithoutUndo();
                }
                return part;
            }
            var source=Example(2);
            var converted=Example(1);
            try
            {
                var notice=AuthorBridge.ShapeSyncNotice(source,converted);
                Assert.That(notice,Does.Contain("有 1 条").And.Contain("Boot / Heel"));
                Assert.That(AuthorBridge.ShapeSyncNotice(converted,source),Is.Empty);
                Assert.That(AuthorBridge.ShapeSyncNotice(source,source),Is.Empty);
            }
            finally{Object.DestroyImmediate(converted);Object.DestroyImmediate(source);}
        }

        [Test] public void MatchingProfilesUsesModelAndDirectionAndReportsAmbiguousCandidates()
        {
            File.WriteAllText(folder+"/template.json","{\"name\":\"Template\"}");
            File.WriteAllText(folder+"/model.json","{\"name\":\"Trial\",\"defaultFBXPath\":\"Assets/Rig/Actual.fbx\"}");
            TextAsset Config(string file,string from,string to)
            {
                var path=folder+"/"+file+".json";
                File.WriteAllText(path,"{\"clothingAvatarDataPath\":\""+from+".json\",\"baseAvatarDataPath\":\""+to+".json\"}");
                AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceSynchronousImport);
                return AssetDatabase.LoadAssetAtPath<TextAsset>(path);
            }
            var forward=Config("config_in","template","model");
            var reverse=Config("config_out","model","template");
            var profiles=new[]{forward,reverse};
            var match=AuthorBridge.FindInstalledProfile("Assets/RIG/actual.fbx",false,profiles);
            Assert.That(match.profile,Is.EqualTo(forward));
            Assert.That(match.name,Is.EqualTo("Trial"));
            Assert.That(AuthorBridge.FindInstalledProfile("Assets/Rig/Actual.fbx",true,profiles).profile,Is.EqualTo(reverse));
            Assert.Throws<InvalidOperationException>(()=>AuthorBridge.FindInstalledProfile("Assets/Other/Actual.fbx",false,profiles));
            var another=Config("config_alternative","template","model");
            var issue=Assert.Throws<InvalidOperationException>(()=>AuthorBridge.FindInstalledProfile("Assets/Rig/Actual.fbx",false,new[]{forward,another}));
            StringAssert.Contains("config_in.json",issue.Message);
            StringAssert.Contains("config_alternative.json",issue.Message);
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
