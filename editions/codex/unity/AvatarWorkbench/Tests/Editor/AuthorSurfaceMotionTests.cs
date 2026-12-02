using System;
using System.Collections.Generic;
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
        [Test]
        public void ContactWithAFingerFollowsTheContactedForearmSide()
        {
            var avatar = new GameObject("Target");
            try
            {
                Transform Child(Transform parent)
                {
                    var node = new GameObject("Joint").transform;
                    node.SetParent(parent, false);
                    return node;
                }
                var left = Child(avatar.transform);
                var right = Child(avatar.transform);
                var leftHand = Child(left);
                var rightHand = Child(right);
                var anchors = new Dictionary<Transform, HumanBodyBones> {
                    [left] = HumanBodyBones.LeftLowerArm, [right] = HumanBodyBones.RightLowerArm,
                    [leftHand] = HumanBodyBones.LeftHand, [rightHand] = HumanBodyBones.RightHand
                };
                Assert.That(AuthorFitContactCollider.ContactLimb(Child(Child(leftHand)), anchors), Is.EqualTo(HumanBodyBones.LeftLowerArm));
                Assert.That(AuthorFitContactCollider.ContactLimb(Child(rightHand), anchors), Is.EqualTo(HumanBodyBones.RightLowerArm));
                Assert.That(AuthorFitContactCollider.ContactLimb(Child(right), anchors), Is.EqualTo(HumanBodyBones.RightLowerArm));
                Assert.That(AuthorFitContactCollider.ContactLimb(Child(avatar.transform), anchors), Is.EqualTo(HumanBodyBones.LastBone));
            }
            finally { Object.DestroyImmediate(avatar); }
        }

        [Test]
        public void ConstraintRoundoffKeepsRecordedPoseCurrent()
        {
            var captured = new Vector3(-.00042053606f, .0634830818f, .0444135405f);
            var readback = new Vector3(-.000420542754f, .0634830818f, .044413507f);
            Assert.That(AuthorSurfaceMotion.SamePosition(captured, readback), Is.True);
            Assert.That(AuthorSurfaceMotion.SamePosition(captured, readback + Vector3.right * .00001f), Is.False);
            var rotation = new Quaternion(-.0142177846f, .049602326f, .0323226824f, .998144686f);
            var rewritten = new Quaternion(-.0142178787f, .0496022627f, .0323225558f, .998144686f);
            Assert.That(AuthorSurfaceMotion.SamePoseRotation(rotation, rewritten), Is.True);
            Assert.That(AuthorSurfaceMotion.SamePoseRotation(rotation, Quaternion.AngleAxis(.01f, Vector3.right) * rewritten), Is.False);
        }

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
        public void IdenticalCutBoneStateIsStableAndAVisibilityChangeInvalidatesThePose()
        {
            var hiddenScale = new Vector3(float.NaN, float.NaN, float.NaN);
            Assert.That(AuthorSurfaceMotion.SameScale(hiddenScale, hiddenScale), Is.True);
            Assert.That(AuthorSurfaceMotion.SameScale(hiddenScale, Vector3.one), Is.False);
            var hiddenMatrix = Matrix4x4.Scale(hiddenScale);
            var rest = hiddenMatrix;
            Assert.That(AuthorSurfaceIntersectionWindow.SamePoseMatrix(hiddenMatrix, rest), Is.True);
            rest.m03 = .002f;
            Assert.That(AuthorSurfaceIntersectionWindow.SamePoseMatrix(hiddenMatrix, rest), Is.False);
            Assert.That(AuthorSurfaceIntersectionWindow.SamePoseMatrix(hiddenMatrix, Matrix4x4.identity), Is.False);
        }

        [Test]
        public void SweepUsesAuthoredRangeZeroAndTheExactCurrentWeight()
        {
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                var delta = new Vector3[3];
                mesh.AddBlendShapeFrame("Sleeve", -40f, delta, delta, delta);
                mesh.AddBlendShapeFrame("Sleeve", 7f, delta, delta, delta);
                mesh.AddBlendShapeFrame("Sleeve", 80f, delta, delta, delta);
                CollectionAssert.AreEqual(new[] { -40f, -10f, 0f, 7f, 11f, 20f, 50f, 80f },
                    AuthorSurfaceMotion.SampleWeights(mesh, 0, 11f));
                Assert.Throws<InvalidOperationException>(() => AuthorSurfaceMotion.SampleWeights(mesh, 2, 0f));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void SweepChecksEveryWeightOnTheSamePoseAndPreservesManualTakeover()
            => CheckShapeSweep(false);

        [Test]
        public void SecondLayerShapeSweepKeepsThePairAndRestoresTheBodyWeight()
            => CheckShapeSweep(true);

        static void CheckShapeSweep(bool secondLayer)
        {
            var pb = WorkbenchGesturePreview.FindType("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            if (pb == null) Assert.Ignore("此工程没有 VRChat SDK 动骨。");
            var scene = EditorSceneManager.NewPreviewScene();
            var cloth = new Mesh(); var wall = new Mesh();
            try
            {
                var root = new GameObject("Built test outfit");
                SceneManager.MoveGameObjectToScene(root, scene);
                var joint = Child("Tie", root.transform);
                Child("Tip", joint.transform).transform.localPosition = Vector3.down * .07f;
                joint.AddComponent(pb);
                var anchor = Child("Clothing anchor", root.transform).transform;
                AuthorParentFollow.Bind(anchor, root.transform);
                var constraint = anchor.GetComponent<UnityEngine.Animations.ParentConstraint>();
                var first = Child("Cloth", root.transform).AddComponent<SkinnedMeshRenderer>();
                cloth.vertices = new[] { new Vector3(3, -1, 0), new Vector3(5, -1, 0), new Vector3(4, 1, 0) };
                cloth.triangles = new[] { 0, 1, 2 };
                cloth.bindposes = new[] { Matrix4x4.identity };
                var weight = new BoneWeight { boneIndex0 = 0, weight0 = 1 };
                cloth.boneWeights = new[] { weight, weight, weight };
                var delta = Vector3.left * 4;
                cloth.AddBlendShapeFrame("Width", 100f, new[] { delta, delta, delta }, new Vector3[3], new Vector3[3]);
                first.bones = new[] { first.transform }; first.rootBone = first.transform; first.sharedMesh = cloth;
                first.SetBlendShapeWeight(0, 37f);
                var other = Child("Opposing layer", root.transform);
                wall.vertices = new[] { new Vector3(0, .1f, -1), new Vector3(0, .1f, 1), new Vector3(0, .8f, 0) };
                wall.triangles = new[] { 0, 1, 2 }; other.AddComponent<MeshFilter>().sharedMesh = wall;
                var second = other.AddComponent<MeshRenderer>();
                AuthorSurfaceMotion Capture() => secondLayer
                    ? new AuthorSurfaceMotion(root, second, 0, first, 0, null, null, 0, null, null, false, null, true)
                    : new AuthorSurfaceMotion(root, first, 0, second, 0, null, null, 0);
                using (var check = Capture())
                {
                    check.CheckBeforeMotion();
                    Assert.That(constraint.enabled, Is.False, "display clone only");
                    Assert.That(check.ShapeOnSecondLayer, Is.EqualTo(secondLayer));
                    CollectionAssert.AreEqual(new[] { 0f, 25f, 37f, 50f, 75f, 100f }, check.Weights);
                    var deadline = DateTime.UtcNow.AddSeconds(20);
                    while (!check.Complete && DateTime.UtcNow < deadline)
                    {
                        check.Tick();
                        Assert.That(first.GetBlendShapeWeight(0), Is.EqualTo(37f));
                        Thread.Sleep(1);
                    }
                    Assert.That(check.Frames.Count, Is.EqualTo(36));
                    Assert.That(check.CompletedSamples, Is.EqualTo(216));
                    Assert.That(check.BeforeMotionAt(0).CrossingPairs, Is.Zero);
                    Assert.That(check.BeforeMotionAt(5).CrossingPairs, Is.EqualTo(1));
                    foreach (var frame in check.Frames)
                    {
                        Assert.That(frame.At(0).CrossingPairs, Is.Zero);
                        Assert.That(frame.At(5).CrossingPairs, Is.EqualTo(1));
                        Assert.That(frame.At(2), Is.SameAs(frame.Result));
                    }
                    anchor.localPosition = Vector3.up * .002f;
                    Assert.That(check.Current(), Is.False, "author adjustment");
                    anchor.localPosition = Vector3.zero;
                    Assert.That(check.ShowAtWeight(12, 5), Is.True);
                    var pose = root.transform.localPosition;
                    Assert.That(first.GetBlendShapeWeight(0), Is.EqualTo(100));
                    Assert.That(check.ShowAtWeight(12, 0), Is.True);
                    Assert.That(root.transform.localPosition, Is.EqualTo(pose));
                    Assert.That(check.ShowAtWeight(12, 99), Is.False);
                    Assert.That(check.ShowBeforeMotion(5), Is.True);
                    Assert.That(root.transform.localPosition, Is.EqualTo(Vector3.zero));
                    Assert.That(first.GetBlendShapeWeight(0), Is.EqualTo(100));
                    Assert.That(check.Current(), Is.True);
                    Assert.That(check.ShowAtWeight(12, 0), Is.True);
                    Assert.That(root.transform.localPosition, Is.EqualTo(pose));
                    check.RestoreReplay();
                    Assert.That(first.GetBlendShapeWeight(0), Is.EqualTo(37f));
                    Assert.That(check.ShowBeforeMotion(5), Is.True);
                    first.SetBlendShapeWeight(0, 57f);
                    Assert.That(check.Current(), Is.False);
                    Assert.That(check.ShowBeforeMotion(0), Is.False);
                }
                Assert.That(constraint.enabled, Is.True);
                Assert.That(first.GetBlendShapeWeight(0), Is.EqualTo(57f));
                using (var early = Capture())
                    for (int i = 0; i <= AuthorSurfaceMotion.WarmupSteps; i++) early.Tick();
                Assert.That(first.GetBlendShapeWeight(0), Is.EqualTo(57f));
                Assert.That(constraint.enabled, Is.True, "cancel also restores the native solver");
                using (var early = Capture())
                {
                    early.CheckBeforeMotion();
                    early.Tick();
                    Assert.That(early.CheckingBeforeMotion, Is.True);
                    Assert.That(early.Warmed, Is.Zero);
                }
                Assert.That(first.GetBlendShapeWeight(0), Is.EqualTo(57f));
                Assert.That(constraint.enabled, Is.True, "cancel during the baseline also restores the native solver");
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                Object.DestroyImmediate(cloth); Object.DestroyImmediate(wall);
            }
        }

        [Test]
        public void PalmCapsuleUsesTheMeasuredSkinContactAndRejectsAnotherBoneSegment()
        {
            var wrist = new Vector3(2f, 3f, 4f);
            var span = Vector3.up * .06f;
            var palm = new[] { wrist + new Vector3(-.03f, .035f, 0f), wrist + new Vector3(.012f, .04f, .01f) };
            Assert.That(AuthorFitContactCollider.PalmRadius(palm, wrist, span), Is.EqualTo(.03f).Within(.00001f));
            palm[1] = wrist + new Vector3(0f, .083f, 0f);
            Assert.That(AuthorFitContactCollider.PalmRadius(palm, wrist, span), Is.Zero);
        }

        [Test]
        public void WholeGarmentMustBePreservedEvenWhenASelectedChainImproves()
        {
            Assert.That(AuthorFitContactCollider.Improved(new long[] { 8, 3 }, new long[] { 0, 0 }, 2, 2), Is.True);
            Assert.That(AuthorFitContactCollider.Preserves(new long[] { 15, 3 }, new long[] { 0, 4 }), Is.False);
        }

        [Test]
        public void ColliderRepairRequiresEveryFrameToBeNoWorseAndKeepsTheWeightedBonesMoving()
        {
            var before = new long[] { 0, 8, 4, 0 };
            Assert.That(AuthorFitContactCollider.Improved(before, new long[] { 0, 3, 0, 0 }, 3, 3), Is.True);
            Assert.That(AuthorFitContactCollider.Improved(before, new long[] { 1, 0, 0, 0 }, 3, 3), Is.False);
            Assert.That(AuthorFitContactCollider.Improved(before, new long[] { 0, 0, 0, 0 }, 3, 0), Is.False);
            Assert.That(AuthorFitContactCollider.Improved(before, before, 3, 3), Is.False);
            Assert.That(AuthorFitContactCollider.Improved(before, new long[] { 0, 3, 0 }, 3, 3), Is.False);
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
