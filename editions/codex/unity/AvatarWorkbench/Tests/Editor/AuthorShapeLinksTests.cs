using System;
using System.Collections;
using System.Threading;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorShapeLinksTests
    {
        Scene scene;
        GameObject root;
        Mesh cloth, wall;
        SkinnedMeshRenderer driver, frill, ribbon, unrelated;

        [SetUp]
        public void SetUp()
        {
            if (AuthorBridge.Ma("ModularAvatarBlendshapeSync") == null ||
                AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone") == null)
                Assert.Ignore("本例需要 MA 与 VRChat SDK。");
            scene = EditorSceneManager.NewPreviewScene();
            root = new GameObject("Avatar");
            SceneManager.MoveGameObjectToScene(root, scene);
            root.AddComponent(AuthorBridge.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor"));
            var bone = Child("Ribbon root");
            var tip = new GameObject("Tip");
            tip.transform.SetParent(bone.transform, false);
            tip.transform.localPosition = Vector3.down * .05f;
            bone.AddComponent(AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone"));
            cloth = Surface(new[] { new Vector3(3, -1, 0), new Vector3(5, -1, 0), new Vector3(4, 1, 0) }, "Width");
            wall = Surface(new[] { new Vector3(0, .1f, -1), new Vector3(0, .1f, 1), new Vector3(0, .8f, 0) }, "Local width");
            driver = Part("Shirt", cloth); frill = Part("Frill", wall); ribbon = Part("Ribbon", wall);
            unrelated = Part("Cuff", cloth);
        }

        GameObject Child(string name)
        {
            var child = new GameObject(name);
            child.transform.SetParent(root.transform, false);
            return child;
        }

        static Mesh Surface(Vector3[] vertices, string name)
        {
            var m = new Mesh { vertices = vertices, triangles = new[] { 0, 1, 2 } };
            m.bindposes = new[] { Matrix4x4.identity };
            var w = new BoneWeight { boneIndex0 = 0, weight0 = 1 };
            m.boneWeights = new[] { w, w, w };
            var d = Vector3.left * 4;
            m.AddBlendShapeFrame(name, 100, new[] { d, d, d }, new Vector3[3], new Vector3[3]);
            return m;
        }

        SkinnedMeshRenderer Part(string name, Mesh mesh)
        {
            var skin = Child(name).AddComponent<SkinnedMeshRenderer>();
            skin.bones = new[] { skin.transform }; skin.rootBone = skin.transform; skin.sharedMesh = mesh;
            return skin;
        }

        static Component Bind(SkinnedMeshRenderer source, SkinnedMeshRenderer target, AnimationCurve curve = null)
        {
            var type = AuthorBridge.Ma("ModularAvatarBlendshapeSync");
            var component = target.GetComponent(type) ?? target.gameObject.AddComponent(type);
            var list = (IList)type.GetField("Bindings").GetValue(component);
            var bindingType = list.GetType().GetGenericArguments()[0];
            var row = Activator.CreateInstance(bindingType);
            var field = bindingType.GetField("ReferenceMesh");
            var reference = Activator.CreateInstance(field.FieldType);
            field.FieldType.GetMethod("Set", new[] { typeof(GameObject) }).Invoke(reference, new object[] { source.gameObject });
            field.SetValue(row, reference);
            bindingType.GetField("Blendshape").SetValue(row, source.sharedMesh.GetBlendShapeName(0));
            bindingType.GetField("LocalBlendshape").SetValue(row, target.sharedMesh.GetBlendShapeName(0));
            if (curve != null)
            {
                bindingType.GetField("RemapCurveIsValid").SetValue(row, true);
                bindingType.GetField("RemapCurve").SetValue(row, curve);
            }
            list.Add(row);
            return component;
        }

        [TearDown]
        public void TearDown()
        {
            if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
            if (cloth) Object.DestroyImmediate(cloth);
            if (wall) Object.DestroyImmediate(wall);
        }

        [Test]
        public void CapturesExplicitFanoutAndUsesMaRemappingIncludingExtrapolation()
        {
            Bind(driver, frill);
            Bind(driver, ribbon, new AnimationCurve(new Keyframe(0, 10), new Keyframe(25, 15), new Keyframe(100, 90)));
            var links = AuthorShapeLinks.Capture(root);
            var targets = links.Resolve(driver, 0, out var reason);
            Assert.That(reason, Is.Null);
            Assert.That(targets.Length, Is.EqualTo(2));
            var map = Array.Find(targets, t => t.Target == ribbon).Map;
            Assert.That(map(12.5f), Is.EqualTo(12.5f));
            Assert.That(map(50), Is.EqualTo(40));
            Assert.That(map(120), Is.EqualTo(110));
            Assert.That(links.Resolve(unrelated, 0, out reason), Is.Empty);
            Assert.That(reason, Is.Null);
        }

        [Test]
        public void DuplicateOrReplacedTargetsRequireReview()
        {
            var binding = Bind(driver, frill);
            Bind(driver, frill);
            var links = AuthorShapeLinks.Capture(root);
            links.Resolve(driver, 0, out var reason);
            StringAssert.Contains("多条驱动", reason);
            Object.DestroyImmediate(binding);
            Bind(driver, frill);
            links = AuthorShapeLinks.Capture(root);
            Object.DestroyImmediate(frill.gameObject);
            Part("Frill", wall);
            links.Resolve(driver, 0, out reason);
            StringAssert.Contains("构建后", reason);
        }

        [Test]
        public void ScansAndReplaysLinkedGeometryAndKeepsManualChangesOnTheFollower()
        {
            var a = Bind(driver, frill); var b = Bind(driver, ribbon);
            var links = AuthorShapeLinks.Capture(root);
            Object.DestroyImmediate(a); Object.DestroyImmediate(b);
            unrelated.SetBlendShapeWeight(0, 11);
            frill.SetBlendShapeWeight(0, 1);
            Assert.Throws<InvalidOperationException>(() =>
                new AuthorSurfaceMotion(root, driver, 0, frill, 0, null, null, 0, links));
            frill.SetBlendShapeWeight(0, 0);
            using (var check = new AuthorSurfaceMotion(root, driver, 0, frill, 0, null, null, 0, links))
            {
                check.CheckBeforeMotion();
                var deadline = DateTime.UtcNow.AddSeconds(20);
                while (!check.Complete && DateTime.UtcNow < deadline) { check.Tick(); Thread.Sleep(1); }
                Assert.That(check.CompletedSamples, Is.EqualTo(180));
                foreach (var frame in check.Frames) Assert.That(frame.At(4).CrossingPairs, Is.Zero);
                Assert.That(check.BeforeMotionAt(4).CrossingPairs, Is.Zero);
                Assert.That(check.ShowAtWeight(10, 4), Is.True);
                Assert.That(frill.GetBlendShapeWeight(0), Is.EqualTo(100));
                Assert.That(ribbon.GetBlendShapeWeight(0), Is.EqualTo(100));
                Assert.That(check.ShowBeforeMotion(0), Is.True);
                Assert.That(frill.GetBlendShapeWeight(0), Is.Zero);
                Assert.That(ribbon.GetBlendShapeWeight(0), Is.Zero);
                Assert.That(check.ShowBeforeMotion(4), Is.True);
                Assert.That(frill.GetBlendShapeWeight(0), Is.EqualTo(100));
                Assert.That(ribbon.GetBlendShapeWeight(0), Is.EqualTo(100));
                frill.SetBlendShapeWeight(0, 61);
                Assert.That(check.Current(), Is.False);
            }
            Assert.That(driver.GetBlendShapeWeight(0), Is.Zero);
            Assert.That(frill.GetBlendShapeWeight(0), Is.EqualTo(61));
            Assert.That(ribbon.GetBlendShapeWeight(0), Is.Zero);
            Assert.That(unrelated.GetBlendShapeWeight(0), Is.EqualTo(11));
        }
    }
}
