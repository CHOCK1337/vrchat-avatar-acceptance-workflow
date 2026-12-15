using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorGenericFitTests
    {
        private readonly List<Object> owned = new List<Object>();

        [Test]
        public void MotionContactAttributionUsesNewFacesAndUniqueBoneOwners()
        {
            var positions = Enumerable.Range(0, 3).SelectMany(i => new[]
            {
                Vector3.forward * i, Vector3.forward * i + Vector3.right, Vector3.forward * i + Vector3.up
            }).ToArray();
            var mesh = Own(new Mesh
            {
                vertices = positions,
                triangles = Enumerable.Range(0, positions.Length).ToArray(),
                bindposes = Enumerable.Repeat(Matrix4x4.identity, 3).ToArray(),
                boneWeights = positions.Select((_, i) => new BoneWeight { boneIndex0 = i / 3, weight0 = 1f }).ToArray()
            });
            var before = new Dictionary<(int, int), long> { [(0, 0)] = 90, [(0, 1)] = 1 };
            var after = new Dictionary<(int, int), long> { [(0, 0)] = 90, [(0, 1)] = 8, [(0, 2)] = 5 };
            var owners = new[] { 0, 1, -2 };
            Assert.That(AuthorFitContactCollider.AddedContactOwners(mesh, owners, 2, before, after), Is.EqualTo(new[] { 1 }));
            Assert.That(AuthorFitContactCollider.AddedContactOwners(mesh, owners, 2, before, before), Is.Empty);
        }

        [Test]
        public void LocalRepairKeepsAuthoredPositionsAtCollapsedFrames()
        {
            var points = new[] { Vector3.zero, Vector3.right, Vector3.up,
                new Vector3(3, 0, 0), new Vector3(4, 0, 0), new Vector3(3, 1, 0) };
            var indices = new[] { 0, 1, 2, 3, 4, 5 };
            var mesh = Own(new Mesh { vertices = points, triangles = indices });
            mesh.RecalculateNormals();
            var offsets = new[] { Vector3.zero, -.96f * Vector3.right, -.96f * Vector3.up,
                Vector3.zero, Vector3.zero, .2f * Vector3.up };
            var shading = new Vector3[points.Length];
            mesh.AddBlendShapeFrame("Shrink one piece", 100, offsets, shading, shading);
            var changed = (Vector3[])points.Clone();
            changed[2] -= .25f * Vector3.up;
            changed[5] += .15f * Vector3.up;
            var baseline = AuthorMeshFold.Capture(mesh);
            var trial = Own(Object.Instantiate(mesh));
            trial.vertices = changed;
            Assert.That(AuthorFitClearance.Safe(baseline, trial, changed, indices), Is.False);

            var retained = AuthorFitCollapsedFrames.Capture(mesh, points, indices);
            Assert.That(retained.Count, Is.EqualTo(1));
            Assert.That(retained.Vertices(0), Is.EquivalentTo(new[] { 0, 1, 2 }));
            retained.WritePreviewFrames(trial, changed);
            Assert.That(AuthorFitClearance.Safe(baseline, trial, changed, indices, mesh), Is.True);

            var saved = Own(Object.Instantiate(mesh));
            saved.vertices = changed;
            AuthorFitShading.Transport(saved, points, changed, indices, retained);
            saved.GetBlendShapeFrameVertices(0, 0, shading, null, null);
            for (int i = 0; i < 3; i++) Near(changed[i] + shading[i], points[i] + offsets[i]);
            for (int i = 3; i < 6; i++) Near(shading[i], offsets[i]);
            Assert.That(saved.GetBlendShapeFrameWeight(0, 0), Is.EqualTo(100));
            Assert.That(AuthorFitClearance.Safe(baseline, saved, changed, indices, mesh), Is.True);
        }

        [Test]
        public void MeasuredSectionMovesBothFabricSurfacesTogetherOnlyWhereClearanceIsMissing()
        {
            const int sides = 24;
            const float length = .20f;
            Vector3[] Tube(float center, float width, float depth) => Enumerable.Range(0, 2 * sides).Select(i =>
            {
                float angle = 2 * Mathf.PI * (i % sides) / sides;
                return new Vector3(center + width * Mathf.Cos(angle), i < sides ? 0 : length, depth * Mathf.Sin(angle));
            }).ToArray();
            var faces = Enumerable.Range(0, sides).SelectMany(i =>
            {
                int next = (i + 1) % sides;
                return new[] { i, next, i + sides, next, next + sides, i + sides };
            }).ToArray();
            var body = new AuthorFitMeasuredSections.Contour(Tube(0, .025f, .020f), faces, length);
            var points = Tube(.007f, .026f, .022f).Concat(Tube(.007f, .027f, .023f)).ToArray();
            var layers = faces.Concat(faces.Select(i => i + 2 * sides)).ToArray();
            var cloth = new AuthorFitMeasuredSections.Contour(points, layers, length);
            var field = AuthorFitMeasuredSections.Clearance(body, cloth, length, 0);
            Assert.That(field, Is.Not.Null);
            var a = AuthorFitMeasuredSections.Offset(field, new Vector3(-.019f, length * .5f, 0), length);
            var b = AuthorFitMeasuredSections.Offset(field, new Vector3(-.020f, length * .5f, 0), length);
            Assert.That(a.x, Is.LessThan(-.004f));
            Assert.That(Vector2.Distance(a, b), Is.LessThan(.000001f));
            Assert.That(AuthorFitMeasuredSections.Offset(field, new Vector3(.033f, length * .5f, 0), length), Is.EqualTo(Vector2.zero));
            Assert.That(AuthorFitMeasuredSections.Offset(field, new Vector3(-.019f, length, 0), length), Is.EqualTo(Vector2.zero));

            var openFlap = new AuthorFitMeasuredSections.Contour(points, faces.Skip(10 * 6).Take(4 * 6).ToArray(), length);
            Assert.That(AuthorFitMeasuredSections.Clearance(body, openFlap, length, 0), Is.Null);
        }

        [Test]
        public void LimbSectionsCoverBothKneesWithoutWideningOrMovingTheFeet()
        {
            var rig = AvatarRig("Section preview", .27f, .27f, true);
            var roles = new[] { HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot,
                HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot };
            var joints = roles.Select(rig.GetBoneTransform).ToArray();
            const int sides = 16, rings = 9;
            const int stride = sides + 1, count = stride * rings;
            var before = new List<Vector3>();
            var weights = new List<BoneWeight>();
            var faces = new List<int>();
            SkinnedMeshRenderer Cylinder(string name, float width, float depth)
            {
                before.Clear(); weights.Clear(); faces.Clear();
                for (int limb = 0; limb < 2; limb++)
                {
                    var thigh = joints[limb * 3].position;
                    var knee = joints[limb * 3 + 1].position;
                    var ankle = joints[limb * 3 + 2].position;
                    for (int ring = 0; ring < rings; ring++)
                    for (int v = 0; v <= sides; v++)
                    {
                        var center = ring <= 4 ? Vector3.Lerp(thigh, knee, ring / 4f) : Vector3.Lerp(knee, ankle, (ring - 4) / 4f);
                        float angle = 2 * Mathf.PI * (v % sides) / sides;
                        before.Add(center + new Vector3(width * Mathf.Cos(angle), 0, depth * Mathf.Sin(angle)));
                        weights.Add(new BoneWeight { boneIndex0 = limb * 3 + (ring == 8 ? 2 : ring < 4 ? 0 : 1), weight0 = 1 });
                        if (ring == 8 || v == sides) continue;
                        int i = limb * count + ring * stride + v;
                        faces.AddRange(new[] { i, i + 1, i + stride, i + 1, i + stride + 1, i + stride });
                    }
                }
                var skin = Child(rig.transform, name, Vector3.zero).gameObject.AddComponent<SkinnedMeshRenderer>();
                skin.bones = joints;
                skin.sharedMesh = Own(new Mesh { vertices = before.ToArray(), triangles = faces.ToArray(), boneWeights = weights.ToArray(),
                    bindposes = joints.Select(bone => bone.worldToLocalMatrix * skin.localToWorldMatrix).ToArray() });
                return skin;
            }

            var body = Cylinder("Body", .041f, .038f);
            var socks = Cylinder("Stockings", .051f, .027f);
            var start = socks.sharedMesh.vertices;
            var seam = start.Select(point => System.Array.IndexOf(start, point)).ToArray();
            var options = AuthorFitSectionClearance.Propose(rig, socks, body, start, AuthorFitLocalPatch.PosedVertices(socks),
                socks.sharedMesh.triangles, seam, AuthorFitClearance.SkinInverses(socks));
            int frontOfKnee = 4 * stride + sides / 4;
            Assert.That(options.Any(points => points[frontOfKnee].z > start[frontOfKnee].z + .005f &&
                points[count + frontOfKnee].z > start[count + frontOfKnee].z + .005f), Is.True);
            foreach (var points in options)
            for (int leg = 0; leg < 2; leg++)
            {
                int middle = leg * count + 4 * stride;
                Assert.That(points[middle], Is.EqualTo(start[middle]));
                Assert.That(points[middle], Is.EqualTo(points[middle + sides]));
                int foot = leg * count + 8 * stride + sides / 4;
                Assert.That(points[foot], Is.EqualTo(start[foot]));
            }
        }

        [Test]
        public void FxEffectClipsKeepTheHumanoidAtItsAuthoredPose()
        {
            var animator = AvatarRig("FX Preview", .26f, .31f, true);
            animator.applyRootMotion = true;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            var foot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            var initialHips = hips.position;
            var initialFoot = foot.position;
            var clasp = Child(animator.transform, "Clasp", Vector3.zero);
            var clip = Own(new AnimationClip());
            clip.SetCurve("Clasp", typeof(Transform), "m_LocalPosition.y", AnimationCurve.Constant(0, 1, .12f));
            var machine = Own(new AnimatorStateMachine());
            var state = Own(machine.AddState("Open clasp"));
            state.motion = clip;
            machine.defaultState = state;
            var fx = Own(new AnimatorController());
            fx.AddLayer(new AnimatorControllerLayer { name = "FX", stateMachine = machine, defaultWeight = 1 });

            var graph = PlayableGraph.Create("FX preview regression");
            try
            {
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                AuthorFootwearReview.ConnectFxOutput(graph, animator, fx, null, owned);
                graph.Play();
                for (int frame = 0; frame < 45; frame++) graph.Evaluate(1f / 30f);
                Assert.That(clasp.localPosition.y, Is.EqualTo(.12f).Within(.0001f));
                Assert.That(Vector3.Distance(hips.position, initialHips), Is.LessThan(.0001f));
                Assert.That(Vector3.Distance(foot.position, initialFoot), Is.LessThan(.0001f));
            }
            finally { graph.Destroy(); }
        }

        [Test]
        public void IndependentFxArmsGetSeparateNeutralClipsWithTheirOwnAuthoredWeights()
        {
            var neutral = Own(new AnimationClip());
            var timer = UnityEditor.EditorCurveBinding.FloatCurve("", typeof(Transform), "m_LocalPosition.x");
            UnityEditor.AnimationUtility.SetEditorCurve(neutral, timer, AnimationCurve.Constant(0, 1, 1));
            var left = UnityEditor.EditorCurveBinding.FloatCurve("Shirt", typeof(SkinnedMeshRenderer), "blendShape.OpenL");
            var right = UnityEditor.EditorCurveBinding.FloatCurve("Shirt", typeof(SkinnedMeshRenderer), "blendShape.OpenR");
            var l = Own(AuthorFitFxReturn.WithReturnCurves(neutral, new[] { new AuthorFitFxReturn.Track { Binding = left, Rest = 15 } }));
            var r = Own(AuthorFitFxReturn.WithReturnCurves(neutral, new[] { new AuthorFitFxReturn.Track { Binding = right, Rest = 8 } }));
            Assert.That(UnityEditor.AnimationUtility.GetEditorCurve(l, left).Evaluate(.5f), Is.EqualTo(15));
            Assert.That(UnityEditor.AnimationUtility.GetEditorCurve(r, right).Evaluate(.5f), Is.EqualTo(8));
            Assert.That(UnityEditor.AnimationUtility.GetEditorCurve(l, right), Is.Null);
            Assert.That(UnityEditor.AnimationUtility.GetEditorCurve(r, left), Is.Null);
            Assert.That(UnityEditor.AnimationUtility.GetCurveBindings(neutral), Is.EqualTo(new[] { timer }));
            Assert.That(l.length, Is.EqualTo(neutral.length));
            Assert.That(r.length, Is.EqualTo(neutral.length));
        }

        [Test]
        public void DrivenShapeSamplingIncludesMixedIntervalsAndNonzeroDefault()
        {
            var values = AuthorFootwearReview.DrivenShapeStops(new[] { 1f, .75f, .5f, 0f, .75f }, .25f);
            Assert.That(values, Is.EqualTo(new[] { 0f, .125f, .25f, .375f, .5f, .625f, .75f, .875f, 1f }));
        }

        [Test]
        public void PlayableTimeSamplingIncludesShortActivationBetweenShapeEndpoints()
        {
            var clip = Own(new AnimationClip());
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Coat", typeof(SkinnedMeshRenderer), "blendShape.Stretch"),
                AnimationCurve.Linear(0, 0, 2, 100));
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Coat/Collider", typeof(GameObject), "m_IsActive"),
                new AnimationCurve(new Keyframe(0, 0), new Keyframe(.8f, 1), new Keyframe(1.6f, 0)));
            var thresholds = AuthorFootwearReview.DrivenTimeThresholds(clip, "Coat");
            var stops = AuthorFootwearReview.DrivenShapeStops(thresholds, 0);
            Assert.That(stops, Is.EqualTo(new[] {0f, .2f, .4f, .6f, .8f, .9f, 1f}).Within(1e-5f));
            Assert.That(AuthorFootwearReview.DrivenTimeThresholds(clip, "Shirt"), Is.Empty);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FxCollidersReplayOnlyExclusiveUnweightedHelpers(bool shared)
        {
            var boneType = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            var colliderType = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider");
            if (boneType == null || colliderType == null) Assert.Ignore("本用例需要 VRC SDK。");
            var root = Own(new GameObject("Avatar")).transform;
            var outfit = Child(root, "Suit", Vector3.zero);
            var helper = Child(root, "Collision helper", Vector3.up);
            var collider = (MonoBehaviour)helper.gameObject.AddComponent(colliderType);
            var driver = Child(outfit, "Suit ribbon", Vector3.zero);
            var chain = driver.gameObject.AddComponent(boneType);
            using (var data = new SerializedObject(chain))
            {
                var links = data.FindProperty("colliders");
                links.arraySize = 1;
                links.GetArrayElementAtIndex(0).objectReferenceValue = collider;
                data.ApplyModifiedPropertiesWithoutUndo();
            }
            var points = new[] { Vector3.zero, Vector3.up, Vector3.forward };
            var cloth = Skin(outfit, new[] { driver }, points, new[] { One(0), One(0), One(0) });
            if (shared) Skin(root, new[] { driver }, points, new[] { One(0), One(0), One(0) });
            helper.gameObject.SetActive(false);
            var guard = new AuthorFitFxColliderPose(root, new[] { cloth }, root.GetComponentsInChildren<Renderer>(true), cloth);
            var original = guard.Read();
            helper.localPosition = Vector3.forward;
            helper.gameObject.SetActive(true);
            var changed = guard.Read();
            if (shared)
            {
                Assert.That(changed, Is.Null);
                return;
            }
            Assert.That(changed.ChangesMotion(original), Is.True);
            original.Apply();
            Assert.That(helper.gameObject.activeSelf, Is.False);
            Assert.That(helper.localPosition, Is.EqualTo(Vector3.up));
            changed.Apply();
            Assert.That(helper.gameObject.activeSelf, Is.True);
            Assert.That(helper.localPosition, Is.EqualTo(Vector3.forward));
            using (var settings = new SerializedObject(collider))
            {
                settings.FindProperty("radius").floatValue += .01f;
                settings.ApplyModifiedPropertiesWithoutUndo();
            }
            Assert.That(guard.Read(), Is.Null);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AuthoredMergeAffixesUseTheDeclaredHierarchyAndKeepIndependentBones(bool duplicate)
        {
            var source = AvatarRig("source", .24f, .26f);
            var target = AvatarRig("target", .29f, .31f);
            var type = AuthorBridge.MergeType;
            if (type == null) Assert.Ignore("本用例需要 Modular Avatar。");
            var outfit = Child(target.transform, "outfit", Vector3.zero);
            var branch = Child(outfit, "merge root", Vector3.zero);
            var merge = new UnityEditor.SerializedObject(branch.gameObject.AddComponent(type));
            var hips = source.GetBoneTransform(HumanBodyBones.Hips);
            merge.FindProperty("mergeTarget.referencePath").stringValue =
                UnityEditor.AnimationUtility.CalculateTransformPath(hips, source.transform);
            merge.FindProperty("prefix").stringValue = "coat_";
            merge.FindProperty("suffix").stringValue = ".1";
            merge.ApplyModifiedPropertiesWithoutUndo();

            var spine = Proxy(source, target, branch, HumanBodyBones.Spine);
            spine.name = "coat_" + spine.name + ".1";
            var chest = Proxy(source, target, spine, HumanBodyBones.Chest);
            chest.name = "coat_" + chest.name + ".1";
            var charm = Child(chest, "coat_charm.1", new Vector3(.04f, .03f, .02f));
            if (duplicate) Child(spine, chest.name, chest.localPosition);
            var cloth = Skin(outfit, new[] { chest, charm }, new[] { Vector3.zero, Vector3.up, Vector3.forward },
                new[] { One(0), One(0), One(1) });
            var plan = AuthorGenericFit.Prepare(source, target, outfit);
            if (duplicate)
            {
                Assert.Throws<AuthorGenericFit.ReviewException>(() => plan.Fit(cloth));
                return;
            }

            var fit = plan.Fit(cloth);
            Own(fit.Mesh);
            Assert.That(fit.Bones[0], Is.SameAs(target.GetBoneTransform(HumanBodyBones.Chest)));
            Assert.That(fit.Bones[1], Is.SameAs(charm));

            var unconfigured = Child(outfit, chest.name, chest.localPosition);
            var other = Skin(outfit, new[] { unconfigured }, new[] { Vector3.zero, Vector3.up, Vector3.forward },
                new[] { One(0), One(0), One(0) });
            Assert.Throws<AuthorGenericFit.ReviewException>(() => plan.Fit(other));
        }

        [TestCase("matched")]
        [TestCase("duplicate")]
        [TestCase("displaced")]
        public void UndeclaredSuffixRequiresUniqueSourcePathsAndRestJointPositions(string mode)
        {
            var source = AvatarRig("source", .24f, .26f, withArmature: true);
            var target = AvatarRig("target", .29f, .31f);
            var outfit = Child(target.transform, "Dress", Vector3.zero);
            var armature = Child(outfit, "Armature (Dress)", Vector3.zero);
            Transform Joint(Transform parent, HumanBodyBones role)
            {
                var bone = Proxy(source, target, parent, role);
                bone.name += " (Dress)";
                return bone;
            }
            var hips = Joint(armature, HumanBodyBones.Hips);
            var spine = Joint(hips, HumanBodyBones.Spine);
            var chest = Joint(spine, HumanBodyBones.Chest);
            var trim = Child(chest, "Ribbon strap", Vector3.forward * .05f);
            var localHip = Joint(trim, HumanBodyBones.Hips);
            if (mode == "duplicate") Joint(spine, HumanBodyBones.Chest);
            if (mode == "displaced") chest.localPosition += Vector3.right * .08f;

            var cloth = Skin(outfit, new[] { chest, localHip }, new[] { Vector3.zero, Vector3.up, Vector3.forward },
                new[] { One(0), One(0), One(1) });
            var plan = AuthorGenericFit.Prepare(source, target, outfit);
            if (mode != "matched")
            {
                Assert.Throws<AuthorGenericFit.ReviewException>(() => plan.Fit(cloth));
                return;
            }

            var fit = plan.Fit(cloth);
            Own(fit.Mesh);
            Assert.That(fit.Bones[0], Is.SameAs(target.GetBoneTransform(HumanBodyBones.Chest)));
            Assert.That(fit.Bones[1], Is.SameAs(localHip));
            Assert.That(trim.IsChildOf(chest), Is.True);
        }

        [Test]
        public void DeclaredMergeKeepsTheDuplicateHipInAnIndependentPhysBoneChain()
        {
            var mergeType = AuthorBridge.MergeType;
            var physType = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            if (mergeType == null || physType == null) Assert.Ignore("本用例需要 Modular Avatar 和 VRC SDK。");
            var source = AvatarRig("source", .25f, .25f);
            var target = AvatarRig("target", .27f, .25f);
            var outfit = Child(target.transform, "outfit", Vector3.zero);
            var armature = Child(outfit, "merge root", Vector3.zero);
            using (var config = new UnityEditor.SerializedObject(armature.gameObject.AddComponent(mergeType)))
            {
                config.FindProperty("mergeTarget.referencePath").stringValue = "$$$AVATAR_ROOT$$$";
                config.ApplyModifiedPropertiesWithoutUndo();
            }
            var hips = Proxy(source, target, armature, HumanBodyBones.Hips);
            var upperLeg = Proxy(source, target, hips, HumanBodyBones.LeftUpperLeg);
            var strapFrame = Child(upperLeg, "leg ribbon armature", new Vector3(0, -.02f, .04f));
            var accessoryHip = Child(strapFrame, hips.name, Vector3.zero);
            var ribbon = Child(accessoryHip, "ribbon", Vector3.down * .02f);
            var tail = Child(ribbon, "tip", Vector3.down * .1f);
            var physics = ribbon.gameObject.AddComponent(physType);
            var cloth = Skin(outfit, new[] { upperLeg }, new[] { Vector3.zero, Vector3.up, Vector3.forward },
                new[] { One(0), One(0), One(0) });

            var plan = AuthorGenericFit.Prepare(source, target, outfit);
            var fit = plan.Fit(cloth);
            Own(fit.Mesh);
            plan.BindExtras();
            fit.Bind(cloth);

            Assert.That(cloth.bones[0], Is.SameAs(target.GetBoneTransform(HumanBodyBones.LeftUpperLeg)));
            Assert.That(upperLeg.GetComponent<ParentConstraint>().GetSource(0).sourceTransform, Is.SameAs(cloth.bones[0]));
            Assert.That(physics.transform.parent, Is.SameAs(accessoryHip));
            Assert.That(tail.parent, Is.SameAs(ribbon));
            Assert.That(accessoryHip.GetComponent<ParentConstraint>(), Is.Null);
        }

        [TestCase("unused")]
        [TestCase("local")]
        [TestCase("shared")]
        public void RigidGarmentRootColliderCanStayInPlaceWithoutARequiredLocalUser(string usage)
        {
            var colliderType = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider");
            var physType = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            if (colliderType == null || physType == null) Assert.Ignore("本用例需要 VRC SDK。");
            var source = AvatarRig("source", .24f, .26f, withArmature: true);
            var target = AvatarRig("target", .29f, .31f, withArmature: true);
            var outfit = Child(target.transform, "outfit", Vector3.zero);
            var root = Child(outfit, "Armature", new Vector3(.01f, .02f, -.01f));
            root.localRotation = Quaternion.Euler(0f, 7f, 0f);
            var hips = Proxy(source, target, root, HumanBodyBones.Hips);
            var collider = root.gameObject.AddComponent(colliderType);
            if (usage != "unused")
            {
                var chain = Child(usage == "local" ? hips : target.transform, "Spring", Vector3.down * .05f);
                Child(chain, "Tip", Vector3.down * .05f);
                using var serialized = new SerializedObject(chain.gameObject.AddComponent(physType));
                var references = serialized.FindProperty("colliders");
                references.arraySize = 1;
                references.GetArrayElementAtIndex(0).objectReferenceValue = collider;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            var skin = Skin(outfit, new[] { hips }, new[] { Vector3.zero, Vector3.up, Vector3.forward },
                new[] { One(0), One(0), One(0) });
            var plan = AuthorGenericFit.Prepare(source, target, outfit);
            var fit = plan.Fit(skin);
            Own(fit.Mesh);
            var before = root.localToWorldMatrix;
            if (usage == "shared")
                Assert.Throws<AuthorGenericFit.ReviewException>(() => plan.BindExtras());
            else
            {
                plan.BindExtras();
                Assert.That(root.localToWorldMatrix, Is.EqualTo(before));
                Assert.That(plan.Warnings.Any(note => note.Contains(usage == "unused" ? "当前无动骨引用" : "仅由本衣装动骨引用")), Is.True);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RootStretchControlFollowsItsDrivenMeshOnlyWithLocalColliderOwnership(bool sharedCollider)
        {
            var physics = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            var collider = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider");
            var mergeType = AuthorBridge.Ma("ModularAvatarMergeAnimator");
            if (physics == null || collider == null || mergeType == null)
                Assert.Ignore("本用例需要 Modular Avatar 和 VRC SDK。");
            var source = AvatarRig("source", .24f, .25f);
            var target = AvatarRig("target", .38f, .25f);
            var outfit = Child(target.transform, "Outfit", Vector3.zero);
            var elbow = Proxy(source, target, outfit, HumanBodyBones.LeftLowerArm);
            var cloth = Skin(outfit, new[] { elbow }, new[] { Vector3.zero, Vector3.up * .04f, Vector3.forward * .04f },
                new[] { One(0), One(0), One(0) });
            var move = new[] { Vector3.forward * .015f, Vector3.zero, Vector3.zero };
            cloth.sharedMesh.AddBlendShapeFrame("Lift", 100f, move, null, null);

            var handle = Child(outfit, "Grab Handle", outfit.InverseTransformPoint(cloth.transform.position + Vector3.right * .02f));
            var placeholder = handle.gameObject.AddComponent<ParentConstraint>();
            placeholder.AddSource(new ConstraintSource { weight = 1f });
            placeholder.translationAxis = placeholder.rotationAxis = Axis.X | Axis.Y | Axis.Z;
            placeholder.translationAtRest = handle.localPosition;
            placeholder.constraintActive = true;
            var tip = Child(handle, "Local Pivot", Vector3.up * .01f);
            var localCollider = tip.gameObject.AddComponent(collider);
            using (var data = new SerializedObject(handle.gameObject.AddComponent(physics)))
            {
                data.FindProperty("parameter").stringValue = "LiftHandle";
                data.FindProperty("radius").floatValue = .05f;
                data.ApplyModifiedPropertiesWithoutUndo();
            }
            if (sharedCollider)
                using (var data = new SerializedObject(Child(target.transform, "Other Physics", Vector3.zero).gameObject.AddComponent(physics)))
                {
                    var refs = data.FindProperty("colliders");
                    refs.arraySize = 1;
                    refs.GetArrayElementAtIndex(0).objectReferenceValue = localCollider;
                    data.ApplyModifiedPropertiesWithoutUndo();
                }

            var clip = Own(new AnimationClip());
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(cloth.name,
                typeof(SkinnedMeshRenderer), "blendShape.Lift"), AnimationCurve.Linear(0, 0, 1, 100));
            var machine = Own(new AnimatorStateMachine());
            var state = Own(machine.AddState("Drive shape"));
            state.motion = clip;
            state.timeParameterActive = true;
            state.timeParameter = "LiftHandle_Stretch";
            machine.defaultState = state;
            var fx = Own(new AnimatorController());
            fx.AddParameter("LiftHandle_Stretch", AnimatorControllerParameterType.Float);
            fx.AddLayer(new AnimatorControllerLayer { name = "Lift", stateMachine = machine, defaultWeight = 1 });
            using (var merge = new SerializedObject(outfit.gameObject.AddComponent(mergeType)))
            {
                var layer = merge.FindProperty("layerType");
                layer.enumValueIndex = System.Array.IndexOf(layer.enumNames, "FX");
                var pathMode = merge.FindProperty("pathMode");
                pathMode.enumValueIndex = System.Array.IndexOf(pathMode.enumNames, "Relative");
                merge.FindProperty("animator").objectReferenceValue = fx;
                merge.ApplyModifiedPropertiesWithoutUndo();
            }

            var start = handle.position;
            var plan = AuthorGenericFit.Prepare(source, target, outfit);
            var fit = plan.Fit(cloth);
            Own(fit.Mesh);
            if (sharedCollider)
            {
                Assert.Throws<AuthorGenericFit.ReviewException>(() => plan.BindExtras());
                Near(handle.position, start);
                Assert.That(placeholder.GetSource(0).sourceTransform, Is.Null);
                return;
            }

            var mapped = target.transform.TransformPoint(plan.Resolve(elbow).Map.MultiplyPoint3x4(target.transform.InverseTransformPoint(start)));
            plan.BindExtras();
            Assert.That(Vector3.Distance(start, mapped), Is.GreaterThan(.05f));
            Near(handle.position, mapped);
            Near(tip.localPosition, Vector3.up * .01f);
            Assert.That(handle.parent, Is.SameAs(outfit));
            Assert.That(placeholder.GetSource(0).sourceTransform, Is.SameAs(target.GetBoneTransform(HumanBodyBones.LeftLowerArm)));
            Assert.That(placeholder.locked, Is.True);
        }

        [TearDown]
        public void Release()
        {
            for (int i = owned.Count - 1; i >= 0; --i)
                if (owned[i]) Object.DestroyImmediate(owned[i]);
            owned.Clear();
        }

        private T Own<T>(T value) where T : Object { owned.Add(value); return value; }

        private static Transform Child(Transform parent,string name,Vector3 position)
        {
            var result = new GameObject(name).transform;
            result.SetParent(parent,false);
            result.localPosition=position;
            return result;
        }

        private Animator AvatarRig(string prefix,float leftArm,float rightArm,bool withArmature=false)
        {
            var root=Own(new GameObject(prefix)).transform;
            var rows=new Dictionary<HumanBodyBones,Transform>();
            Transform Bone(HumanBodyBones role,Transform parent,float x,float y,float z=0)
            {
                var bone=Child(parent,prefix+"_"+((int)role*11+37).ToString(),new Vector3(x,y,z));
                rows.Add(role,bone);
                return bone;
            }
            var container = withArmature ? Child(root,"Armature",Vector3.zero) : root;
            var hips=Bone(HumanBodyBones.Hips,container,0,1);
            var spine=Bone(HumanBodyBones.Spine,hips,0,.17f);
            var chest=Bone(HumanBodyBones.Chest,spine,0,.22f);
            var neck=Bone(HumanBodyBones.Neck,chest,0,.18f);
            Bone(HumanBodyBones.Head,neck,0,.09f);
            var left=Bone(HumanBodyBones.LeftUpperArm,chest,-.16f,.12f);
            var leftLower=Bone(HumanBodyBones.LeftLowerArm,left,-leftArm,0);
            Bone(HumanBodyBones.LeftHand,leftLower,-.21f,0);
            var right=Bone(HumanBodyBones.RightUpperArm,chest,.16f,.12f);
            var rightLower=Bone(HumanBodyBones.RightLowerArm,right,rightArm,0);
            Bone(HumanBodyBones.RightHand,rightLower,.21f,0);
            var leftLeg=Bone(HumanBodyBones.LeftUpperLeg,hips,-.12f,-.06f);
            var leftShin=Bone(HumanBodyBones.LeftLowerLeg,leftLeg,0,-.43f);
            Bone(HumanBodyBones.LeftFoot,leftShin,0,-.38f,.04f);
            var rightLeg=Bone(HumanBodyBones.RightUpperLeg,hips,.12f,-.06f);
            var rightShin=Bone(HumanBodyBones.RightLowerLeg,rightLeg,0,-.43f);
            Bone(HumanBodyBones.RightFoot,rightShin,0,-.38f,.04f);
            var description=new HumanDescription
            {
                human=rows.Select(k=>new HumanBone {humanName=HumanTrait.BoneName[(int)k.Key],
                    boneName=k.Value.name, limit=new HumanLimit {useDefaultValues=true}}).ToArray(),
                skeleton=root.GetComponentsInChildren<Transform>().Select(t=>new SkeletonBone {
                    name=t.name,position=t.localPosition,rotation=t.localRotation,scale=t.localScale}).ToArray(),
                armStretch=.05f,legStretch=.05f,upperArmTwist=.5f,lowerArmTwist=.5f,upperLegTwist=.5f,lowerLegTwist=.5f
            };
            var avatar=Own(AvatarBuilder.BuildHumanAvatar(root.gameObject,description));
            Assert.That(avatar.isValid && avatar.isHuman,Is.True,"测试用人形骨架未建立");
            var animator=root.gameObject.AddComponent<Animator>();
            animator.avatar=avatar;
            return animator;
        }

        private static Transform Proxy(Animator source,Animator target,Transform parent, HumanBodyBones role)
        {
            var from=source.GetBoneTransform(role);
            var copy=Child(parent,from.name,Vector3.zero);
            copy.position=target.transform.TransformPoint(source.transform.InverseTransformPoint(from.position));
            copy.rotation=target.transform.rotation*Quaternion.Inverse(source.transform.rotation)*from.rotation;
            return copy;
        }

        private SkinnedMeshRenderer Skin(Transform garment,Transform[] bones,Vector3[] localPoints,BoneWeight[] weights)
        {
            var p=Child(garment,"任意衣片",new Vector3(.032f,.015f,-.023f));
            var renderer=p.gameObject.AddComponent<SkinnedMeshRenderer>();
            var mesh=Own(new Mesh());
            mesh.vertices=localPoints;
            mesh.normals=Enumerable.Repeat(Vector3.up,localPoints.Length).ToArray();
            mesh.tangents=Enumerable.Repeat(new Vector4(0,0,1,1),localPoints.Length).ToArray();
            mesh.uv=new[]{Vector2.zero,Vector2.right,Vector2.up};
            mesh.triangles=new[]{0,1,2};
            mesh.bindposes=bones.Select(b=>b.worldToLocalMatrix*p.localToWorldMatrix).ToArray();
            mesh.boneWeights=weights;
            renderer.bones=bones;
            renderer.rootBone=bones[0];
            renderer.sharedMesh=mesh;
            return renderer;
        }

        private static BoneWeight One(int bone) => new BoneWeight {boneIndex0=bone,weight0=1};
        private static void Near(Vector3 actual,Vector3 expected) =>
            Assert.That(Vector3.Distance(actual,expected),Is.LessThan(2e-5f));

        private static (Vector3[] points, int[] triangles) Tube(float[] levels, float width,float depth)
        {
            var vertices=new List<Vector3>();
            var faces=new List<int>();
            foreach(float level in levels)
            {
                // The axis need not coincide with the geometric centre to measure the true diameter.
                vertices.Add(new Vector3(-width*.45f,level,-depth*.6f));
                vertices.Add(new Vector3(width*.55f,level,-depth*.6f));
                vertices.Add(new Vector3(width*.55f,level,depth*.4f));
                vertices.Add(new Vector3(-width*.45f,level,depth*.4f));
            }
            for(int r=0;r<levels.Length-1;r++)
                for(int j=0;j<4;j++)
                {
                    int a=4*r+j, b=4*r+(j+1)%4;
                    faces.AddRange(new[]{a,a+4,b,b,a+4,b+4});
                }
            return (vertices.ToArray(),faces.ToArray());
        }

        [Test]
        public void SurfaceSectionsIgnoreVertexDensityAndRejectExcessiveSilhouetteExpansion()
        {
            var a=Tube(new[]{0f,.01f,.02f,.05f,.8f,1f},.12f,.14f);
            var b=Tube(new[]{0f,.42f,.85f,.87f,1f},.15f,.14f);
            var left=AuthorGenericFit.TraceSections(a.points,a.triangles,1);
            var right=AuthorGenericFit.TraceSections(b.points,b.triangles,1);
            Assert.That(AuthorGenericFit.TrySectionScale(left,right,Vector2.one,out var measured,out var reason),Is.True,reason);
            Assert.That(measured.x,Is.EqualTo(1.25f).Within(1e-5f));
            Assert.That(measured.y,Is.EqualTo(1f).Within(1e-5f));

            var large=Tube(new[]{0f,1f},.12f*3.61f,.14f*3.8f);
            var unsafeScale=AuthorGenericFit.TraceSections(large.points,large.triangles,1);
            Assert.That(AuthorGenericFit.TrySectionScale(left,unsafeScale,Vector2.one,out measured,out reason),Is.False);
            Assert.That(measured,Is.EqualTo(Vector2.one));
            Assert.That(reason,Does.Contain("骨架比例"));
        }

        [Test]
        public void FittedSleeveFollowsTheMeasuredBodyCenterAlongTheBone()
            => FittedPieceFollowsTheMeasuredBodyCenter(HumanBodyBones.LeftUpperArm,
                p => new Vector3(-p.y * .25f, p.x, p.z));

        [Test]
        public void FittedUpperBodiceFollowsTheMeasuredChestCenterAlongTheBone()
            => FittedPieceFollowsTheMeasuredBodyCenter(HumanBodyBones.Chest,
                p => new Vector3(p.x, p.y * .18f, p.z));

        private void FittedPieceFollowsTheMeasuredBodyCenter(HumanBodyBones role, System.Func<Vector3, Vector3> fromSection)
        {
            var source = AvatarRig("source", .25f, .25f);
            var target = AvatarRig("target", .25f, .25f);
            float Offset(float level) => .008f + .028f * level;
            Vector3 At(Animator rig, Vector3 section)
                => rig.GetBoneTransform(role).position + fromSection(section);

            SkinnedMeshRenderer Body(Animator rig, bool shifted)
            {
                var bone = rig.GetBoneTransform(role);
                var part = Child(rig.transform, "body", Vector3.zero).gameObject.AddComponent<SkinnedMeshRenderer>();
                var tube = Tube(new[] { 0f, .2f, .5f, .8f, 1f }, .12f, .14f);
                var mesh = Own(new Mesh());
                mesh.vertices = tube.points.Select(p => part.transform.InverseTransformPoint(
                    At(rig, p + (shifted ? Vector3.forward * Offset(p.y) : Vector3.zero)))).ToArray();
                mesh.triangles = tube.triangles;
                mesh.bindposes = new[] { bone.worldToLocalMatrix * part.transform.localToWorldMatrix };
                mesh.boneWeights = tube.points.Select(_ => One(0)).ToArray();
                part.bones = new[] { bone };
                part.rootBone = bone;
                part.sharedMesh = mesh;
                return part;
            }

            var sourceBody = Body(source, false);
            var targetBody = Body(target, true);
            var outfit = Child(target.transform, "outfit", Vector3.zero);
            var proxy = Proxy(source, target, outfit, role);
            var section = new[] { new Vector3(.01f, .25f, .063f), new Vector3(.01f, .75f, .063f), new Vector3(-.01f, .50f, .070f) };
            var piece = Skin(outfit, new[] { proxy }, new Vector3[3], new[] { One(0), One(0), One(0) });
            piece.sharedMesh.vertices = section.Select(p => piece.transform.InverseTransformPoint(At(source, p))).ToArray();
            var morph = fromSection(new Vector3(.003f, .02f, 0));
            piece.sharedMesh.AddBlendShapeFrame("fit clearance", 100f, new[] { morph, morph, morph }, null, null);
            var plan = AuthorGenericFit.Prepare(source, target, outfit, sourceBody, targetBody);
            var result = plan.Fit(piece);
            Own(result.Mesh);
            plan.BindExtras();
            result.Bind(piece);

            for (int i = 0; i < section.Length; i++)
                Near(piece.transform.TransformPoint(piece.sharedMesh.vertices[i]),
                    At(target, section[i]) + Vector3.forward * Offset(section[i].y));
            var deltas = new Vector3[section.Length];
            result.Mesh.GetBlendShapeFrameVertices(0, 0, deltas, null, null);
            foreach (var delta in deltas) Near(delta, morph + Vector3.forward * (Offset(.02f) - Offset(0f)));
            Assert.That(piece.bones[0], Is.SameAs(target.GetBoneTransform(role)));
        }

        [Test]
        public void BodyMeasurementUsesNeutralSkinWhenAnEquippedAvatarHasAShrinkShape()
        {
            var src=AvatarRig("尺寸源",.25f,.25f);
            var dst=AvatarRig("尺寸目标",.25f,.25f);
            SkinnedMeshRenderer Body(Animator rig,float width,bool shrink)
            {
                var arm=rig.GetBoneTransform(HumanBodyBones.LeftUpperArm);
                var node=Child(rig.transform,"测量身体",Vector3.zero);
                var part=node.gameObject.AddComponent<SkinnedMeshRenderer>();
                var geometry=Tube(new[]{0f,.15f,.85f,1f},width,width);
                var origin=rig.transform.InverseTransformPoint(arm.position);
                var vertices=geometry.points.Select(p=>origin+new Vector3(-p.y*.25f,p.x,p.z)).ToArray();
                var mesh=Own(new Mesh());
                mesh.vertices=vertices;
                mesh.triangles=geometry.triangles;
                mesh.bindposes=new[]{arm.worldToLocalMatrix*node.localToWorldMatrix};
                mesh.boneWeights=vertices.Select(p=>One(0)).ToArray();
                part.bones=new[]{arm};
                part.rootBone=arm;
                part.sharedMesh=mesh;
                if(shrink)
                {
                    var deltas=geometry.points.Select(p=>new Vector3(0,-.9f*p.x,-.9f*p.z)).ToArray();
                    mesh.AddBlendShapeFrame("原穿搭隐藏身体",100,deltas,null,null);
                    part.SetBlendShapeWeight(0,100);
                }
                return part;
            }
            var s=Body(src,.1f,true);
            var t=Body(dst,.125f,false);
            var outfit=Child(dst.transform,"候选衣片",Vector3.zero);
            var proxy=Proxy(src,dst,outfit,HumanBodyBones.LeftUpperArm);
            var plan=AuthorGenericFit.Prepare(src,dst,outfit,s,t);
            var role=plan.Resolve(proxy);
            Assert.That(role.Map.MultiplyVector(Vector3.up).magnitude,Is.EqualTo(1.25f).Within(1e-4f));
            Assert.That(s.GetBlendShapeWeight(0),Is.EqualTo(100));
        }

        [Test]
        public void KeepsSkinnedAccessoryAndMorphInWorldSpaceWhenItsAttachmentMoves()
        {
            var source = AvatarRig("source", .25f, .25f);
            var target = AvatarRig("target", .25f, .25f);
            var targetHead = target.GetBoneTransform(HumanBodyBones.Head);
            targetHead.localPosition += new Vector3(.031f, .085f, .026f);
            var outfit = Child(target.transform, "outfit", Vector3.zero);
            var socket = Proxy(source, target, outfit, HumanBodyBones.Head);
            var chain = Child(socket, "headset bone", new Vector3(.04f, .015f, .021f));
            var part = Skin(socket, new[] { chain },
                new[] { Vector3.zero, Vector3.right * .1f, Vector3.forward * .093f }, new[] { One(0), One(0), One(0) });
            var delta = new[] { Vector3.up * .03f, Vector3.right * .02f, Vector3.forward * -.015f };
            part.sharedMesh.AddBlendShapeFrame("headset adjustment", 100, delta, null, null);
            part.SetBlendShapeWeight(0, 37);
            var plan = AuthorGenericFit.Prepare(source, target, outfit);
            var fit = plan.Fit(part);
            Own(fit.Mesh);
            var authored = part.transform.localToWorldMatrix;
            var vertices = fit.Mesh.vertices;
            var frames = new Vector3[vertices.Length];
            fit.Mesh.GetBlendShapeFrameVertices(0, 0, frames, null, null);
            var shading = authored.inverse.transpose.MultiplyVector(fit.Mesh.normals[0]).normalized;

            plan.BindExtras();
            Assert.That(Vector3.Distance(part.transform.position, authored.GetColumn(3)), Is.GreaterThan(.05f));
            fit.Bind(part);
            Assert.That(part.GetBlendShapeWeight(0), Is.EqualTo(37));
            Assert.That(part.bones[0], Is.SameAs(chain));
            var constraint = socket.GetComponent<ParentConstraint>();
            Assert.That(constraint.GetSource(0).sourceTransform, Is.SameAs(targetHead));
            Near(part.transform.worldToLocalMatrix.transpose.MultiplyVector(part.sharedMesh.normals[0]).normalized, shading);

            var baked = Own(new Mesh());
            foreach (var weight in new[] { 0, 100 })
            {
                part.SetBlendShapeWeight(0, weight);
                part.BakeMesh(baked);
                var sample = baked.vertices;
                for (int i = 0; i < vertices.Length; i++)
                    Near(part.transform.TransformPoint(sample[i]),
                        authored.MultiplyPoint3x4(vertices[i] + frames[i] * (weight / 100f)));
            }
        }

        [Test]
        public void TransfersAsymmetricLengthsAndTwoTrueShapeFramesAcrossDifferentNamedRigs()
        {
            var source=AvatarRig("源Q",.26f,.27f);
            var target=AvatarRig("目V",.47f,.19f);
            source.transform.SetPositionAndRotation(new Vector3(-3,2,4),Quaternion.Euler(0,72,0));
            target.transform.SetPositionAndRotation(new Vector3(2,.5f,-1),Quaternion.Euler(0,-31,0));
            var holder=Child(target.transform,"安装节点",new Vector3(.03f,-.02f,.05f));
            holder.localRotation=Quaternion.Euler(0,12,0);
            var outfit=Child(holder,"任意衣装",new Vector3(.02f,0,0));
            var left=Proxy(source,target,outfit,HumanBodyBones.LeftUpperArm);
            var right=Proxy(source,target,outfit,HumanBodyBones.RightUpperArm);
            var skin=Skin(outfit,new[]{left,right},new Vector3[3],
                new[]{One(0),One(1),new BoneWeight{boneIndex0=0,weight0=.75f,boneIndex1=1,weight1=.25f}});
            var mesh=skin.sharedMesh;
            Vector3 LocalPoint(Animator rig,HumanBodyBones role) =>
                skin.transform.InverseTransformPoint(target.transform.TransformPoint(
                    rig.transform.InverseTransformPoint(rig.GetBoneTransform(role).position)));
            var points=new[]{LocalPoint(source,HumanBodyBones.LeftLowerArm), LocalPoint(source,HumanBodyBones.RightLowerArm),
                skin.transform.InverseTransformPoint(target.transform.TransformPoint(new Vector3(0,1.6f,.02f)))};
            mesh.vertices=points;
            var deltaA=skin.transform.InverseTransformVector(target.transform.TransformVector(Vector3.left*.026f));
            var deltaB=skin.transform.InverseTransformVector(target.transform.TransformVector(Vector3.left*-.039f));
            mesh.AddBlendShapeFrame("任意两帧",35,new[]{deltaA,Vector3.zero,Vector3.zero},null,null);
            mesh.AddBlendShapeFrame("任意两帧",90,new[]{deltaB,Vector3.zero,Vector3.zero},null,null);
            skin.SetBlendShapeWeight(0,37);
            var plan=AuthorGenericFit.Prepare(source,target,outfit);
            var part=plan.Fit(skin);
            Own(part.Mesh);
            plan.BindExtras();
            part.Bind(skin);
            Near(part.Mesh.vertices[0],LocalPoint(target,HumanBodyBones.LeftLowerArm));
            Near(part.Mesh.vertices[1],LocalPoint(target,HumanBodyBones.RightLowerArm));
            Assert.That(part.Bones[0],Is.EqualTo(target.GetBoneTransform(HumanBodyBones.LeftUpperArm)));
            Assert.That(part.Bones[1],Is.EqualTo(target.GetBoneTransform(HumanBodyBones.RightUpperArm)));
            Assert.That(part.Mesh.GetBlendShapeFrameCount(0),Is.EqualTo(2));
            var actual=new Vector3[3];
            part.Mesh.GetBlendShapeFrameVertices(0,0,actual,null,null);
            Near(actual[0],deltaA*(.47f/.26f));
            part.Mesh.GetBlendShapeFrameVertices(0,1,actual,null,null);
            Near(actual[0],deltaB*(.47f/.26f));
            Assert.That(part.Mesh.GetBlendShapeFrameWeight(0,0),Is.EqualTo(35));
            Assert.That(part.Mesh.GetBlendShapeFrameWeight(0,1),Is.EqualTo(90));
            Assert.That(skin.GetBlendShapeWeight(0),Is.EqualTo(37));
            CollectionAssert.AreEqual(mesh.triangles,part.Mesh.triangles);
            CollectionAssert.AreEqual(mesh.uv,part.Mesh.uv);
            CollectionAssert.AreEqual(mesh.boneWeights,part.Mesh.boneWeights);
            CollectionAssert.AreEqual(mesh.vertices,points);
            for(int i=0;i<3;i++)
            {
                Near(part.Mesh.normals[i],mesh.normals[i]);
                Assert.That(Mathf.Abs(Vector3.Dot(part.Mesh.normals[i],part.Mesh.tangents[i])),Is.LessThan(1e-5f));
            }
        }

        [Test]
        public void PreservesGarmentOnlyBranchAndAnchorsItToTheCorrespondingTargetBone()
        {
            var src=AvatarRig("标A",.24f,.27f);
            var dst=AvatarRig("标B",.4f,.3f);
            var outfit=Child(dst.transform,"流苏衣装",Vector3.zero);
            var proxy=Proxy(src,dst,outfit,HumanBodyBones.LeftUpperArm);
            var extra=Child(proxy,"独立绳骨",new Vector3(-.12f,0,0));
            var skin=Skin(outfit,new[]{proxy,extra},new[]{Vector3.zero,Vector3.up,Vector3.forward},
                new[]{One(1),One(1),One(1)});
            var plan=AuthorGenericFit.Prepare(src,dst,outfit);
            var part=plan.Fit(skin);
            Own(part.Mesh);
            plan.BindExtras();
            part.Bind(skin);
            Assert.That(extra.parent,Is.EqualTo(proxy));
            Assert.That(skin.bones[1],Is.EqualTo(extra));
            Near(extra.position,dst.GetBoneTransform(HumanBodyBones.LeftUpperArm).position+Vector3.left*.2f);
            var constraint=proxy.GetComponent<ParentConstraint>();
            Assert.That(constraint && constraint.constraintActive,Is.True);
            Assert.That(constraint.GetSource(0).sourceTransform,Is.EqualTo(dst.GetBoneTransform(HumanBodyBones.LeftUpperArm)));

            var preview = Own(Object.Instantiate(dst.gameObject));
            var posedRig = preview.GetComponent<Animator>();
            var visible = preview.GetComponentInChildren<SkinnedMeshRenderer>();
            var posedAnchor = visible.bones[1].parent;
            var bind = posedAnchor.GetComponent<ParentConstraint>();
            var driver = posedRig.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            AuthorFitBuiltReview.SetPose(posedRig, dst, 2);
            Near(posedAnchor.position, driver.position + driver.rotation * bind.GetTranslationOffset(0));
            Assert.That(Quaternion.Angle(posedAnchor.rotation, driver.rotation * Quaternion.Euler(bind.GetRotationOffset(0))),
                Is.LessThan(.06f));
            Assert.That(Vector3.Distance(visible.bones[1].position, extra.position), Is.GreaterThan(.05f));
        }

        [Test]
        public void RefinesRemainingContactAfterTheCoarseFitAndProtectsTheNextLayer()
        {
            var rawRig = AvatarRig("草稿", .27f, .27f);
            var builtRig = AvatarRig("构建", .27f, .27f);
            SkinnedMeshRenderer Triangle(Animator rig, Vector3 p0, Vector3 p1, Vector3 p2)
            {
                var part = Skin(rig.transform, new[] { rig.transform }, new[] { p0, p1, p2 },
                    new[] { One(0), One(0), One(0) });
                part.transform.localPosition = Vector3.zero;
                part.sharedMesh.bindposes = new[] { Matrix4x4.identity };
                part.sharedMesh.normals = new[] { Vector3.forward, Vector3.forward, Vector3.forward };
                return part;
            }

            var a = new Vector3(-.015f, -.015f, -.002f);
            var b = new Vector3(.015f, -.015f, .001f);
            var c = new Vector3(0, .015f, .001f);
            var raw = Triangle(rawRig, a, b, c);
            var built = Triangle(builtRig, a, b, c);
            var rawBody = Triangle(rawRig, new Vector3(-.1f, -.1f, -.08f), new Vector3(.1f, -.1f, -.08f),
                new Vector3(0, .1f, -.08f));
            var body = Triangle(builtRig, new Vector3(-.1f, -.1f, 0f), new Vector3(.1f, -.1f, 0f),
                new Vector3(0, .1f, 0f));
            var before = AuthorMeshFold.Capture(raw.sharedMesh);
            var baseline = AuthorSurfaceIntersection.Check(built, -1, body, -1).CrossingPairs;
            Assert.That(baseline, Is.EqualTo(1));
            AuthorFitLimbClearance.Result Coarse() => new AuthorFitLimbClearance.Result
            {
                Mesh = Own(Object.Instantiate(raw.sharedMesh)), ProcessedMesh = Own(Object.Instantiate(built.sharedMesh)),
                Counts = new[] { baseline, baseline }
            };
            bool Refine(AuthorFitLimbClearance.Result result, params Renderer[] neighbours)
                => AuthorFitLimbClearance.Refine(result, before, rawRig, raw, rawBody, builtRig, built, body, neighbours, _ => { }, null);
            var accepted = Coarse();
            Assert.That(Refine(accepted), Is.True);
            Own(accepted.Mesh); Own(accepted.ProcessedMesh);
            CollectionAssert.AreEqual(new long[] { 0, 0 }, accepted.Counts);

            // Put a small piece of adjacent fabric through the candidate, above the original.
            var vertices = accepted.ProcessedMesh.vertices;
            var middle = (vertices[0] + vertices[1] + vertices[2]) / 3;
            var neighbour = Triangle(builtRig, middle + new Vector3(-.002f, -.002f, -.001f),
                middle + new Vector3(.002f, -.002f, -.001f), middle + new Vector3(0, .002f, .001f));
            Assert.That(AuthorSurfaceIntersection.Check(built, -1, neighbour, -1).CrossingPairs, Is.Zero);
            var fallback = Coarse();
            var coarseMesh = fallback.Mesh;
            Assert.That(Refine(fallback, neighbour), Is.False);
            Assert.That(fallback.Mesh, Is.SameAs(coarseMesh));
            CollectionAssert.AreEqual(before.Positions, raw.sharedMesh.vertices);
            CollectionAssert.AreEqual(before.Positions, built.sharedMesh.vertices);
        }

        [Test]
        public void DuplicateSourceBranchesRequireReviewBeforeWritingTheCandidate()
        {
            var src=AvatarRig("甲",.25f,.25f);
            var dst=AvatarRig("乙",.3f,.3f);
            var refArm=src.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            var a=Child(refArm,"纽扣骨",Vector3.up*.02f);
            var b=Child(refArm,"纽扣骨",Vector3.down*.02f);
            var body=src.gameObject.AddComponent<SkinnedMeshRenderer>();
            body.bones=new[]{a,b};
            var outfit=Child(dst.transform,"候选",Vector3.zero);
            var arm=Proxy(src,dst,outfit,HumanBodyBones.LeftUpperArm);
            var button=Child(arm,"纽扣骨",Vector3.zero);
            var skin=Skin(outfit,new[]{button},new[]{Vector3.zero,Vector3.up,Vector3.forward},new[]{One(0),One(0),One(0)});
            var original=skin.sharedMesh;
            var plan=AuthorGenericFit.Prepare(src,dst,outfit);
            var error=Assert.Throws<AuthorGenericFit.ReviewException>(()=>plan.Fit(skin));
            Assert.That(error.Message,Does.Contain("纽扣骨"));
            Assert.That(skin.sharedMesh,Is.SameAs(original));
            Assert.That(arm.GetComponent<ParentConstraint>(),Is.Null);
        }

        [Test]
        public void PrefersTheGarmentsHumanoidRolesWhenAllThreeSkeletonsUseIndependentNames()
        {
            var src=AvatarRig("源骨",.25f,.25f);
            var dst=AvatarRig("目标骨",.38f,.33f);
            var garment=AvatarRig("自定义衣装骨",.25f,.25f);
            garment.transform.SetParent(dst.transform,false);
            var arm=garment.GetBoneTransform(HumanBodyBones.RightUpperArm);
            var skin=Skin(garment.transform,new[]{arm},new[]{Vector3.zero,Vector3.up,Vector3.forward},
                new[]{One(0),One(0),One(0)});
            var plan=AuthorGenericFit.Prepare(src,dst,garment.transform);
            var part=plan.Fit(skin);
            Own(part.Mesh);
            plan.BindExtras();
            part.Bind(skin);
            Assert.That(skin.bones[0],Is.EqualTo(dst.GetBoneTransform(HumanBodyBones.RightUpperArm)));
        }

        [TestCase(true, true)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        public void FaceRolesOnAChestDecorationFollowTheChestOnlyWhenTheOutfitOwnsThem(bool belowNeck, bool ownedByDynamics)
        {
            var source = AvatarRig("source", .25f, .25f);
            var target = AvatarRig("target", .3f, .3f);
            var garment = AvatarRig("garment", .25f, .25f);
            var head = garment.GetBoneTransform(HumanBodyBones.Head);
            var chest = garment.GetBoneTransform(HumanBodyBones.Chest);
            var originalChest = chest.name;
            chest.name = source.GetBoneTransform(HumanBodyBones.Chest).name;
            if (belowNeck)
            {
                head.SetParent(chest, false);
                head.localPosition = Vector3.up * .12f;
            }
            var left = Child(head, "veiled-left-decoration", new Vector3(-.025f, .035f, .02f));
            var right = Child(head, "veiled-right-decoration", new Vector3(.025f, .035f, .02f));
            var jaw = Child(left, "end-decoration", new Vector3(-.02f, -.02f, .025f));
            var description = garment.avatar.humanDescription;
            var human = description.human.Where(b => !belowNeck || b.humanName != HumanTrait.BoneName[(int)HumanBodyBones.Neck]).ToList();
            for (int i = 0; i < human.Count; i++)
            {
                if (human[i].boneName != originalChest) continue;
                var entry = human[i];
                entry.boneName = chest.name;
                human[i] = entry;
            }
            HumanBone Map(HumanBodyBones role, Transform bone) =>
                new HumanBone { humanName = HumanTrait.BoneName[(int)role], boneName = bone.name,
                    limit = new HumanLimit { useDefaultValues = true } };
            human.Add(Map(HumanBodyBones.LeftEye, left));
            human.Add(Map(HumanBodyBones.RightEye, right));
            human.Add(Map(HumanBodyBones.Jaw, jaw));
            description.human = human.ToArray();
            description.skeleton = garment.GetComponentsInChildren<Transform>().Select(t =>
                new SkeletonBone { name = t.name, position = t.localPosition, rotation = t.localRotation, scale = t.localScale }).ToArray();
            var rig = Own(AvatarBuilder.BuildHumanAvatar(garment.gameObject, description));
            Assert.That(rig.isValid && rig.isHuman, Is.True);
            garment.avatar = rig;
            Assert.That(garment.GetBoneTransform(HumanBodyBones.Jaw), Is.SameAs(jaw));
            garment.transform.SetParent(target.transform, false);
            if (ownedByDynamics)
            {
                var type = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
                if (type == null) Assert.Ignore("This case needs the optional VRChat SDK.");
                left.gameObject.AddComponent(type);
                right.gameObject.AddComponent(type);
            }

            var garmentSkin = Skin(garment.transform, new[] { head, left, right, jaw },
                new[] { Vector3.zero, Vector3.up, Vector3.forward }, new[] { One(1), One(2), One(3) });
            var plan = AuthorGenericFit.Prepare(source, target, garment.transform);
            if (!belowNeck || !ownedByDynamics)
            {
                var error = Assert.Throws<AuthorGenericFit.ReviewException>(() => plan.Resolve(jaw));
                Assert.That(error.Message, Does.Contain("Jaw"));
                Assert.That(chest.GetComponent<ParentConstraint>(), Is.Null);
                return;
            }
            var part = plan.Fit(garmentSkin);
            Own(part.Mesh);
            plan.BindExtras();
            part.Bind(garmentSkin);
            Assert.That(garmentSkin.bones, Is.EqualTo(new[] { head, left, right, jaw }));
            Assert.That(part.RootBone, Is.SameAs(head));
            Assert.That(chest.GetComponent<ParentConstraint>().GetSource(0).sourceTransform,
                Is.SameAs(target.GetBoneTransform(HumanBodyBones.Chest)));
            Assert.That(head.GetComponent<ParentConstraint>(), Is.Null);
        }

        [TestCase(false,true)]
        [TestCase(true,true)]
        [TestCase(false,false)]
        public void KeepsAnUnpairedNativeBranchOnlyWhenTargetWeightsRuleOutACompetingBranch(bool competing, bool coversChest)
        {
            var src=AvatarRig("源丙",.25f,.25f);
            var dst=AvatarRig("目丁",.3f,.3f);
            var srcChest=src.GetBoneTransform(HumanBodyBones.Chest);
            var dstChest=dst.GetBoneTransform(HumanBodyBones.Chest);
            var local=new Vector3(.04f,.08f,.03f);
            var native=Child(srcChest,"只有源本体使用的支链",local);
            var points=new[]{Vector3.zero,Vector3.up,Vector3.forward};
            var weights=new[]{One(0),One(0),One(0)};
            Skin(src.transform,new[]{native},points,weights);
            var targetBone=competing ? Child(dstChest,"目标另一条受权链",local) :
                (coversChest ? dstChest : dst.GetBoneTransform(HumanBodyBones.Head));
            Skin(dst.transform,new[]{targetBone},points,weights);
            var outfit=Child(dst.transform,"独立衣装",Vector3.zero);
            var proxy=Proxy(src,dst,outfit,HumanBodyBones.Chest);
            var branch=Child(proxy,native.name,local);
            var skin=Skin(outfit,new[]{branch},points,weights);
            var plan=AuthorGenericFit.Prepare(src,dst,outfit);
            if (competing || !coversChest)
            {
                Assert.Throws<AuthorGenericFit.ReviewException>(()=>plan.Fit(skin));
                Assert.That(proxy.GetComponent<ParentConstraint>(),Is.Null);
                return;
            }
            var part=plan.Fit(skin);
            Own(part.Mesh);
            plan.BindExtras();
            part.Bind(skin);
            Assert.That(skin.bones[0],Is.EqualTo(branch));
            Assert.That(branch.parent,Is.EqualTo(proxy));
            Assert.That(proxy.GetComponent<ParentConstraint>().GetSource(0).sourceTransform,Is.EqualTo(dstChest));
        }
    }
}
