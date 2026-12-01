using NUnit.Framework;
using UnityEngine;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorFootCoverageTests
    {
        [Test] public void ClippingPlaneUsesTheAvatarFrameWithTiltAndUnevenScale()
        {
            var avatar = new GameObject("Avatar");
            var parent = new GameObject("Foot rig");
            var body = new GameObject("Skin");
            try
            {
                parent.transform.SetParent(avatar.transform, false);
                body.transform.SetParent(parent.transform, false);
                avatar.transform.position = new Vector3(2,1,4);
                avatar.transform.rotation = Quaternion.Euler(13,25,7);
                parent.transform.localScale = new Vector3(.8f,1.2f,1.8f);
                body.transform.localRotation = Quaternion.Euler(47,11,3);
                body.transform.localPosition = new Vector3(-.1f,.8f,.2f);
                AuthorFootCoverage.Plane(avatar.transform,body.transform,.14f,out var center,out var normal);
                foreach (float y in new[] { .08f,.22f })
                {
                    var point = avatar.transform.TransformPoint(new Vector3(.13f,y,.22f));
                    float sign = Vector3.Dot(normal,body.transform.InverseTransformPoint(point)-center);
                    Assert.That(sign>0,Is.EqualTo(y<.14f));
                }
            }
            finally { Object.DestroyImmediate(avatar); }
        }

        [Test] public void BakedVerticesUseThePlaneUnderNonuniformScaleAndBoneMotion()
        {
            var avatar = new GameObject("Avatar");
            var source = new Mesh();
            var baked = new Mesh();
            try
            {
                var rig = new GameObject("Rig").transform;
                rig.SetParent(avatar.transform, false);
                rig.localScale = new Vector3(.6f, 2f, 1.4f);
                var part = new GameObject("Skin").transform;
                part.SetParent(rig, false);
                part.localRotation = Quaternion.Euler(35, 12, 0);
                var bone = new GameObject("Foot bone").transform;
                bone.SetParent(part, false);
                var points = new[] { Vector3.zero, new Vector3(.18f, .43f, .27f), Vector3.right };
                source.vertices = points;
                var weight = new BoneWeight { boneIndex0 = 0, weight0 = 1 };
                source.boneWeights = new[] { weight, weight, weight };
                source.bindposes = new[] { Matrix4x4.identity };
                source.triangles = new[] { 0, 1, 2 };
                var renderer = part.gameObject.AddComponent<SkinnedMeshRenderer>();
                renderer.bones = new[] { bone };
                renderer.rootBone = bone;
                renderer.sharedMesh = source;
                bone.localPosition = new Vector3(0, -.04f, .013f);
                renderer.BakeMesh(baked, true);
                AuthorFootCoverage.Plane(avatar.transform, part, .16f, out var center, out var normal);
                var vertices = baked.vertices;
                for (int i = 0; i < points.Length; i++)
                {
                    bool below = avatar.transform.InverseTransformPoint(bone.TransformPoint(points[i])).y < .16f;
                    Assert.That(Vector3.Dot(normal, vertices[i] - center) > 0, Is.EqualTo(below));
                }
            }
            finally
            {
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(baked);
                Object.DestroyImmediate(source);
            }
        }

        [TestCase("Assets/../Boots.prefab")]
        [TestCase("Assets/AvatarWorkbenchAuthor/Staging/Boots.prefab")]
        [TestCase("Assets/AvatarWorkbenchAuthor/Generated/Boots.prefab")]
        public void DerivedOutfitMustHaveItsOwnPersistentPath(string path)
        {
            Assert.Throws<System.ArgumentException>(()=>AuthorFootCoverage.ValidateDestination(path));
        }
    }
}
