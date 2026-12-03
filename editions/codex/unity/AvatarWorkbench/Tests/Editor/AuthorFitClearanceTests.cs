using System;
using System.Collections.Generic;
using System.Linq;
using Object = UnityEngine.Object;
using NUnit.Framework;
using UnityEngine;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorFitClearanceTests
    {
        [Test]
        public void ShapeClearancePreservesNeutralAndUnrelatedFrames()
        {
            var source = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
            source.RecalculateNormals();
            var target = Object.Instantiate(source);
            try
            {
                var half = new[] { Vector3.zero, Vector3.zero, Vector3.forward * .125f };
                var full = half.Select(v => v * 2).ToArray();
                var zeros = new Vector3[3];
                var unrelated = new[] { Vector3.up * .25f, Vector3.zero, Vector3.left * .25f };
                var normals = new[] { Vector3.zero, Vector3.left * .125f, Vector3.zero };
                var tangents = new[] { Vector3.zero, Vector3.zero, Vector3.up * .125f };
                source.AddBlendShapeFrame("Driven", 50, half, zeros, zeros);
                source.AddBlendShapeFrame("Driven", 100, full, zeros, zeros);
                source.AddBlendShapeFrame("Unrelated", 100, unrelated, normals, tangents);
                var offsets = new[] { Vector3.forward * .25f, Vector3.zero, Vector3.zero };

                AuthorFitShading.WriteShapeOffsets(source, target, 0, offsets, true);

                CollectionAssert.AreEqual(source.vertices, target.vertices);
                CollectionAssert.AreEqual(source.normals, target.normals);
                CollectionAssert.AreEqual(source.triangles, target.triangles);
                Assert.That(target.GetBlendShapeName(1), Is.EqualTo("Unrelated"));
                Assert.That(target.GetBlendShapeFrameCount(0), Is.EqualTo(2));
                var d = new Vector3[3];
                var n = new Vector3[3];
                var t = new Vector3[3];
                target.GetBlendShapeFrameVertices(0, 0, d, n, t);
                Assert.That(target.GetBlendShapeFrameWeight(0, 0), Is.EqualTo(50));
                CollectionAssert.AreEqual(half.Select((v, i) => v + offsets[i] * .5f), d);
                target.GetBlendShapeFrameVertices(0, 1, d, n, t);
                Assert.That(target.GetBlendShapeFrameWeight(0, 1), Is.EqualTo(100));
                CollectionAssert.AreEqual(full.Select((v, i) => v + offsets[i]), d);
                target.GetBlendShapeFrameVertices(1, 0, d, n, t);
                CollectionAssert.AreEqual(unrelated, d);
                CollectionAssert.AreEqual(normals, n);
                CollectionAssert.AreEqual(tangents, t);
            }
            finally
            {
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(source);
            }
        }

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

        [TestCase(true, false)]
        [TestCase(false, false)]
        [TestCase(false, true)]
        public void LayerConflictsInOnePoseRollBackWithoutDroppingBodyRelief(bool independentRelief, bool partialRelief)
        {
            var avatar = new GameObject("Review");
            var meshes = new List<Mesh>();
            try
            {
                MeshRenderer Surface(string name, params Vector3[] points)
                {
                    var piece = new GameObject(name);
                    piece.transform.SetParent(avatar.transform, false);
                    var mesh = new Mesh { vertices = points, triangles = Enumerable.Range(0, points.Length).ToArray() };
                    meshes.Add(mesh);
                    piece.AddComponent<MeshFilter>().sharedMesh = mesh;
                    return piece.AddComponent<MeshRenderer>();
                }
                Vector3[] Patch(float x) => new[] { new Vector3(x, 0, 0), new Vector3(x+1, 0, 0), new Vector3(x, 0, 1) };
                Vector3[] Cross(float x, float y) => new[]
                {
                    new Vector3(x, y-.25f, -.2f), new Vector3(x, y+.25f, -.2f), new Vector3(x, y+.1f, .85f)
                };

                var fabric = independentRelief ? Patch(0).Concat(Patch(3)).ToArray() : Patch(0);
                var garment = Surface("Inner", fabric);
                var body = Surface("Body", independentRelief ? Cross(.4f, 0).Concat(Cross(3.4f, 0)).ToArray() : Cross(.4f, 0));
                var layer = Surface("Outer", Cross(.35f, partialRelief ? .58f : .28f));
                var mesh = meshes[0];
                var initial = AuthorMeshFold.Capture(mesh);
                var proposed = fabric.Select(p => p + Vector3.up * (partialRelief ? .6f : .38f)).ToArray();
                void Poses(Action sample)
                {
                    try
                    {
                        layer.transform.localPosition = Vector3.up;
                        sample();
                        layer.transform.localPosition = Vector3.zero;
                        sample();
                    }
                    finally { layer.transform.localPosition = Vector3.zero; }
                }
                Assert.That(AuthorSurfaceIntersection.Check(garment, -1, body, -1).CrossingPairs, Is.EqualTo(independentRelief ? 2 : 1));
                mesh.vertices = proposed;
                Assert.That(AuthorSurfaceIntersection.Check(garment, -1, body, -1).CrossingPairs, Is.Zero);
                Assert.That(AuthorSurfaceIntersection.Check(garment, -1, layer, -1).CrossingPairs, Is.EqualTo(1));

                var repaired = AuthorFitLayerClearance.KeepImprovement(garment, mesh, new Renderer[] { body, layer },
                    Poses, initial, proposed, mesh.triangles, null);
                Assert.That(repaired.Conflicts, Is.EqualTo(new Renderer[] { layer }));
                Assert.That(repaired.AdjustedVertices, Is.EqualTo(3));
                Assert.That(AuthorSurfaceIntersection.Check(garment, -1, layer, -1).CrossingPairs, Is.Zero);
                if (partialRelief)
                {
                    Assert.That(repaired.BodyCounts, Is.EqualTo(new long[] { 0, 0 }));
                    Assert.That(mesh.vertices, Is.EqualTo(fabric.Select(p => p + Vector3.up * .3f)));
                }
                else if (independentRelief)
                {
                    Assert.That(repaired.BodyCounts, Is.EqualTo(new long[] { 1, 1 }));
                    Assert.That(mesh.vertices, Is.EqualTo(fabric.Take(3).Concat(proposed.Skip(3))));
                }
                else
                {
                    Assert.That(repaired.BodyCounts, Is.Null);
                    Assert.That(mesh.vertices, Is.EqualTo(fabric));
                }
            }
            finally
            {
                Object.DestroyImmediate(avatar);
                foreach (var mesh in meshes) Object.DestroyImmediate(mesh);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PairedClearanceRejectsContactTransferredToEitherClothingLayer(bool differentOrigins)
        {
            var root = new GameObject("Review");
            var meshes = new List<Mesh>();
            try
            {
                MeshRenderer Layer(string name, params Vector3[] vertices)
                {
                    var part = new GameObject(name);
                    part.transform.SetParent(root.transform, false);
                    var mesh = new Mesh { vertices = vertices, triangles = new[] { 0, 1, 2 } };
                    meshes.Add(mesh);
                    part.AddComponent<MeshFilter>().sharedMesh = mesh;
                    return part.AddComponent<MeshRenderer>();
                }
                Vector3 At(float x, float y, float z) => new Vector3(x, y, z);
                var inner = Layer("Inner", At(0, 0, 0), At(1, 0, 0), At(0, 0, 1));
                var outer = Layer("Outer", At(.35f, .13f, -.2f), At(.35f, .63f, -.2f), At(.35f, .48f, .85f));
                var body = Layer("Body", At(.4f, -.25f, -.2f), At(.4f, .25f, -.2f), At(.4f, .1f, .85f));
                var fastener = Layer("Fastener", At(0, 1.04f, 0), At(1, 1.04f, 0), At(0, 1.04f, 1));
                if (differentOrigins)
                {
                    var offset = new Vector3(.125f, -.0625f, .25f);
                    root.transform.position = new Vector3(118.5f, 5f, -220f);
                    outer.transform.localPosition = offset;
                    meshes[1].vertices = meshes[1].vertices.Select(p => p - offset).ToArray();
                }
                var a = meshes[0].vertices;
                var b = meshes[1].vertices;
                var frame = new AuthorFitPairPatch.Frame(inner, outer, new Renderer[] { body, fastener });
                Assert.That(frame.First[0], Is.EqualTo(1));
                Assert.That(frame.Pair, Is.Zero);

                meshes[0].vertices = a.Select(p => p + Vector3.up * .38f).ToArray();
                var leading = frame.CaptureFirst(improveBody: true);
                Assert.That(frame.Review(leading, out _, out _, out long rejectedPair), Is.False, "Moving only the inner layer creates a new crossing.");
                Assert.That(rejectedPair, Is.EqualTo(1));
                meshes[1].vertices = b.Select(p => p + Vector3.up * .38f).ToArray();
                Assert.That(frame.Review(leading, out long innerBody, out long outerBody, out long pair), Is.True);
                Assert.That(new[] { innerBody, outerBody, pair }, Is.EqualTo(new long[] { 0, 0, 0 }));

                meshes[1].vertices = b.Select(p => p + Vector3.up * .7f).ToArray();
                Assert.That(frame.Review(leading, out _, out _, out _), Is.False, "The follower may not push into the fastener.");
            }
            finally
            {
                Object.DestroyImmediate(root);
                foreach (var mesh in meshes) Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void PerspectiveDepthIsInterpolatedAndNearestTriangleWins()
        {
            var points = new[]
            {
                new Vector3(0, 0, 1), new Vector3(2, 0, 2), new Vector3(0, 2, 2),
                new Vector3(0, 0, 3), new Vector3(2, 0, 3), new Vector3(0, 2, 3)
            };
            var nearestFace = new int[4];
            var depth = AuthorFitVisibleSkin.Rasterize(points, new[] { 3, 5, 4, 0, 1, 2 }, new RectInt(0, 0, 2, 2), nearestFace);
            Assert.That(depth[0], Is.EqualTo(4f / 3).Within(1e-5f));
            Assert.That(nearestFace[0], Is.EqualTo(3));
            Assert.That(depth[3], Is.EqualTo(float.PositiveInfinity));
        }

        [Test]
        public void VisibilityRegionFollowsBothContactsWhenOnlyOneLimbMoves()
        {
            var region = new RectInt(20, 20, 40, 24);
            var frame = new Vector2Int(90, 70);
            var moving = new[] { Vector2.zero, new Vector2(-8.25f, 30f) };
            Assert.That(AuthorFitVisibleSkin.FollowRegion(region, frame, moving),
                Is.EqualTo(new RectInt(11, 20, 49, 50)));
            Assert.That(AuthorFitVisibleSkin.FollowRegion(region, frame, new[] { Vector2.up * 100 }).height, Is.Zero);
        }

        [Test]
        public void VisibleContactRegionsFollowWeldedLegPiecesIndependently()
        {
            Vector3[] vertices = {
                Vector3.zero, Vector3.up, Vector3.right, Vector3.zero, Vector3.left,
                Vector3.right * 3, Vector3.right * 4, Vector3.right * 3 + Vector3.up
            };
            int[] faces = { 0, 1, 2, 3, 4, 1, 5, 6, 7 };
            var left = new Bounds(Vector3.zero, Vector3.one);
            var right = new Bounds(Vector3.right * 3, Vector3.one);
            var owner = AuthorFitLocalPatch.AreasByIsland(vertices, faces,
                new[] { (0, left), (3, new Bounds(Vector3.up, Vector3.one)), (6, right) }, out var regions);
            Assert.That(regions.Count, Is.EqualTo(2));
            Assert.That(owner[3], Is.EqualTo(owner[0]));
            Assert.That(owner[6], Is.Not.EqualTo(owner[0]));
            Assert.That(regions[owner[0]].max.y, Is.EqualTo(1.5f));
            Assert.That(regions[owner[6]], Is.EqualTo(right));
        }

        [Test]
        public void CuffContactAxisFollowsSkinWeightsEvenWhenAnotherLimbIsCloser()
        {
            var root = new GameObject("Avatar");
            var mesh = new Mesh();
            try
            {
                Transform Joint(Transform parent, Vector3 offset)
                {
                    var node = new GameObject("Joint").transform;
                    node.SetParent(parent, false);
                    node.localPosition = offset;
                    return node;
                }
                var forearm = Joint(root.transform, Vector3.zero);
                var wrist = Joint(forearm, Vector3.right);
                var otherForearm = Joint(root.transform, Vector3.forward);
                var otherWrist = Joint(otherForearm, Vector3.up);
                var bones = new[] { forearm, otherForearm, root.transform };
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                mesh.bindposes = Enumerable.Repeat(Matrix4x4.identity, bones.Length).ToArray();
                mesh.boneWeights = new[] {
                    new BoneWeight { boneIndex0 = 0, weight0 = 1f },
                    new BoneWeight { boneIndex0 = 1, weight0 = 1f },
                    new BoneWeight { boneIndex0 = 2, weight0 = 1f },
                };
                var limbs = new[] { (forearm, wrist), (otherForearm, otherWrist) };
                Assert.That(AuthorFitSectionClearance.ContactAxis(limbs, mesh, bones, otherWrist.position,
                    new[] { 0 }), Is.EqualTo(Vector3.right));
                Assert.That(AuthorFitSectionClearance.ContactAxis(limbs, mesh, bones, otherWrist.position,
                    new[] { 2 }), Is.EqualTo(Vector3.zero));
            }
            finally
            {
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void TransparentColorDifferenceOnlyCountsWhereSkinIsBeforeNearbyCloth()
        {
            var body = new[] { 1f, 1f, 1f, 1f, 1f };
            var cloth = new[] { 1.004f, .998f, 1.05f, 1.002f, float.PositiveInfinity };
            var visiblyChanged = new Color32(255, 76, 31, 210);
            var mask = new[] { visiblyChanged, visiblyChanged, visiblyChanged, default, visiblyChanged };
            Assert.That(AuthorFitVisibleSkin.ConfirmNearSkin(body, cloth, mask, .012f),
                Is.EqualTo(new[] { true, false, false, false, false }));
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
