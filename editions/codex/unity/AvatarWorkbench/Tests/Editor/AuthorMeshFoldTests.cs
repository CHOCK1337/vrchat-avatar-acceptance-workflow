using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorMeshFoldTests
    {
        readonly List<Mesh> owned = new List<Mesh>();

        [TearDown]
        public void ReleaseMeshes()
        {
            foreach (var mesh in owned) Object.DestroyImmediate(mesh);
            owned.Clear();
        }

        Mesh MakeMesh(Vector3[] points, params int[][] submeshes)
        {
            var mesh = new Mesh();
            owned.Add(mesh);
            mesh.vertices = points;
            mesh.subMeshCount = submeshes.Length;
            for (int slot = 0; slot < submeshes.Length; slot++)
                mesh.SetTriangles(submeshes[slot], slot, false);
            return mesh;
        }

        Mesh Triangle(float size = 1)
        {
            return MakeMesh(new[] { Vector3.zero, Vector3.right * size, Vector3.up * size },
                new[] { 0, 1, 2 });
        }

        [Test]
        public void InPlaceEditReportsBothKindsInTheirActualSubmeshes()
        {
            var points = new[]
            {
                Vector3.zero, Vector3.right, Vector3.up,
                Vector3.right * 2, Vector3.right * 3, new Vector3(2, 1, 0),
                Vector3.right * 4, Vector3.right * 5, Vector3.right * 6
            };
            var mesh = MakeMesh(points, new[] { 6, 7, 8, 0, 1, 2 }, new[] { 3, 4, 5 });
            var reference = AuthorMeshFold.Capture(mesh);
            var edited = (Vector3[])points.Clone();
            edited[2] = Vector3.down;
            edited[5] = Vector3.right * 2.5f;
            mesh.vertices = edited;

            var report = AuthorMeshFold.Compare(reference, mesh);
            Assert.That(report.Triangles, Is.EqualTo(3));
            Assert.That(report.OriginalDegenerate, Is.EqualTo(1));
            Assert.That(report.Collapsed, Is.EqualTo(1));
            Assert.That(report.Turned, Is.EqualTo(1));
            Assert.That(report.WorstCollapse.Value.Submesh, Is.EqualTo(1));
            Assert.That(report.WorstCollapse.Value.Triangle, Is.Zero);
            Assert.That(report.WorstCollapse.Value.AreaRatio, Is.Zero);
            Assert.That(report.WorstTurn.Value.Submesh, Is.Zero);
            Assert.That(report.WorstTurn.Value.Triangle, Is.EqualTo(1));
            Assert.That(report.WorstTurn.Value.Cosine, Is.EqualTo(-1).Within(1e-9));
            CollectionAssert.AreEqual(edited, mesh.vertices);

            mesh.vertices = points;
            var restored = AuthorMeshFold.Compare(reference, mesh);
            Assert.That(restored.Turned + restored.Collapsed, Is.Zero);
            Assert.That(restored.WorstTurn.HasValue || restored.WorstCollapse.HasValue, Is.False);
        }

        [Test]
        public void TinyValidFaceIsComparedAndRightAngleIsNotATurnPastNinety()
        {
            const float size = 1e-13f;
            var mesh = Triangle(size);
            var reference = AuthorMeshFold.Capture(mesh);
            var candidate = Triangle(size);
            candidate.vertices = new[] { Vector3.zero, Vector3.right * size, Vector3.forward * size };
            var rightAngle = AuthorMeshFold.Compare(reference, candidate);
            Assert.That(rightAngle.Triangles, Is.EqualTo(1));
            Assert.That(rightAngle.OriginalDegenerate + rightAngle.Collapsed + rightAngle.Turned, Is.Zero);

            candidate.vertices = new[] { Vector3.zero, Vector3.right * size, Vector3.down * size };
            Assert.That(AuthorMeshFold.Compare(reference, candidate).Turned, Is.EqualTo(1));
        }

        [Test]
        public void CollapseUsesAreaRelativeToEachOriginalFace()
        {
            var mesh = Triangle();
            var reference = AuthorMeshFold.Capture(mesh);
            var points = mesh.vertices;
            points[2] = Vector3.down * .00005f;
            mesh.vertices = points;
            var crushed = AuthorMeshFold.Compare(reference, mesh);
            Assert.That(crushed.Collapsed, Is.EqualTo(1));
            Assert.That(crushed.Turned, Is.Zero);
            Assert.That(crushed.WorstCollapse.Value.AreaRatio, Is.EqualTo(.00005).Within(1e-9));

            points[2] = Vector3.down * .0002f;
            mesh.vertices = points;
            var turned = AuthorMeshFold.Compare(reference, mesh);
            Assert.That(turned.Collapsed, Is.Zero);
            Assert.That(turned.Turned, Is.EqualTo(1));
        }

        [Test]
        public void SnapshotRejectsIndexChangesEvenWhenTheMeshInstanceAndCountsMatch()
        {
            var mesh = Triangle();
            var reference = AuthorMeshFold.Capture(mesh);
            mesh.SetTriangles(new[] { 0, 2, 1 }, 0, false);
            Assert.Throws<InvalidOperationException>(() => AuthorMeshFold.Compare(reference, mesh));
        }

        [Test]
        public void MovingTheSubmeshBoundaryInvalidatesAnIdenticalFlatIndexStream()
        {
            var points = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward };
            var mesh = MakeMesh(points, new[] { 0, 1, 2, 0, 3, 1 }, new[] { 1, 3, 2 });
            var reference = AuthorMeshFold.Capture(mesh);
            var changed = MakeMesh(points, new[] { 0, 1, 2 }, new[] { 0, 3, 1, 1, 3, 2 });
            CollectionAssert.AreEqual(mesh.triangles, changed.triangles);
            Assert.Throws<InvalidOperationException>(() => AuthorMeshFold.Compare(reference, changed));
        }

        [Test]
        public void NonTriangleSubmeshesAreRejected()
        {
            var mesh = Triangle();
            var reference = AuthorMeshFold.Capture(mesh);
            mesh.SetIndices(new[] { 0, 1, 1, 2, 2, 0 }, MeshTopology.Lines, 0, false);
            Assert.Throws<InvalidOperationException>(() => AuthorMeshFold.Capture(mesh));
            Assert.Throws<InvalidOperationException>(() => AuthorMeshFold.Compare(reference, mesh));
        }

        [Test]
        public void InvalidPositionsAreRejectedBothBeforeAndAfterCorrection()
        {
            var mesh = Triangle();
            var reference = AuthorMeshFold.Capture(mesh);
            var points = mesh.vertices;
            points[2].y = float.NaN;
            mesh.SetVertices(points, 0, points.Length, MeshUpdateFlags.DontRecalculateBounds);
            Assert.Throws<InvalidOperationException>(() => AuthorMeshFold.Capture(mesh));
            Assert.Throws<InvalidOperationException>(() => AuthorMeshFold.Compare(reference, mesh));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MarkerCornersMatchThePosedBoneUnderNestedUnevenScale(bool rotateUnderScaledParent)
        {
            var root = new GameObject("Fold marker rig");
            var window = ScriptableObject.CreateInstance<AuthorMeshFoldWindow>();
            try
            {
                root.transform.position = new Vector3(.1f, -.23f, .4f);
                root.transform.rotation = Quaternion.Euler(27f, -33f, 19f);
                root.transform.localScale = new Vector3(.6f, 2.1f, 1.4f);
                var part = new GameObject("Sleeve").transform;
                part.SetParent(root.transform, false);
                part.localPosition = new Vector3(.12f, -.24f, .53f);
                part.localScale = new Vector3(.8f, 1.3f, 1.7f);
                if (rotateUnderScaledParent) part.localRotation = Quaternion.Euler(27f, 24f, -19f);
                var bone = new GameObject("Sleeve bone").transform;
                bone.SetParent(part, false);
                bone.localPosition = new Vector3(.1f, .04f, -.06f);
                var bindpose = bone.worldToLocalMatrix * part.localToWorldMatrix;
                var points = new[] { new Vector3(.2f, .3f, .1f), new Vector3(-.4f, .2f, .13f), new Vector3(.22f, -.1f, .16f) };
                var source = MakeMesh(points, new[] { 0, 1, 2 });
                var weight = new BoneWeight { boneIndex0 = 0, weight0 = 1 };
                source.boneWeights = new[] { weight, weight, weight };
                source.bindposes = new[] { bindpose };
                var skin = part.gameObject.AddComponent<SkinnedMeshRenderer>();
                skin.bones = new[] { bone };
                skin.rootBone = bone;
                skin.sharedMesh = source;
                window.CaptureReference(skin);

                var edited = Object.Instantiate(source);
                owned.Add(edited);
                points[2] = 2f * points[0] - points[2];
                edited.vertices = points;
                skin.sharedMesh = edited;
                bone.localPosition += new Vector3(.055f, .08f, -.03f);
                bone.localRotation = Quaternion.Euler(-17f, 38f, 21f);
                window.CompareTarget(skin);
                Assert.That(window.Result, Is.Not.Null, window.Message);
                Assert.That(window.Result.Turned, Is.EqualTo(1));

                var corners = new Vector3[4];
                Assert.That(window.FillOutline(skin, window.Result.WorstTurn.Value, corners), Is.True);
                var boneToWorld = bone.localToWorldMatrix * bindpose;
                for (var i = 0; i < points.Length; i++)
                    Assert.That(Vector3.Distance(corners[i], boneToWorld.MultiplyPoint3x4(points[i])), Is.LessThan(1e-5f));
                Assert.That(corners[3], Is.EqualTo(corners[0]));
            }
            finally
            {
                Object.DestroyImmediate(window);
                Object.DestroyImmediate(root);
            }
        }
    }
}
