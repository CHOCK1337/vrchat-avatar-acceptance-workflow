using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorVisualTests
    {
        string folder;
        AuthorProject project;
        AuthorTarget Target=>project.targets[0];
        Material fabric;
        GameObject source;
        [SetUp] public void Setup()
        {
            var descriptor=AuthorBridge.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor");
            if(descriptor==null||AuthorBridge.MergeType==null)Assert.Ignore("需要 MA 与 VRChat SDK。");
            folder="Assets/AWAuthorVisualTest-"+Guid.NewGuid().ToString("N");
            AuthorAssets.Folder(folder);
            var bodyObject=new GameObject("Body");GameObject body;
            try{bodyObject.AddComponent<Animator>();bodyObject.AddComponent(descriptor);body=PrefabUtility.SaveAsPrefabAsset(bodyObject,folder+"/Body.prefab");}
            finally{Object.DestroyImmediate(bodyObject);}
            var mesh=new Mesh {vertices=new[]{Vector3.zero,Vector3.right,Vector3.up},triangles=new[]{0,1,2}};
            AssetDatabase.CreateAsset(mesh,folder+"/Mesh.asset");fabric=new Material(Shader.Find("Standard"));AssetDatabase.CreateAsset(fabric,folder+"/Fabric.mat");
            var g=new GameObject("Outfit");
            try{
                g.AddComponent(AuthorBridge.MergeType);var cuff=new GameObject("Cuff");cuff.transform.SetParent(g.transform,false);
                cuff.AddComponent<MeshFilter>().sharedMesh=mesh;cuff.AddComponent<MeshRenderer>().sharedMaterial=fabric;
                source=PrefabUtility.SaveAsPrefabAsset(g,folder+"/Source.prefab");
            }finally{Object.DestroyImmediate(g);}
            project=AuthorService.Create("Garment",source,body);project.managedToggle=true;
            Finish(AuthorService.StartBuild(project,Target));
        }
        [TearDown] public void TearDown()
        {
            if(project){
                var directory=AuthorVisualWindow.DraftDirectory(project,Target);
                if(Directory.Exists(directory))
                {
                    foreach(var path in Directory.GetFiles(directory))File.Delete(path);
                    Directory.Delete(directory);
                }
                var generated=AuthorAssets.Root+"/Generated/"+project.productId;
                if(AssetDatabase.IsValidFolder(generated))AssetDatabase.DeleteAsset(generated);
                AssetDatabase.DeleteAsset(AuthorAssets.ProjectDir(project));
            }
            if(!string.IsNullOrEmpty(folder)&&AssetDatabase.IsValidFolder(folder))AssetDatabase.DeleteAsset(folder);
        }
        static void Finish(BuildJob job)
        {
            for(int i=0;i<8&&job.progress<1;i++)AuthorService.Tick();
            Assert.That(job.Good,Is.True,job.issue);
        }
        [Test] public void EditingTheSameCuffTwice_SavesItsFinalValueAndOnlyExplicitFields()
        {
            AuthorPatches.Save(project,Target,"Cuff",PatchKind.Position,"","0.006,0,0");
            Finish(AuthorService.StartBuild(project,Target));
            var sourceBefore=File.ReadAllBytes(AssetDatabase.GetAssetPath(source));
            var fabricBefore=File.ReadAllBytes(AssetDatabase.GetAssetPath(fabric));
            var previous=File.ReadAllBytes(AuthorAssets.Final(project,Target));
            using(var draft=new AuthorVisualSession(project,Target)){
                draft.Set("Cuff",PatchKind.Position,"","0.008,0,0");
                draft.Set("Cuff",PatchKind.MaterialColor,"0:_Color","0.25,0.5,0.75,1");
                draft.Set(AuthorBridge.MenuNode,PatchKind.MenuLabel,"","Salt Jacket");
                Assert.That(draft.ChangeCount,Is.EqualTo(3));
                Assert.That(File.ReadAllBytes(AuthorAssets.Final(project,Target)),Is.EqualTo(previous));
                Finish(draft.Save());
            }
            using(var reopened=new AuthorVisualSession(project,Target)){
                Assert.That(reopened.Node("Cuff").localPosition.x,Is.EqualTo(.008f).Within(1e-5));
                Assert.That(reopened.Node("Cuff").GetComponent<Renderer>().sharedMaterial.GetColor("_Color").g,Is.EqualTo(.5f).Within(1e-5));
                Assert.That(reopened.Read(AuthorBridge.MenuNode,PatchKind.MenuLabel,""),Is.EqualTo("Salt Jacket"));
                Assert.That(reopened.ChangeCount,Is.Zero);
            }
            var entries=Target.patches.entries;
            Assert.That(entries.Count,Is.EqualTo(3));
            Assert.That(entries.Single(p=>p.kind==PatchKind.MaterialColor).sourceMaterialId,Is.EqualTo(AuthorAssets.ObjectId(fabric)));
            Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(source)),Is.EqualTo(sourceBefore));
            Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(fabric)),Is.EqualTo(fabricBefore));
        }
        [Test] public void AnotherProjectAndSavedPreviewKeepTheEditableDraft()
        {
            var before=File.ReadAllBytes(AuthorAssets.Final(project,Target));
            var other=AuthorService.Create("Other garment",source,Target.body);
            AuthorVisualWindow editing=null,another=null,saved=null;
            try
            {
                var otherTarget=other.targets.Single();
                Finish(AuthorService.StartBuild(other,otherTarget));
                editing=AuthorVisualWindow.Open(project,Target.id);
                editing.SelectPart("Cuff");
                editing.SetPosition(Vector3.right*.02f);

                another=AuthorVisualWindow.Open(other,otherTarget.id);
                Assert.That(another,Is.Not.SameAs(editing));
                Assert.That(another.PendingCount,Is.Zero);
                saved=AuthorVisualWindow.OpenSaved(project,Target.id);
                Assert.That(saved,Is.Not.SameAs(editing));
                saved.SelectPart("Cuff");
                Assert.That(saved.PositionValue,Is.EqualTo(Vector3.zero));
                Assert.Throws<InvalidOperationException>(()=>saved.SetPosition(Vector3.right));
                Assert.That(AuthorVisualWindow.Open(project,Target.id),Is.SameAs(editing));
                Assert.That(AuthorVisualWindow.OpenSaved(project,Target.id),Is.SameAs(saved));
                Assert.That(editing.PendingCount,Is.EqualTo(1));
                Assert.That(editing.PositionValue.x,Is.EqualTo(.02f).Within(1e-5));
                CollectionAssert.AreEqual(before,File.ReadAllBytes(AuthorAssets.Final(project,Target)));
                Assert.That(Target.patches.entries,Is.Empty);
            }
            finally
            {
                if(saved)saved.Close();
                if(another)another.Close();
                if(editing)editing.Close();
                var generated=AuthorAssets.Root+"/Generated/"+other.productId;
                if(AssetDatabase.IsValidFolder(generated))AssetDatabase.DeleteAsset(generated);
                AssetDatabase.DeleteAsset(AuthorAssets.ProjectDir(other));
            }
        }
        [Test] public void ClosingRecoversExplicitEditsAndCancellingClearsThem()
        {
            var directory=AuthorVisualWindow.DraftDirectory(project,Target);
            AuthorVisualWindow window=null;
            try
            {
                window=AuthorVisualWindow.Open(project,Target.id);
                window.SelectPart("Cuff");
                window.SetPosition(Vector3.right*.025f);
                window.Close();
                var path=Directory.GetFiles(directory,"*.json").Single();
                var bytes=File.ReadAllBytes(path);
                window=AuthorVisualWindow.Open(project,Target.id);
                window.SelectPart("Cuff");
                Assert.That(window.PendingCount,Is.EqualTo(1));
                Assert.That(window.PositionValue.x,Is.EqualTo(.025f).Within(1e-5));
                if(Application.platform==RuntimePlatform.WindowsEditor)
                {
                    using(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                    {
                        window.CancelDraft();
                        Assert.That(window.PendingCount,Is.EqualTo(1));
                        CollectionAssert.AreEqual(bytes,File.ReadAllBytes(path));
                    }
                }
                window.CancelDraft();
                Assert.That(window.PendingCount,Is.Zero);
                Assert.That(File.Exists(path),Is.False);
                Assert.That(Target.patches.entries,Is.Empty);
            }
            finally{if(window)window.Close();}
        }

        [Test] public void ANewPublishedRevisionKeepsItsDraftSeparate()
        {
            var directory=AuthorVisualWindow.DraftDirectory(project,Target);
            AuthorVisualWindow window=null;
            try
            {
                window=AuthorVisualWindow.Open(project,Target.id);
                window.SelectPart("Cuff");
                window.SetPosition(Vector3.right*.025f);
                window.Close();
                var old=Directory.GetFiles(directory,"*.json").Single();
                var bytes=File.ReadAllBytes(old);

                project.productName="Garment v2";AuthorAssets.Save(project);
                Finish(AuthorService.StartBuild(project,Target));
                window=AuthorVisualWindow.Open(project,Target.id);
                window.SelectPart("Cuff");
                Assert.That(window.PendingCount,Is.Zero);
                Assert.That(window.PositionValue,Is.EqualTo(Vector3.zero));
                window.SetPosition(Vector3.right*.04f);
                window.Close();
                Assert.That(Directory.GetFiles(directory,"*.json").Length,Is.EqualTo(2));
                CollectionAssert.AreEqual(bytes,File.ReadAllBytes(old));
                window=AuthorVisualWindow.Open(project,Target.id);
                window.SelectPart("Cuff");
                Assert.That(window.PositionValue.x,Is.EqualTo(.04f).Within(1e-5));
            }
            finally{if(window)window.Close();}
        }

        static PropertyPatch RetainedAdjustment(AuthorVisualWindow window)
        {
            var retained=(IEnumerable)typeof(AuthorVisualWindow)
                .GetField("retainedDrafts",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(window);
            var record=retained.Cast<object>().Single();
            return ((PropertyPatch[])record.GetType().GetField("values").GetValue(record)).Single();
        }

        [Test] public void ReviewingArchivedColorRequiresConfirmationAndBindsToTheCurrentMaterial()
        {
            var window=AuthorVisualWindow.Open(project,Target.id);
            try
            {
                window.SelectPart("Cuff");
                window.SetColor(new Color(.25f,.5f,.75f));
                window.Close();
                var archive=Directory.GetFiles(AuthorVisualWindow.DraftDirectory(project,Target),"*.json").Single();
                var archivedBytes=File.ReadAllBytes(archive);

                var replacement=new Material(fabric);
                AssetDatabase.CreateAsset(replacement,folder+"/Replacement.mat");
                using(var edit=new PrefabUtility.EditPrefabContentsScope(AssetDatabase.GetAssetPath(source)))
                    edit.prefabContentsRoot.transform.Find("Cuff").GetComponent<Renderer>().sharedMaterial=replacement;
                Finish(AuthorService.StartBuild(project,Target));

                var before=File.ReadAllBytes(AuthorAssets.Final(project,Target));
                window=AuthorVisualWindow.Open(project,Target.id);
                var value=RetainedAdjustment(window);
                window.LocateRetainedAdjustment(value);
                Assert.That(window.PartPath,Is.EqualTo("Cuff"));
                Assert.That(window.ColorValue,Is.EqualTo(fabric.GetColor("_Color")));
                Assert.That(window.PendingCount,Is.Zero);
                window.SelectPart("");
                Assert.Throws<InvalidOperationException>(()=>window.ApplyRetainedAdjustment());
                Assert.That(window.PendingCount,Is.Zero);

                window.LocateRetainedAdjustment(value);
                window.ApplyRetainedAdjustment();
                Assert.That(window.PendingCount,Is.EqualTo(1));
                Assert.That(window.ColorValue.g,Is.EqualTo(.5f));
                Assert.That(Target.patches.entries,Is.Empty);
                CollectionAssert.AreEqual(before,File.ReadAllBytes(AuthorAssets.Final(project,Target)));

                Finish(window.SaveDraft());
                Assert.That(Target.patches.entries.Single().sourceMaterialId,Is.EqualTo(AuthorAssets.ObjectId(replacement)));
                window.Close();
                window=AuthorVisualWindow.Open(project,Target.id);
                window.SelectPart("Cuff");
                window.SetColor(Color.white);
                value=RetainedAdjustment(window);
                window.LocateRetainedAdjustment(value);
                window.ApplyRetainedAdjustment();
                var notice=typeof(AuthorVisualWindow).GetField("notice",BindingFlags.Instance|BindingFlags.NonPublic);
                Assert.That(window.PendingCount,Is.Zero);
                StringAssert.Contains("已保存在衣装中",(string)notice.GetValue(window));

                window.UndoDraft();
                Assert.That(window.ColorValue,Is.EqualTo(Color.white));
                window.SetPosition(Vector3.right*.02f);
                window.LocateRetainedAdjustment(value);
                window.ApplyRetainedAdjustment();
                Assert.That(window.PendingCount,Is.EqualTo(1));
                StringAssert.Contains("1 项待保存",(string)notice.GetValue(window));
                window.CancelDraft();
                CollectionAssert.AreEqual(archivedBytes,File.ReadAllBytes(archive));
            }
            finally{if(window)window.Close();}
        }

        [Test] public void AnArchivedPartIsNotGuessedFromTwoMatchingNames()
        {
            var window=AuthorVisualWindow.Open(project,Target.id);
            try
            {
                window.SelectPart("Cuff");
                window.SetPosition(Vector3.right*.025f);
                window.Close();
                var archive=Directory.GetFiles(AuthorVisualWindow.DraftDirectory(project,Target),"*.json").Single();
                var archivedBytes=File.ReadAllBytes(archive);

                using(var edit=new PrefabUtility.EditPrefabContentsScope(AssetDatabase.GetAssetPath(source)))
                {
                    var root=edit.prefabContentsRoot.transform;
                    var left=new GameObject("Left").transform;
                    var right=new GameObject("Right").transform;
                    left.SetParent(root,false);
                    right.SetParent(root,false);
                    root.Find("Cuff").SetParent(left,false);
                    new GameObject("Cuff").transform.SetParent(right,false);
                }
                Finish(AuthorService.StartBuild(project,Target));
                window=AuthorVisualWindow.Open(project,Target.id);
                window.SelectPart("Left/Cuff");
                window.SelectPart("Right/Cuff");
                var value=RetainedAdjustment(window);
                var error=Assert.Throws<InvalidOperationException>(()=>window.LocateRetainedAdjustment(value));
                StringAssert.Contains("路径不唯一",error.Message);
                Assert.Throws<InvalidOperationException>(()=>window.ApplyRetainedAdjustment());
                Assert.That(window.PendingCount,Is.Zero);
                CollectionAssert.AreEqual(archivedBytes,File.ReadAllBytes(archive));
            }
            finally{if(window)window.Close();}
        }

        [Test] public void UndoAndCancel_RestoreWorkingCopyWithoutSaving()
        {
            var old=File.ReadAllBytes(AuthorAssets.Final(project,Target));
            using(var draft=new AuthorVisualSession(project,Target)){
                draft.Set("Cuff",PatchKind.Position,"","0.02,0,0");
                draft.Set("Cuff",PatchKind.MaterialColor,"0:_Color","0.25,0.5,0.75,1");
                draft.Undo();Assert.That(draft.ChangeCount,Is.EqualTo(1));
                Assert.That(draft.Read("Cuff",PatchKind.MaterialColor,"0:_Color"),Is.EqualTo("1,1,1,1"));
                draft.Cancel();Assert.That(draft.ChangeCount,Is.Zero);
                Assert.That(draft.CanUndo,Is.False);
                Assert.That(draft.Node("Cuff").localPosition,Is.EqualTo(Vector3.zero));
            }
            Assert.That(Target.patches.entries,Is.Empty);
            Assert.That(File.ReadAllBytes(AuthorAssets.Final(project,Target)),Is.EqualTo(old));
        }
        [Test] public void SelectingAnotherPart_FramesItsVisibleMeshEvenWithAnOffsetPivot()
        {
            using(var draft=new AuthorVisualSession(project,Target)){
                var viewport=new Rect(220,15,540,650);
                var canvas=new AuthorVisualCanvas(draft);canvas.UpdateCamera(viewport);
                canvas.Select(draft.Outfit.transform,0);
                var cuff=draft.Node("Cuff");
                var mesh=Object.Instantiate(cuff.GetComponent<MeshFilter>().sharedMesh);
                try{
                    mesh.vertices=mesh.vertices.Select(v=>v+Vector3.right*30).ToArray();
                    mesh.RecalculateBounds();cuff.GetComponent<MeshFilter>().sharedMesh=mesh;
                    canvas.Select(cuff,0);
                    Assert.That(Vector2.Distance(canvas.Origin,viewport.center),Is.LessThan(.01f));
                    var cam=draft.Preview.camera;
                    var center=cam.WorldToViewportPoint(cuff.TransformPoint(mesh.bounds.center));
                    var originalPivot=cam.WorldToViewportPoint(cuff.position);
                    Assert.That(center.x,Is.EqualTo(.5f).Within(.01f));
                    Assert.That(center.y,Is.EqualTo(.5f).Within(.01f));
                    Assert.That(Mathf.Abs(originalPivot.x-.5f),Is.GreaterThan(.5f));
                    Assert.That(viewport.Contains(canvas.HandlePoint(0)),Is.True);
                }finally{Object.DestroyImmediate(mesh);}
            }
        }
        [Test] public void InvalidSecondField_DoesNotPersistFirstField()
        {
            var projectPath=AssetDatabase.GetAssetPath(project);
            var previous=File.ReadAllBytes(projectPath);
            using(var draft=new AuthorVisualSession(project,Target)){
                draft.Set("Cuff",PatchKind.Position,"","0.02,0,0");
                draft.Set(AuthorBridge.MenuNode,PatchKind.MenuLabel,""," ");
                Assert.Throws<ArgumentException>(()=>draft.Save());
                Assert.That(draft.ChangeCount,Is.EqualTo(2));
            }
            Assert.That(Target.patches.entries,Is.Empty);
            AssetDatabase.SaveAssetIfDirty(project);
            Assert.That(File.ReadAllBytes(projectPath),Is.EqualTo(previous));
        }
        [Test] public void ChangingInputsDuringAnEdit_RefusesSaveAndRetainsLastGoodPreview()
        {
            var old=File.ReadAllBytes(AuthorAssets.Final(project,Target));
            using(var draft=new AuthorVisualSession(project,Target)){
                draft.Set("Cuff",PatchKind.Position,"","0.02,0,0");
                project.productName="Garment v2";AuthorAssets.Save(project);
                Assert.Throws<InvalidOperationException>(()=>draft.Save());
                Assert.That(draft.ChangeCount,Is.EqualTo(1));
            }
            using(var lastGood=new AuthorVisualSession(project,Target)){
                Assert.That(lastGood.ReadOnly,Is.True);
                Assert.Throws<InvalidOperationException>(()=>lastGood.Set("Cuff",PatchKind.Position,"","0.01,0,0"));
            }
            Assert.That(Target.patches.entries,Is.Empty);
            Assert.That(File.ReadAllBytes(AuthorAssets.Final(project,Target)),Is.EqualTo(old));
        }
    }
}
