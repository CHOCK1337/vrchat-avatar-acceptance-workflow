using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorToeCoverageVariantTests
    {
        [Test]
        public void SockStrengthPreservesAllFootwearPairsInEveryPose()
        {
            var before = new[] { new long[] { 10, 10, 10, 10 }, new long[] { 4, 4, 4, 4 }, new long[] { 3, 3, 3, 3 } };
            var full = new[] { new long[] { 6, 6, 6, 6 }, new long[] { 2, 2, 2, 2 }, new long[] { 5, 5, 5, 5 } };
            var tried = new List<float>();
            var strength = AuthorFootwearReview.PickToeSockStrength(before, full, candidate =>
            {
                tried.Add(candidate);
                if (candidate == .875f) return new[] { full[0], full[1], new long[] { 3, 3, 3, 4 } };
                if (candidate == .75f) return new[] { full[0], new long[] { 5, 3, 3, 3 }, before[2] };
                return new[] { full[0], new long[] { 3, 3, 3, 3 }, before[2] };
            });
            Assert.That(strength, Is.EqualTo(.625f));
            CollectionAssert.AreEqual(new[] { .875f, .75f, .625f }, tried);
            Assert.That(AuthorFootwearReview.PickToeSockStrength(before, before, _ => throw new InvalidOperationException()), Is.EqualTo(1f));
            Assert.That(AuthorFootwearReview.PickToeSockStrength(before, full, _ => full), Is.EqualTo(1f));
        }

        [Test]
        public void ManualMappingUsesTheSelectedSiblingAndComponentSlot()
        {
            var source=new GameObject("Avatar");
            GameObject copy=null;
            try
            {
                for(int i=0;i<2;i++)
                {
                    var child=new GameObject("same");
                    child.transform.SetParent(source.transform,false);
                    child.AddComponent<BoxCollider>();
                    child.AddComponent<BoxCollider>();
                }
                copy=Object.Instantiate(source);
                var selected=source.transform.GetChild(1).GetComponents<BoxCollider>()[1];
                var actual=AuthorToeCoverageVariant.ManualComponent(source.transform,copy.transform,selected,out var location);
                Assert.That(actual,Is.EqualTo(copy.transform.GetChild(1).GetComponents<BoxCollider>()[1]));
                StringAssert.Contains("层级序号 2",location);
                Object.DestroyImmediate(actual);
                Assert.Throws<InvalidOperationException>(()=>AuthorToeCoverageVariant.ManualComponent(source.transform,copy.transform,selected,out _));
            }
            finally { if(copy) Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [Test]
        public void ManualCandidateIsolatesOnlySelectedDuplicateAndSharesPrivateMaterialAcrossSlots()
        {
            var descriptor=AuthorBridge.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor");
            if(descriptor==null) Assert.Ignore("本例需要 VRChat SDK 的角色描述组件。");
            string folder="Assets/AWToeManual-"+Guid.NewGuid().ToString("N");
            AuthorAssets.Folder(folder);
            var avatar=new GameObject("Avatar");
            try
            {
                avatar.AddComponent<Animator>();
                avatar.AddComponent(descriptor);
                var mesh=new Mesh { vertices=new[]{Vector3.zero,Vector3.right,Vector3.forward},triangles=new[]{0,1,2} };
                AssetDatabase.CreateAsset(mesh,folder+"/Source.asset");
                var cloth=new Material(Shader.Find("Standard")) { color=Color.blue };
                var trim=new Material(cloth);
                AssetDatabase.CreateAsset(cloth,folder+"/Cloth.mat");
                AssetDatabase.CreateAsset(trim,folder+"/Trim.mat");
                foreach(string name in new[]{"Layer","Layer","Shoe","Sock"})
                {
                    var go=new GameObject(name);
                    go.transform.SetParent(avatar.transform,false);
                    var part=go.AddComponent<SkinnedMeshRenderer>();
                    part.sharedMesh=mesh;
                    part.sharedMaterials=new[]{cloth,cloth,null,trim};
                }
                var src=PrefabUtility.SaveAsPrefabAsset(avatar,folder+"/Source.prefab");
                var layers=src.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                var chosen=layers.Where(r=>r.name=="Layer").OrderBy(r=>r.transform.GetSiblingIndex()).Last();
                string path=AuthorToeCoverageVariant.ManualCopy(src,layers.Single(r=>r.name=="Shoe"),chosen,
                    new[]{layers.Single(r=>r.name=="Sock")},folder,"手动接手");
                var output=AssetDatabase.LoadAssetAtPath<GameObject>(path);
                var selected=output.transform.GetChild(chosen.transform.GetSiblingIndex()).GetComponent<SkinnedMeshRenderer>();
                var unselected=output.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single(r=>r.name=="Layer" && r!=selected);
                var slots=selected.sharedMaterials;
                Assert.That(selected.sharedMesh,Is.Not.EqualTo(mesh));
                Assert.That(unselected.sharedMesh,Is.EqualTo(mesh));
                Assert.That(unselected.sharedMaterial,Is.EqualTo(cloth));
                Assert.That(AssetDatabase.FindAssets("t:Material",new[]{Path.GetDirectoryName(path).Replace('\\','/')}),Has.Length.EqualTo(2));
                Assert.That(slots[0],Is.Not.EqualTo(cloth));
                Assert.That(slots[0],Is.EqualTo(slots[1]));
                Assert.That(slots[2],Is.Null);
                Assert.That(slots[3],Is.Not.EqualTo(trim));
                Assert.That(slots[3],Is.Not.EqualTo(slots[0]));
                foreach(var other in output.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r=>r!=unselected))
                    Assert.That(other.sharedMaterials,Is.EqualTo(slots));
                slots[0].color=Color.green;
                Assert.That(slots[1].color,Is.EqualTo(Color.green));
                Assert.That(chosen.sharedMaterials[0].color,Is.EqualTo(Color.blue));
                Assert.That(trim.color,Is.EqualTo(Color.blue));
            }
            finally { Object.DestroyImmediate(avatar); AssetDatabase.DeleteAsset(folder); }
        }

        [Test]
        public void OnlyLayersEndingBeforeTheMeasuredToeRegionKeepTheirShape()
        {
            var right = Vector3.right * 2;
            var feet = new[]
            {
                AuthorToeCoverageGeometry.Frame.From(Vector3.zero, Vector3.forward, Vector3.up),
                AuthorToeCoverageGeometry.Frame.From(right, right + Vector3.forward * 2, right + Vector3.up)
            };
            var points = new[] { Vector3.forward * .67f, right + Vector3.forward * 1.65f };
            var sides = new byte[] { 1, 2 };
            Assert.That(AuthorToeCoverageGeometry.StopsBeforeToeRegion(feet, points, sides, 3), Is.True);
            points[1] = right + Vector3.forward * 1.9f;
            Assert.That(AuthorToeCoverageGeometry.StopsBeforeToeRegion(feet, points, sides, 3), Is.False);
            Assert.That(AuthorToeCoverageGeometry.StopsBeforeToeRegion(feet, points, sides, 1), Is.True);
            sides[1] = 0;
            Assert.That(AuthorToeCoverageGeometry.StopsBeforeToeRegion(feet, points, sides, 3), Is.False);
            sides[0] = 0;
            points[1] = right;
            Assert.That(AuthorToeCoverageGeometry.StopsBeforeToeRegion(feet, points, sides, 3), Is.False);
        }

        [Test]
        public void FitAddsExactPrivateDisplacementAndPreservesOriginalFrameAndTopology()
        {
            var source = new Mesh { vertices = new[] {Vector3.zero,Vector3.right,Vector3.up,Vector3.one} };
            source.subMeshCount = 2;
            source.SetTriangles(new[]{0,1,2},0);
            source.SetTriangles(new[]{1,3,2},1);
            var delta = new[]{ Vector3.up, Vector3.zero, Vector3.right, Vector3.zero };
            source.AddBlendShapeFrame("Original", 100f, delta, null, null);
            Mesh copy = null;
            try
            {
                var fit = new[]{Vector3.down*.003f, Vector3.back*.004f, Vector3.left*.001f, Vector3.zero};
                copy = AuthorToeCoverageVariant.FittedCopy(source, fit);
                Assert.That(source.blendShapeCount, Is.EqualTo(1));
                Assert.That(copy.blendShapeCount, Is.EqualTo(2));
                Assert.That(copy.subMeshCount, Is.EqualTo(2));
                Assert.That(copy.GetTriangles(0), Is.EqualTo(source.GetTriangles(0)));
                Assert.That(copy.GetTriangles(1), Is.EqualTo(source.GetTriangles(1)));
                var actual = new Vector3[4];
                copy.GetBlendShapeFrameVertices(0,0,actual,null,null);
                Assert.That(actual,Is.EqualTo(delta));
                copy.GetBlendShapeFrameVertices(1,0,actual,null,null);
                Assert.That(actual, Is.EqualTo(fit));
                Assert.That(copy.vertices, Is.EqualTo(source.vertices));
                Assert.Throws<InvalidOperationException>(()=>AuthorToeCoverageVariant.FittedCopy(copy,fit));
                Assert.Throws<InvalidOperationException>(()=>AuthorToeCoverageVariant.FittedCopy(source,new Vector3[1]));
                Assert.Throws<InvalidOperationException>(()=>AuthorToeCoverageVariant.FittedCopy(source,new Vector3[4]));
                var invalid = (Vector3[])fit.Clone();
                invalid[1].y=float.NaN;
                Assert.Throws<InvalidOperationException>(()=>AuthorToeCoverageVariant.FittedCopy(source,invalid));
            }
            finally { if(copy) Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [Test]
        public void NativeToggleFindsTheMovedShoeOnlyWithOnePersistentMeshOwnerOnBothSides()
        {
            string folder = "Assets/AWToeMoved-" + Guid.NewGuid().ToString("N");
            AuthorAssets.Folder(folder);
            var avatar = new GameObject("Avatar");
            var built = new GameObject("Built Avatar");
            try
            {
                var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
                AssetDatabase.CreateAsset(mesh, folder + "/Shoe.asset");
                SkinnedMeshRenderer Add(Transform root, string label)
                {
                    var node = new GameObject(label);
                    node.transform.SetParent(root, false);
                    var renderer = node.AddComponent<SkinnedMeshRenderer>();
                    renderer.sharedMesh = mesh;
                    return renderer;
                }

                var source = Add(avatar.transform, "Shoe");
                var moved = Add(built.transform, "Boot under built rig");
                Assert.That(AuthorFootwearReview.ResolveBuiltShoe(source, built.transform, "Shoe"), Is.EqualTo(moved));
                var duplicate = Add(built.transform, "Another part");
                Assert.Throws<InvalidOperationException>(() => AuthorFootwearReview.ResolveBuiltShoe(source, built.transform, "Shoe"));
                Object.DestroyImmediate(duplicate.gameObject);
                Add(avatar.transform, "Other shoe using the same mesh");
                Assert.Throws<InvalidOperationException>(() => AuthorFootwearReview.ResolveBuiltShoe(source, built.transform, "Shoe"));
            }
            finally
            {
                Object.DestroyImmediate(built);
                Object.DestroyImmediate(avatar);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void SignedNativeWeightCrossesOnlyVerifiedFramesInOrder()
        {
            var mesh=new Mesh { vertices=new[]{Vector3.one} };
            var frames=new[]{-100f,50f,100f};
            try
            {
                foreach(float weight in frames) mesh.AddBlendShapeFrame("鞋型",weight,new[]{Vector3.up},null,null);
                Assert.That(AuthorToeCoverageVariant.NativeStops(mesh,0,-17,75,frames),Is.EqualTo(new[]{0f,50f,75f}));
                Assert.That(AuthorToeCoverageVariant.NativeStops(mesh,0,75,-17,frames),Is.EqualTo(new[]{50f,0f,-17f}));
                Assert.That(AuthorToeCoverageVariant.NativeStops(mesh,0,0,-50,new[]{-100f}),Is.EqualTo(new[]{-50f}));
                Assert.Throws<InvalidOperationException>(()=>AuthorToeCoverageVariant.NativeStops(mesh,0,17,75,new[]{100f}));
                Assert.Throws<InvalidOperationException>(()=>AuthorToeCoverageVariant.NativeStops(mesh,0,17,120,frames));
                Assert.Throws<InvalidOperationException>(()=>AuthorToeCoverageVariant.NativeStops(mesh,0,17,17,frames));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void NoClosedToeConfirmationKeepsEvenAPreviewFromBeingCreated()
        {
            var error=Assert.Throws<InvalidOperationException>(()=>AuthorToeCoverageVariant.Preview(null,null,null,null,false,0f));
            StringAssert.Contains("开放鞋",error.Message);
        }
    }
}
