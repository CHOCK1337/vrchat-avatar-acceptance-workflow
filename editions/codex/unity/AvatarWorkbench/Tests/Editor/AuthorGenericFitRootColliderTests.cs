using NUnit.Framework;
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
