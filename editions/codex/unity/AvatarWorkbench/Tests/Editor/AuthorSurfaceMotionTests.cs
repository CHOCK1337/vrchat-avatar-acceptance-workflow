using System;
using System.Threading;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorSurfaceMotionTests
    {
        static GameObject Child(string name, Transform parent)
        {
            var child = new GameObject(name);
            child.transform.SetParent(parent, false);
            return child;
        }

        [Test]
        public void MotionEvidenceIgnoresWholeAvatarMotionAndCountsOnlyTheSelectedMovingBones()
        {
            var root = new GameObject("Preview pose");
            try
            {
                var selected = Child("Left ribbon", root.transform).transform;
                selected.localPosition = new Vector3(.02f, .4f, .05f);
                var still = Child("Right ribbon", root.transform).transform;
                var hair = Child("Unselected hair", root.transform).transform;
                var skin = root.AddComponent<SkinnedMeshRenderer>();
                var evidence = new AuthorSurfaceMotion.MotionEvidence(root.transform, new[] { selected, still }, skin);
                evidence.Observe();
                root.transform.SetPositionAndRotation(new Vector3(.075f, 0, .025f), Quaternion.Euler(0, 15, 0));
                hair.localRotation = Quaternion.Euler(30, 0, 0);
                evidence.Observe();
                Assert.That(evidence.MovedJoints, Is.Zero);
                Assert.That(evidence.MovedFrames, Is.Zero);
                selected.localRotation = Quaternion.Euler(15, 0, -5);
                evidence.Observe();
                selected.localRotation = Quaternion.Euler(25, 0, -5);
                evidence.Observe();
                Assert.That(evidence.JointCount, Is.EqualTo(2));
                Assert.That(evidence.MovedJoints, Is.EqualTo(1));
                Assert.That(evidence.MovedFrames, Is.EqualTo(2));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void MotionRequiresAnOwnedPreviewAndLeavesNormalSceneUntouched()
        {
            var avatar = new GameObject("Current scene");
            try
            {
                var part = Child("Part", avatar.transform).AddComponent<MeshRenderer>();
                var original = part.transform.localToWorldMatrix;
                Assert.Throws<InvalidOperationException>(() => new AuthorSurfaceMotion(avatar, part, -1, part, -1, null));
                Assert.That(part.transform.localToWorldMatrix, Is.EqualTo(original));
            }
            finally { Object.DestroyImmediate(avatar); }
        }

        [Test]
        public void ExternalPhysBoneRootIsRejectedAndTemporaryManagersAreReleased()
        {
            var bodyType = WorkbenchGesturePreview.FindType("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            if (bodyType == null) Assert.Ignore("此工程没有 VRChat SDK 的原生 PhysBone。");
            var scene = EditorSceneManager.NewPreviewScene();
            var mesh = new Mesh();
            try
            {
                var avatar = new GameObject("Owned avatar");
                SceneManager.MoveGameObjectToScene(avatar, scene);
                var external = new GameObject("A different avatar");
                SceneManager.MoveGameObjectToScene(external, scene);
                var ribbon = Child("Ribbon", avatar.transform);
                Child("Tip", ribbon.transform).transform.localPosition = Vector3.down * .07f;
                var body = ribbon.AddComponent(bodyType);
                var rootField = bodyType.GetField("rootTransform");
                Assert.That(rootField, Is.Not.Null);
                rootField.SetValue(body, external.transform);

                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                mesh.triangles = new[] { 0, 1, 2 };
                var first = Child("First layer", avatar.transform);
                var second = Child("Second layer", avatar.transform);
                first.AddComponent<MeshFilter>().sharedMesh = second.AddComponent<MeshFilter>().sharedMesh = mesh;
                var a = first.AddComponent<MeshRenderer>();
                var b = second.AddComponent<MeshRenderer>();
                var error = Assert.Throws<InvalidOperationException>(() =>
                {
                    using (var candidate = new AuthorSurfaceMotion(avatar, a, -1, b, -1, null)) candidate.Tick();
                });
                StringAssert.Contains("临时角色之外", error.Message);
                Assert.That(rootField.GetValue(body), Is.SameAs(external.transform));

                // Reacquiring both SDK managers immediately also checks cleanup on the rejection path.
                rootField.SetValue(body, ribbon.transform);
                using (var retry = new AuthorSurfaceMotion(avatar, a, -1, b, -1, null)) retry.Tick();
                Assert.That(external.transform.position, Is.EqualTo(Vector3.zero));
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void NativeMotionKeepsAllFramesAndRestoresThePreviewAfterReplayOrCancel()
        {
            var bodyType = WorkbenchGesturePreview.FindType("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            if (bodyType == null) Assert.Ignore("此工程没有 VRChat SDK 的原生 PhysBone。");
            var scene = EditorSceneManager.NewPreviewScene();
            var meshA = new Mesh();
            var meshB = new Mesh();
            try
            {
                var avatar = new GameObject("Built candidate");
                SceneManager.MoveGameObjectToScene(avatar, scene);
                // Imported bones can start with a quaternion that Unity normalizes when it is written back.
                using (var serialized = new UnityEditor.SerializedObject(avatar.transform))
                {
                    serialized.FindProperty("m_LocalRotation").quaternionValue =
                        new Quaternion(-.000000238f, -.000000157f, -.6458592f, .7634565f);
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }
                var initialRotation = avatar.transform.localRotation;
                var anchor = Child("Ribbon", avatar.transform);
                var middle = Child("Mid", anchor.transform);
                var tip = Child("Tip", middle.transform);
                middle.transform.localPosition = tip.transform.localPosition = Vector3.down * .07f;
                Assert.That(avatar.transform.parent, Is.Null);
                anchor.AddComponent(bodyType);
                var first = Child("First layer", avatar.transform);
                var second = Child("Second layer", avatar.transform);
                meshA.vertices = new[] { Vector3.left, Vector3.right, Vector3.up };
                meshA.triangles = new[] { 0, 1, 2 };
                meshB.vertices = new[] { new Vector3(0,.1f,-1), new Vector3(0,.1f,1), new Vector3(0,.8f,0) };
                meshB.triangles = new[] { 0, 1, 2 };
                first.AddComponent<MeshFilter>().sharedMesh = meshA;
                second.AddComponent<MeshFilter>().sharedMesh = meshB;
                var a = first.AddComponent<MeshRenderer>();
                var b = second.AddComponent<MeshRenderer>();
                Quaternion manualRotation;
                using (var check = new AuthorSurfaceMotion(avatar, a, -1, b, -1, null))
                {
                    var timeout = System.Diagnostics.Stopwatch.StartNew();
                    while (!check.Complete && timeout.Elapsed.TotalSeconds < 15)
                    {
                        check.Tick();
                        Thread.Sleep(1);
                    }
                    Assert.That(check.Complete, Is.True);
                    Assert.That(check.Frames.Count, Is.EqualTo(36));
                    Assert.That(check.FirstCrossing, Is.Zero);
                    Assert.That(check.Worst, Is.Zero);
                    Assert.That(check.RegisteredChains, Is.GreaterThan(0));
                    Assert.That(check.FirstEvidence.StaticMesh, Is.True);
                    Assert.That(check.FirstEvidence.MovedFrames, Is.Zero);
                    foreach (var frame in check.Frames) Assert.That(frame.Result.CrossingPairs, Is.EqualTo(1));
                    Assert.That(avatar.transform.position, Is.EqualTo(Vector3.zero));
                    Assert.That(check.Show(6), Is.True);
                    Assert.That(Vector3.Distance(avatar.transform.position, AuthorSurfaceMotion.Offset(6)), Is.LessThan(.000001f));
                    for (int sample = 1; sample <= 4; sample++)
                    {
                        check.RestoreReplay();
                        Assert.That(avatar.transform.position, Is.EqualTo(Vector3.zero));
                        Assert.That(Mathf.Abs(Quaternion.Dot(avatar.transform.localRotation, initialRotation)), Is.EqualTo(1).Within(.00001f));
                        Assert.That(check.Current(), Is.True, "The plugin just restored its own pose.");
                        Assert.That(check.Show(sample * 5), Is.True);
                    }
                    check.RestoreReplay();
                    Assert.That(check.Show(9), Is.True);
                    // Edit only Y while X/Z are owned by the displayed movement frame.
                    avatar.transform.localPosition += Vector3.up * .3f;
                    Assert.That(check.Show(0), Is.False);
                    avatar.transform.localPosition -= Vector3.up * .3f;
                    Assert.That(check.Current(), Is.True);
                    middle.transform.localRotation *= Quaternion.AngleAxis(.003f, Vector3.up);
                    manualRotation = middle.transform.localRotation;
                    Assert.That(check.Show(0), Is.False, "A manual rotation blocks replay, however small.");
                    avatar.transform.localPosition += Vector3.up * .3f;
                }
                Assert.That(avatar.transform.position, Is.EqualTo(Vector3.up * .3f));
                Assert.That(middle.transform.localRotation, Is.EqualTo(manualRotation));
                using (var interrupted = new AuthorSurfaceMotion(avatar, a, -1, b, -1, null)) interrupted.Tick();
                Assert.That(avatar.transform.position, Is.EqualTo(Vector3.up * .3f));
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                Object.DestroyImmediate(meshA); Object.DestroyImmediate(meshB);
            }
        }
    }
}
