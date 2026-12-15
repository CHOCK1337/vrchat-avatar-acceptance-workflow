using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorGenericFitRootColliderTests
    {
        [Test]
        public void AcceptsAColliderAtTheOnlyMappedSkeletonContainer()
        {
            var garment = new GameObject("Candidate");
            try
            {
                Transform Child(Transform parent)
                {
                    var child = new GameObject("Node").transform;
                    child.SetParent(parent, false);
                    return child;
                }
                var armature = Child(garment.transform);
                var hips = Child(armature);
                var other = Child(garment.transform);
                armature.localScale = Vector3.one * .01f;
                var original = armature.localToWorldMatrix;
                Assert.That(AuthorGenericFit.Plan.IsRigidSkeletonAncestor(garment.transform, armature, new[] { hips }), Is.True);
                Assert.That(AuthorGenericFit.Plan.IsRigidSkeletonAncestor(garment.transform, other, new[] { hips }), Is.False);
                Assert.That(AuthorGenericFit.Plan.IsRigidSkeletonAncestor(garment.transform, hips, new[] { hips }), Is.False);
                Assert.That(AuthorGenericFit.Plan.IsRigidSkeletonAncestor(garment.transform, garment.transform, new[] { hips }), Is.False);
                Assert.That(AuthorGenericFit.Plan.IsRigidSkeletonAncestor(garment.transform, armature, new[] { hips, Child(other) }), Is.False);
                Assert.That(armature.localToWorldMatrix, Is.EqualTo(original));
            }
            finally { Object.DestroyImmediate(garment); }
        }

        [Test]
        public void WardrobeCanTurnOffPhysicsThatALocalMenuOnlyDisables()
        {
            var physBone = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            var objectToggle = AuthorBridge.Ma("ModularAvatarObjectToggle");
            if (physBone == null || objectToggle == null) Assert.Ignore("Requires the SDK and Modular Avatar.");
            var avatar = new GameObject("Avatar");
            try
            {
                GameObject Child(Transform parent, string name)
                {
                    var node = new GameObject(name);
                    node.transform.SetParent(parent, false);
                    return node;
                }

                var garment = Child(avatar.transform, "Coat");
                var accessory = Child(garment.transform, "Accessory");
                Child(accessory.transform, "Surface").AddComponent<MeshRenderer>();
                var offOnly = Child(accessory.transform, "Ribbon");
                var localEnable = Child(accessory.transform, "OtherVariant");
                offOnly.AddComponent(physBone);
                localEnable.AddComponent(physBone);
                localEnable.SetActive(false);
                AuthorBridge.InstallWardrobeToggle(accessory, "Accessory", new[] { offOnly, localEnable });

                using (var data = new SerializedObject(accessory.GetComponentInChildren(objectToggle, true)))
                {
                    var entries = data.FindProperty("m_objects");
                    for (int i = 0; i < entries.arraySize; i++)
                    {
                        var entry = entries.GetArrayElementAtIndex(i);
                        var target = entry.FindPropertyRelative("Object").FindPropertyRelative("targetObject");
                        if (target.objectReferenceValue == localEnable) entry.FindPropertyRelative("Active").boolValue = true;
                    }
                    data.ApplyModifiedPropertiesWithoutUndo();
                }

                var report = new AuthorGarmentFitBuild.FitReport();
                Assert.That(AuthorGarmentFitBuild.OwnedPhysicsHosts(avatar, garment, report), Is.EqualTo(new[] { offOnly }));
                Assert.That(report.physicsMenuManaged, Is.EqualTo(1));
                Assert.That(report.physicsMenuReview, Is.EqualTo(1));
                Assert.That(localEnable.activeSelf, Is.False);
            }
            finally { Object.DestroyImmediate(avatar); }
        }

        [Test]
        public void WardrobeCanTurnOffLocalParticlesWithTheirPhysicsHost()
        {
            var physBone = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            if (physBone == null || AuthorBridge.Ma("ModularAvatarObjectToggle") == null)
                Assert.Ignore("Requires the SDK and Modular Avatar.");
            var avatar = new GameObject("Avatar");
            try
            {
                var garment = new GameObject("Outfit");
                garment.transform.SetParent(avatar.transform, false);
                var trail = new GameObject("Own Tail");
                trail.transform.SetParent(garment.transform, false);
                trail.AddComponent(physBone);
                var emitter = new GameObject("Own Particles");
                emitter.transform.SetParent(trail.transform, false);
                emitter.AddComponent<ParticleSystem>();

                var audio = new GameObject("Audio Attachment");
                audio.transform.SetParent(garment.transform, false);
                audio.AddComponent(physBone);
                audio.AddComponent<AudioSource>();
                var report = new AuthorGarmentFitBuild.FitReport();
                Assert.That(AuthorGarmentFitBuild.OwnedPhysicsHosts(avatar, garment, report), Is.EqualTo(new[] { trail }));
                Assert.That(report.physicsMenuManaged, Is.EqualTo(1));
                Assert.That(report.physicsMenuReview, Is.EqualTo(1));
            }
            finally { Object.DestroyImmediate(avatar); }
        }

        [Test]
        public void WardrobeOwnsLocalAccessoryAnimationOnlyWhileItsBonesAreClothingPrivate()
        {
            var physics = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            var toggle = AuthorBridge.Ma("ModularAvatarObjectToggle");
            if (physics == null || toggle == null) Assert.Ignore("Requires the SDK and Modular Avatar.");
            var avatar = new GameObject("Avatar");
            var clip = new AnimationClip();
            var machine = new AnimatorStateMachine();
            var controller = new AnimatorController();
            try
            {
                GameObject Child(GameObject parent, string name)
                {
                    var result = new GameObject(name);
                    result.transform.SetParent(parent.transform, false);
                    return result;
                }
                var outfit = Child(avatar, "Outfit");
                var host = Child(outfit, "Clock bones");
                var driven = Child(host, "Spindle");
                var ribbon = Child(host, "Ribbon");
                ribbon.AddComponent(physics);
                var mesh = Child(outfit, "Clock mesh").AddComponent<SkinnedMeshRenderer>();
                mesh.bones = new[] { driven.transform };
                clip.SetCurve("Spindle", typeof(Transform), "localEulerAnglesRaw.z", AnimationCurve.Linear(0f, 0f, 1f, 90f));
                var state = machine.AddState("Turn");
                state.motion = clip;
                machine.defaultState = state;
                controller.layers = new[] { new AnimatorControllerLayer { name = "Base Layer", stateMachine = machine } };
                host.AddComponent<Animator>().runtimeAnimatorController = controller;

                var report = new AuthorGarmentFitBuild.FitReport();
                var physicsHosts = AuthorGarmentFitBuild.OwnedPhysicsHosts(avatar, outfit, report);
                Assert.That(physicsHosts, Is.EqualTo(new[] { ribbon }));
                Assert.That(AuthorGarmentFitBuild.OwnedAnimationHosts(avatar, outfit, physicsHosts, report), Is.EqualTo(new[] { host }));

                var outside = Child(avatar, "Body").AddComponent<SkinnedMeshRenderer>();
                outside.bones = new[] { driven.transform };
                Assert.That(AuthorGarmentFitBuild.OwnedAnimationHosts(avatar, outfit, physicsHosts, report), Is.Empty);
                outside.bones = System.Array.Empty<Transform>();
                controller.AddParameter("LocalSequence", AnimatorControllerParameterType.Bool);
                Assert.That(AuthorGarmentFitBuild.OwnedAnimationHosts(avatar, outfit, physicsHosts, report), Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(controller);
                foreach (var state in machine.states) Object.DestroyImmediate(state.state);
                Object.DestroyImmediate(machine);
                Object.DestroyImmediate(clip);
            }
        }

        [Test]
        public void AcceptsOnlyALeafAtTheVerifiedSkeletonRootWithoutChangingItsPose()
        {
            var garment=new GameObject("Candidate");
            try
            {
                Transform Child(Transform parent)
                {
                    var node=new GameObject("Arbitrary helper").transform;
                    node.SetParent(parent,false);
                    return node;
                }
                var armature=Child(garment.transform);
                var hips=Child(armature);
                var ground=Child(armature);
                ground.localPosition=new Vector3(0,-.04f,.02f);
                ground.localScale=new Vector3(.8f,1.2f,.7f);
                var before=ground.localToWorldMatrix;
                Assert.That(AuthorGenericFit.Plan.IsRigidRootSibling(garment.transform,ground,new[]{hips}),Is.True);
                Assert.That(ground.localToWorldMatrix,Is.EqualTo(before));
                Assert.That(AuthorGenericFit.Plan.IsRigidRootSibling(garment.transform,ground,new[]{hips,Child(armature)}),Is.False);
                Assert.That(AuthorGenericFit.Plan.IsRigidRootSibling(garment.transform,Child(hips),new[]{hips}),Is.False);
                Assert.That(AuthorGenericFit.Plan.IsRigidRootSibling(garment.transform,Child(Child(armature)),new[]{hips}),Is.False);
                Child(ground);
                Assert.That(AuthorGenericFit.Plan.IsRigidRootSibling(garment.transform,ground,new[]{hips}),Is.False);
            }
            finally { Object.DestroyImmediate(garment); }
        }
    }
}
