using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorSurfaceIntersectionTests
    {
        readonly List<Mesh> owned = new List<Mesh>();
        GameObject root;
        static readonly Vector3[] Flat = { new Vector3(-1, -1, 0), new Vector3(1, -1, 0), new Vector3(0, 1, 0) };
        static readonly Vector3[] Cross = { new Vector3(0, -.6f, -1), new Vector3(0, -.6f, 1), new Vector3(0, .6f, 0) };

        [SetUp] public void Open() { root = new GameObject("Surface test"); }
        [TearDown] public void Close()
        {
            Object.DestroyImmediate(root);
            foreach (var mesh in owned) Object.DestroyImmediate(mesh);
            owned.Clear();
        }

        GameObject Child(string name, Transform parent)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go;
        }

        Mesh Triangle(Vector3[] vertices)
        {
            var mesh = new Mesh { vertices = vertices, triangles = new[] { 0, 1, 2 } };
            owned.Add(mesh);
            return mesh;
        }

        MeshRenderer Part(Vector3[] vertices, Transform parent = null)
        {
            var go = Child("Surface", parent ? parent : root.transform);
            go.AddComponent<MeshFilter>().sharedMesh = Triangle(vertices);
            return go.AddComponent<MeshRenderer>();
        }

        [Test] public void SlotFilterAndWorldLineReferToTheCrossingTriangles()
        {
            var a = Part(Flat);
            var b = Part(Cross);
            var mesh = b.GetComponent<MeshFilter>().sharedMesh;
            var points = new List<Vector3>(Cross);
            foreach (var p in Cross) points.Add(p + Vector3.right * 2);
            mesh.vertices = points.ToArray();
            mesh.subMeshCount = 2;
            mesh.SetTriangles(new[] { 3, 4, 5 }, 0);
            mesh.SetTriangles(new[] { 0, 1, 2 }, 1);
            root.transform.SetPositionAndRotation(new Vector3(8, 3, -4), Quaternion.Euler(18, 34, 61));
            root.transform.localScale = new Vector3(-2, .4f, 3);
            var result = AuthorSurfaceIntersection.Check(a, -1, b, -1);
            Assert.That(result.CrossingPairs, Is.EqualTo(1));
            var hit = result.Samples[0];
            Assert.That(hit.SecondSlot, Is.EqualTo(1));
            Assert.That(hit.FirstTriangle, Is.Zero);
            Assert.That((hit.WorldPoint - root.transform.position).magnitude, Is.LessThan(.00001f));
            Assert.That(Vector3.Distance(hit.WorldStart, hit.WorldEnd), Is.EqualTo(.48f).Within(.00001f));
            Assert.That(AuthorSurfaceIntersection.Check(a, -1, b, 0).CrossingPairs, Is.Zero);
            Assert.That(AuthorSurfaceIntersection.Check(b, 1, a, 0).CrossingPairs, Is.EqualTo(1));
        }

        MeshRenderer DisconnectedTriangles(Vector3[] triangle, List<Vector3> centers)
        {
            var renderer = Part(triangle);
            var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
            var points = new Vector3[centers.Count * 3];
            var indices = new int[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                points[i] = centers[i / 3] + triangle[i % 3] * .0002f;
                indices[i] = i;
            }
            mesh.vertices = points;
            mesh.triangles = indices;
            return renderer;
        }

        [Test]
        public void EditedLayerCountsAgreeWithFullScanAfterTheContactMoves()
        {
            var cloth = Part(Flat);
            var body = Part(Cross);
            var mesh = cloth.GetComponent<MeshFilter>().sharedMesh;
            var offset = Vector3.right * 3;
            mesh.vertices = Flat.Concat(Flat.Select(p => p + offset)).ToArray();
            mesh.subMeshCount = 2;
            mesh.SetTriangles(new[] { 0, 1, 2 }, 0);
            mesh.SetTriangles(new[] { 3, 4, 5 }, 1);
            root.transform.SetPositionAndRotation(new Vector3(18, 4, -8), Quaternion.Euler(10, 20, 30));
            var mask = new[] { new[] { false }, new[] { true } };

            void Compare(long expected)
            {
                var all = AuthorSurfaceIntersection.ContactCountsByFace(cloth, body);
                var edited = AuthorSurfaceIntersection.EditedLayerContacts(cloth, body, mask);
                Assert.That(edited.Values.Sum(), Is.EqualTo(expected));
                CollectionAssert.AreEquivalent(all.Where(face => mask[face.Key.Slot][face.Key.Triangle]), edited);
            }
            Compare(0);
            body.transform.localPosition = offset;
            Compare(1);
        }

        [Test]
        public void NearbyMotionCountsMatchSeparateSurfaceChecksInLayerOrder()
        {
            var cloth = Part(Flat);
            var mesh = cloth.GetComponent<MeshFilter>().sharedMesh;
            mesh.vertices = Flat.Concat(Cross).ToArray();
            mesh.triangles = new[] { 0, 1, 2, 3, 4, 5 };
            var far = Part(Cross);
            far.transform.localPosition = Vector3.right * 10;
            var neighbors = new[] { Part(Cross), far, Part(Flat) };
            root.transform.SetPositionAndRotation(new Vector3(8, 3, -4), Quaternion.Euler(18, 34, 61));
            root.transform.localScale = new Vector3(-2, .4f, 3);

            var nearby = AuthorSurfaceIntersection.CheckNearbyLayersAsync(cloth, neighbors, CancellationToken.None)
                .GetAwaiter().GetResult();

            Assert.That(nearby.Self, Is.EqualTo(1));
            CollectionAssert.AreEqual(new long[] { 1, 0, 1 }, nearby.Neighbors);
            CollectionAssert.AreEqual(neighbors.Select(layer => AuthorSurfaceIntersection.Check(cloth, -1, layer, -1).CrossingPairs),
                nearby.Neighbors);
        }

        [Test]
        public void ContactAreaKeepsAllCrossingFacesBeyondTheDisplaySampleLimit()
        {
            var centers = Enumerable.Range(0, 75).Select(i => new Vector3(-.3f + .001f * i, 0, 0)).ToList();
            var first = DisconnectedTriangles(Flat, centers);
            var second = DisconnectedTriangles(Cross, centers);
            var frame = AuthorSurfaceIntersection.CheckMotionAsync(first, -1, second, -1, null, CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert.That(frame.Samples.Count, Is.EqualTo(AuthorSurfaceIntersection.SampleLimit));
            Assert.That(frame.CrossingPairs, Is.EqualTo(centers.Count));
            var area = AuthorSurfaceIntersection.ContactArea(new[] { frame, frame });
            Assert.That(area.Select(face => face.Triangle), Is.EqualTo(Enumerable.Range(0, centers.Count)));
            var marker = AuthorSurfaceIntersection.CaptureContactArea(first, area);
            owned.Add(marker);
            Assert.That(marker.vertexCount, Is.EqualTo(centers.Count * 3));
            Assert.That(first.GetComponent<MeshFilter>().sharedMesh.triangles.Length, Is.EqualTo(75 * 3));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DenseSleeveCannotCrowdOtherCrossingRegionsOutOfSamples(bool reverse)
        {
            var centers = new List<Vector3>();
            for (int i = 0; i < 65; i++) centers.Add(new Vector3(-.35f + i * .0008f, 0f, 0f));
            centers.Add(new Vector3(.35f, 0f, 0f));
            centers.Add(new Vector3(-.35f, .3f, 0f));
            centers.Add(new Vector3(-.35f, 0f, .3f));
            if (reverse) centers.Reverse();
            var left = DisconnectedTriangles(Flat, centers);
            var right = DisconnectedTriangles(Cross, centers);
            var mesh = left.GetComponent<MeshFilter>().sharedMesh;
            var vertices = mesh.vertices;
            var indices = mesh.triangles;

            var result = AuthorSurfaceIntersection.Check(left, 0, right, 0);
            Assert.That(result.CrossingPairs, Is.EqualTo(centers.Count));
            Assert.That(result.Samples.Count, Is.EqualTo(AuthorSurfaceIntersection.SampleLimit));
            Assert.That(result.RepresentativeRegionCount, Is.EqualTo(4));
            Assert.That(result.NextRegionIndex(0), Is.EqualTo(1));
            Assert.That(result.NextRegionIndex(2), Is.EqualTo(3));
            Assert.That(result.NextRegionIndex(3), Is.Zero);
            Assert.That(result.NextRegionIndex(4), Is.Zero);
            Assert.That(result.NextRegionIndex(result.Samples.Count - 1), Is.Zero);
            var regions = new HashSet<string>();
            for (int i = 0; i < result.RepresentativeRegionCount; i++)
            {
                var position = result.Samples[i].WorldPoint;
                regions.Add(position.x > .3f ? "right sleeve" : position.y > .25f ? "shoulder" :
                    position.z > .25f ? "back" : "left sleeve");
            }
            CollectionAssert.AreEquivalent(new[] { "right sleeve", "shoulder", "back", "left sleeve" }, regions);
            var seen = new HashSet<int>();
            foreach (var hit in result.Samples)
            {
                Assert.That(hit.SecondTriangle, Is.EqualTo(hit.FirstTriangle));
                Assert.That(seen.Add(hit.FirstTriangle), Is.True, "duplicate triangle pair");
                Assert.That(Vector3.Distance(hit.WorldPoint, centers[hit.FirstTriangle]), Is.LessThan(.00001f));
            }
            Assert.That(result.Samples.Exists(hit => hit.WorldPoint.x > .3f), Is.True, "right sleeve");
            Assert.That(result.Samples.Exists(hit => hit.WorldPoint.y > .25f), Is.True, "shoulder");
            Assert.That(result.Samples.Exists(hit => hit.WorldPoint.z > .25f), Is.True, "back");
            Assert.That(result.Samples.Exists(hit => hit.WorldPoint.x < -.29f && hit.WorldPoint.y < .01f &&
                hit.WorldPoint.z < .01f), Is.True, "left sleeve");
            CollectionAssert.AreEqual(vertices, mesh.vertices);
            CollectionAssert.AreEqual(indices, mesh.triangles);
        }

        [Test] public void PreparedCountsMatchAFullScanAndStopAtTheRejectionLimit()
        {
            var centers = new List<Vector3>();
            for (int i = 0; i < 75; i++) centers.Add(Vector3.right * (i * .002f));
            var garment = DisconnectedTriangles(Flat, centers);
            var body = DisconnectedTriangles(Cross, centers);
            var farLayer = Part(Flat);
            farLayer.transform.position = new Vector3(0f, 0f, 4f);
            root.transform.SetPositionAndRotation(new Vector3(18f, 11f, -31f), Quaternion.Euler(18, 34, 61));
            root.transform.localScale = new Vector3(-2, .4f, 3);
            var frame = new AuthorSurfaceIntersection.CountFrame(garment, body, farLayer);
            var sample = frame.CaptureMoving();
            var full = AuthorSurfaceIntersection.Check(garment, -1, body, -1);
            Assert.That(full.CrossingPairs, Is.EqualTo(75));
            Assert.That(sample(0, long.MaxValue), Is.EqualTo(full.CrossingPairs));
            Assert.That(sample(0, 7), Is.EqualTo(7));
            Assert.That(sample(0, 0), Is.Zero);
            Assert.That(sample(1, long.MaxValue), Is.Zero);

            var mesh = garment.GetComponent<MeshFilter>().sharedMesh;
            var moved = mesh.vertices;
            for (int i = 0; i < moved.Length; i++) moved[i] += Vector3.right * 2;
            mesh.vertices = moved;
            Assert.That(frame.CaptureMoving()(0, long.MaxValue), Is.Zero);
            Assert.That(sample(0, long.MaxValue), Is.EqualTo(75), "a captured proposal is immutable");
        }

        [Test] public void FixedContactReferenceRecountsChangedFacesAndKeepsBothLayerLimits()
        {
            var garment = DisconnectedTriangles(Flat, new List<Vector3>
                { Vector3.zero, Vector3.right * .01f, Vector3.right * .02f, Vector3.right * .04f });
            var body = DisconnectedTriangles(Cross, new List<Vector3>
                { Vector3.zero, Vector3.right * .01f, Vector3.right * .03f });
            var neighbor = DisconnectedTriangles(Cross, new List<Vector3>
                { Vector3.right * .01f, Vector3.right * .02f, Vector3.right * .04f });
            var frame = new AuthorSurfaceIntersection.CountFrame(garment, body, neighbor);
            Assert.That(frame.CaptureSample().RecordFixedContacts(), Is.EqualTo(new long[] { 2, 3 }));

            var mesh = garment.GetComponent<MeshFilter>().sharedMesh;
            var points = mesh.vertices;
            for (int i = 6; i < points.Length; i++) points[i] += Vector3.right * .01f;
            mesh.vertices = points;

            var measured = frame.CaptureMoving();
            var direct = new AuthorSurfaceIntersection.CountFrame(garment, body, neighbor).CaptureMoving();
            Assert.That(measured(0, long.MaxValue), Is.EqualTo(3));
            Assert.That(measured(1, long.MaxValue), Is.EqualTo(1));
            for (long limit = 0; limit <= 4; limit++)
                for (int layer = 0; layer < 2; layer++)
                    Assert.That(measured(layer, limit), Is.EqualTo(direct(layer, limit)));
        }

        [Test] public void FixedContactReferenceFallsBackWhenValidTriangleIdentitiesChange()
        {
            var offset = Vector3.right * .02f;
            var garment = DisconnectedTriangles(Flat, new List<Vector3> { Vector3.zero, offset });
            var body = DisconnectedTriangles(Cross, new List<Vector3> { offset });
            var mesh = garment.GetComponent<MeshFilter>().sharedMesh;
            var original = mesh.vertices;
            var first = (Vector3[])original.Clone();
            first[4] = first[5] = first[3];
            mesh.vertices = first;
            var frame = new AuthorSurfaceIntersection.CountFrame(garment, body);
            Assert.That(frame.CaptureSample().RecordFixedContacts()[0], Is.Zero);

            var second = (Vector3[])original.Clone();
            second[1] = second[2] = second[0];
            mesh.vertices = second;
            Assert.That(frame.CaptureMoving()(0, long.MaxValue), Is.EqualTo(1));
            Assert.That(AuthorSurfaceIntersection.Check(garment, -1, body, -1).CrossingPairs, Is.EqualTo(1));
        }

        [Test] public void FrozenLayerChecksAProposalOutsideItsOriginalContactRegion()
        {
            var offset = Vector3.right * .02f;
            var garment = DisconnectedTriangles(Flat, new List<Vector3> { Vector3.zero });
            var body = DisconnectedTriangles(Cross, new List<Vector3> { Vector3.zero, offset });
            var frame = new AuthorSurfaceIntersection.CountFrame(garment, body);
            var original = frame.CaptureSample();
            Assert.That(original.RecordFixedContacts()[0], Is.EqualTo(1));

            var mesh = garment.GetComponent<MeshFilter>().sharedMesh;
            mesh.vertices = mesh.vertices.Select(p => p + offset).ToArray();
            Assert.That(frame.CaptureMoving()(0, long.MaxValue), Is.EqualTo(1));
            Assert.That(AuthorSurfaceIntersection.Check(garment, -1, body, -1).CrossingPairs, Is.EqualTo(1));
            Assert.That(original.AgainstLayer(0, long.MaxValue), Is.EqualTo(1));
        }

        [Test] public void EditedFaceComparisonKeepsTheWholeLayerDifferenceAcrossSlots()
        {
            var garment = Part(Flat);
            var body = Part(Cross);
            var mesh = garment.GetComponent<MeshFilter>().sharedMesh;
            mesh.vertices = Flat.Concat(Flat.Select(v => v + Vector3.right * 4)).ToArray();
            mesh.subMeshCount = 2;
            mesh.SetTriangles(new[] { 0, 1, 2 }, 0);
            mesh.SetTriangles(new[] { 3, 4, 5 }, 1);
            var proposal = mesh.vertices;
            for (int i = 3; i < 6; i++) proposal[i] -= Vector3.right * 4;
            var edited = AuthorSurfaceIntersection.EditedContactFrame.ChangedFaces(AuthorMeshFold.Capture(mesh), proposal);
            var comparison = new AuthorSurfaceIntersection.CountFrame(garment, body);
            var region = new AuthorSurfaceIntersection.EditedLayerFrame(garment, edited);
            var distant = Part(Cross);
            distant.transform.position += Vector3.right * 20;
            Assert.That(comparison.CaptureMoving()(0, long.MaxValue), Is.EqualTo(1));
            Assert.That(region.Preserves(new Renderer[] { body }), Is.True);

            mesh.vertices = proposal;
            Assert.That(comparison.CaptureMoving()(0, long.MaxValue), Is.EqualTo(2));
            Assert.That(region.Preserves(new Renderer[] { body }), Is.False);
            Assert.That(region.FirstRegression(new Renderer[] { distant, body }), Is.SameAs(body));
            var corrected = new AuthorSurfaceIntersection.EditedLayerFrame(garment, edited);
            for (int i = 3; i < 6; i++) proposal[i] += Vector3.right * 4;
            mesh.vertices = proposal;
            Assert.That(corrected.Preserves(new Renderer[] { body }), Is.True);
            Assert.That(corrected.FirstRegression(new Renderer[] { distant, body }), Is.Null);
        }

        [Test] public void PreparedCountsCaptureEachPoseAgainWhenTheOtherLayerMoves()
        {
            var garment = Part(Flat);
            var body = Part(Cross);
            var first = new AuthorSurfaceIntersection.CountFrame(garment, body);
            body.transform.localPosition = Vector3.right * 3f;
            var second = new AuthorSurfaceIntersection.CountFrame(garment, body);
            Assert.That(first.CaptureMoving()(0, long.MaxValue), Is.EqualTo(1));
            Assert.That(second.CaptureMoving()(0, long.MaxValue), Is.Zero);
            garment.transform.localPosition = Vector3.up;
            Assert.Throws<InvalidOperationException>(() => second.CaptureMoving());
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LocalEditsCompareSelfContactEvenForTrianglesInTheSameSlot(bool moveBoth)
        {
            var garment = Part(Flat);
            var mesh = garment.GetComponent<MeshFilter>().sharedMesh;
            mesh.vertices = Flat.Concat(Cross.Select(p => p + Vector3.right))
                .Concat(Flat.Select(p => p + Vector3.up * 3))
                .Concat(Cross.Select(p => p + Vector3.up * 3)).ToArray();
            mesh.triangles = Enumerable.Range(0, 12).ToArray();
            var before = AuthorMeshFold.Capture(mesh);
            var frame = new AuthorSurfaceIntersection.EditedContactFrame(garment);
            var moved = mesh.vertices;
            if (moveBoth)
                for (int i = 0; i < 3; i++) moved[i] += Vector3.up * .0001f;
            for (int i = 0; i < 3; i++) moved[i + 3] = Cross[i];

            var changed = AuthorSurfaceIntersection.EditedContactFrame.ChangedFaces(before, moved);
            Assert.That(frame.Count(changed), Is.Zero, "Existing intersections elsewhere are outside the edit");
            mesh.vertices = moved;
            Assert.That(new AuthorSurfaceIntersection.EditedContactFrame(garment).Count(changed), Is.EqualTo(1));
            Assert.That(new AuthorSurfaceIntersection.EditedContactFrame(garment, changed).Count(changed), Is.EqualTo(1));
            Assert.That(frame.Preserves(garment, changed), Is.False, "A new crossing would be saved with only external checks");

            mesh.vertices = before.Positions;
            Assert.That(frame.Preserves(garment, changed), Is.True);
        }

        [Test] public void AtSampleLimitEveryCrossingKeepsItsOriginalOrder()
        {
            var centers = new List<Vector3>();
            for (int i = 0; i < AuthorSurfaceIntersection.SampleLimit; i++)
                centers.Add(Vector3.right * (i * .001f));
            var result = AuthorSurfaceIntersection.Check(DisconnectedTriangles(Flat, centers), 0,
                DisconnectedTriangles(Cross, centers), 0);
            Assert.That(result.CrossingPairs, Is.EqualTo(centers.Count));
            Assert.That(result.Samples.Count, Is.EqualTo(centers.Count));
            Assert.That(result.RepresentativeRegionCount, Is.Zero);
            Assert.That(result.NextRegionIndex(0), Is.EqualTo(-1));
            for (int i = 0; i < centers.Count; i++) Assert.That(result.Samples[i].FirstTriangle, Is.EqualTo(i));
        }

        [Test] public void MergedRendererCanCompareTwoDistinctMaterialSlots()
        {
            var renderer = Part(Flat);
            var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
            var points = new List<Vector3>(Flat);
            points.AddRange(Cross);
            mesh.vertices = points.ToArray();
            mesh.subMeshCount = 2;
            mesh.SetTriangles(new[] { 0, 1, 2 }, 0);
            mesh.SetTriangles(new[] { 3, 4, 5 }, 1);
            Assert.That(AuthorSurfaceIntersection.Check(renderer, 0, renderer, 1).CrossingPairs, Is.EqualTo(1));
            Assert.Throws<InvalidOperationException>(() => AuthorSurfaceIntersection.Check(renderer, -1, renderer, 1));
        }

        [Test] public void CoplanarTouchingAndProjectedOverlapDoNotReportCrossings()
        {
            var flat = Part(Flat);
            var other = Part(Flat);
            Assert.That(AuthorSurfaceIntersection.Check(flat, 0, other, 0).CrossingPairs, Is.Zero);
            other.transform.localPosition = Vector3.forward * .01f;
            Assert.That(AuthorSurfaceIntersection.Check(flat, 0, other, 0).CrossingPairs, Is.Zero);
            var edge = Part(new[] { Flat[0], Flat[1], new Vector3(0, -1, .3f) });
            Assert.That(AuthorSurfaceIntersection.Check(flat, 0, edge, 0).CrossingPairs, Is.Zero);
            var point = Part(new[] { Vector3.zero, Vector3.forward, new Vector3(.2f, .2f, 1) });
            Assert.That(AuthorSurfaceIntersection.Check(flat, 0, point, 0).CrossingPairs, Is.Zero);
        }

        [Test] public void CurrentBoneAndBlendShapeAreSampledThroughAScaledRotatedHierarchy()
        {
            var rig = Child("Rig", root.transform).transform;
            root.transform.SetPositionAndRotation(new Vector3(-2, 3, 5), Quaternion.Euler(17, 31, -45));
            root.transform.localScale = new Vector3(.65f, 2.3f, 1.2f);
            rig.localRotation = Quaternion.Euler(30, 15, 40);
            var flat = Part(Flat, rig);
            var part = Child("Skinned", rig);
            part.transform.localScale = Vector3.one * 100;
            var skin = part.AddComponent<SkinnedMeshRenderer>();
            var bone = Child("Bone", rig).transform;
            var vertices = new Vector3[3];
            var delta = new Vector3[3];
            for (int i = 0; i < 3; i++) { vertices[i] = (Cross[i] + Vector3.right * 3) / 100f; delta[i] = Vector3.left * .02f; }
            var mesh = Triangle(vertices);
            var weight = new BoneWeight { boneIndex0 = 0, weight0 = 1 };
            mesh.boneWeights = new[] { weight, weight, weight };
            mesh.bindposes = new[] { bone.worldToLocalMatrix * part.transform.localToWorldMatrix };
            mesh.AddBlendShapeFrame("Move across", 100f, delta, null, null);
            skin.sharedMesh = mesh;
            skin.rootBone = bone;
            skin.bones = new[] { bone };
            skin.updateWhenOffscreen = true;
            Assert.That(AuthorSurfaceIntersection.Check(flat, 0, skin, 0).CrossingPairs, Is.Zero);
            bone.localPosition = Vector3.left;
            skin.SetBlendShapeWeight(0, 100);
            var hit = AuthorSurfaceIntersection.Check(flat, 0, skin, 0);
            Assert.That(hit.CrossingPairs, Is.EqualTo(1));
            Assert.That((hit.Samples[0].WorldPoint - rig.position).magnitude, Is.LessThan(.00001f));
            Assert.That(skin.GetBlendShapeWeight(0), Is.EqualTo(100));
        }

        [Test] public void InvalidOrHiddenSelectionsCannotProduceACleanResult()
        {
            var a = Part(Flat);
            var b = Part(Cross);
            Assert.Throws<InvalidOperationException>(() => AuthorSurfaceIntersection.Check(a, 0, a, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => AuthorSurfaceIntersection.Check(a, 0, b, 3));
            b.enabled = false;
            Assert.Throws<InvalidOperationException>(() => AuthorSurfaceIntersection.Check(a, 0, b, 0));
            b.enabled = true;
            b.GetComponent<MeshFilter>().sharedMesh.vertices = new Vector3[3];
            Assert.Throws<InvalidOperationException>(() => AuthorSurfaceIntersection.Check(a, 0, b, 0));
        }
    }
}

