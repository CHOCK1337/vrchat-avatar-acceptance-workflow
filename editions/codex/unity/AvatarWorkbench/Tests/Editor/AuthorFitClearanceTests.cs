using NUnit.Framework;
using UnityEngine;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorFitClearanceTests
    {
        [Test]
        public void SurfaceQueryUsesFaceInteriorAndAuthoredOutside()
        {
            var v = new[] { new Vector3(-1,-1,0), new Vector3(0,1,0), new Vector3(1,-1,0) };
            var n = new[] { Vector3.forward, Vector3.forward, Vector3.forward };
            // A large face deliberately has no vertices near the sample point, and opposite winding.
            var surface = new AuthorFitBodySurface(v, n, new[] { new[] { 0,1,2 } }, .04f);
            Assert.IsTrue(surface.Nearest(new Vector3(.1f,.1f,-.012f), .04f, out var inside, out var normal));
            Assert.That(inside, Is.EqualTo(-.012f).Within(1e-5f));
            Assert.That(Vector3.Dot(normal,Vector3.forward), Is.GreaterThan(.999f));
            Assert.IsTrue(surface.Nearest(new Vector3(.1f,.1f,.018f), .04f, out var outside, out _));
            Assert.That(outside, Is.EqualTo(.018f).Within(1e-5f));
            Assert.IsFalse(surface.Nearest(new Vector3(.1f,.1f,.12f), .04f, out _, out _));
        }

        [Test]
        public void LocalCorrectionTransportsShadingAndKeepsAuthoredShapeFrames()
        {
            var mesh = new Mesh();
            try
            {
                var basis = new[] { Vector3.zero, Vector3.right, Vector3.up };
                var faces = new[] { 0,1,2 };
                mesh.vertices = basis; mesh.triangles = faces;
                mesh.normals = new[] { Vector3.forward, Vector3.forward, Vector3.forward };
                var t = new Vector4(1,0,0,-1);
                mesh.tangents = new[] { t,t,t };
                var d = new[] { Vector3.forward * .01f, Vector3.forward * .01f, Vector3.forward * .01f };
                mesh.AddBlendShapeFrame("Gather",42f,d,new Vector3[3],new Vector3[3]);
                var next = new[] { Vector3.zero, Vector3.right, Vector3.forward };
                mesh.vertices = next;
                AuthorFitShading.Transport(mesh,basis,next,faces);
                Assert.That(Vector3.Dot(mesh.normals[0],Vector3.down),Is.GreaterThan(.9999f));
                Assert.AreEqual(-1,mesh.tangents[0].w);
                Assert.AreEqual(1,mesh.blendShapeCount);
                Assert.AreEqual("Gather",mesh.GetBlendShapeName(0));
                Assert.AreEqual(42f,mesh.GetBlendShapeFrameWeight(0,0));
                var actual = new Vector3[3];
                mesh.GetBlendShapeFrameVertices(0,0,actual,null,null);
                CollectionAssert.AreEqual(d,actual);
                CollectionAssert.AreEqual(faces,mesh.triangles);
            }
            finally { Object.DestroyImmediate(mesh); }
        }
    }
}
