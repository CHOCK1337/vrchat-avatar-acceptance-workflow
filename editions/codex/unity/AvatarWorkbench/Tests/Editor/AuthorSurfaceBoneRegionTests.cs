using System;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorSurfaceBoneRegionTests
    {
        GameObject root;
        Mesh mesh;
        SkinnedMeshRenderer skin;
        Transform chain, child;

        [SetUp] public void CreateMesh()
        {
            root = new GameObject("Motion mesh fixture");
            skin = root.AddComponent<SkinnedMeshRenderer>();
            var bones = new Transform[7];
            for (int i = 0; i < bones.Length; i++)
            {
                bones[i] = new GameObject("Bone " + i).transform;
                bones[i].SetParent(root.transform, false);
            }
            chain = bones[5];
            child = bones[6];
            child.SetParent(chain, false);
            var flat = new[] { new Vector3(-1, -1, 0), new Vector3(1, -1, 0), new Vector3(0, 1, 0) };
            var edge = new[] { new Vector3(0, -.6f, -1), new Vector3(0, -.6f, 1), new Vector3(0, .6f, 0) };
            var vertices = new List<Vector3>();
            var indices = new List<int>();
            var counts = new List<byte>();
            var weights = new List<BoneWeight1>();
            for (int face = 0; face < 5; face++)
            {
                var points = face == 0 || face == 2 ? flat : edge;
                for (int i = 0; i < 3; i++)
                {
                    indices.Add(vertices.Count);
                    vertices.Add(points[i] + (face == 0 ? Vector3.right * 6 : Vector3.zero));
                    if (face == 3 || (face == 4 && i == 0))
                    {
                        counts.Add(6);
                        // The small chain influence is outside the legacy four-weight representation.
                        for (int b = 0; b < 5; b++)
                            weights.Add(new BoneWeight1 { boneIndex = b, weight = .198f });
                        weights.Add(new BoneWeight1 { boneIndex = 6, weight = .01f });
                    }
                    else
                    {
                        counts.Add(1);
                        int bone = face == 0 ? 5 : face == 2 ? 6 : 0;
                        weights.Add(new BoneWeight1 { boneIndex = bone, weight = 1 });
                    }
                }
            }
            var bindposes = Array.ConvertAll(bones, b => b.worldToLocalMatrix * root.transform.localToWorldMatrix);
            mesh = new Mesh { vertices = vertices.ToArray(), triangles = indices.ToArray(), bindposes = bindposes };
            using (var perVertex = new NativeArray<byte>(counts.ToArray(), Allocator.Temp))
            using (var all = new NativeArray<BoneWeight1>(weights.ToArray(), Allocator.Temp))
                mesh.SetBoneWeights(perVertex, all);
            skin.sharedMesh = mesh;
            skin.rootBone = root.transform;
            skin.bones = bones;
            root.transform.SetPositionAndRotation(new Vector3(3, 7, 2), Quaternion.Euler(10, 30, 24));
        }

        [TearDown] public void Close()
        {
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        [Test] public void OneSlotCanCompareAChainWithItsUnweightedCloth()
        {
            var positions = mesh.vertices;
            var result = AuthorSurfaceIntersection.CheckMotionAsync(skin, 0, skin, 0, chain, CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert.That(result.CrossingPairs, Is.EqualTo(1));
            var hit = result.Samples[0];
            Assert.That(hit.FirstTriangle, Is.EqualTo(2));
            Assert.That(hit.SecondTriangle, Is.EqualTo(1));
            Assert.That(Vector3.Distance(hit.WorldPoint, root.transform.position), Is.LessThan(.00001f));
            Assert.That(result.FirstExcluded + result.SecondExcluded, Is.Zero);
            CollectionAssert.Contains(AuthorSurfaceIntersection.WeightedBones(skin), child);
            CollectionAssert.AreEqual(positions, mesh.vertices);
            AuthorSurfaceIntersection.MotionBones(skin, 0, skin, 0, chain, out var left, out var right);
            CollectionAssert.AreEquivalent(new[] { chain, child }, left);
            CollectionAssert.AreEquivalent(new[] { skin.bones[0] }, right);
        }

        [Test] public void ScopedChainAgainstAnotherRendererMarksOnlyItsCrossingFaces()
        {
            var opponent = new GameObject("Opposing surface");
            opponent.transform.SetParent(root.transform, false);
            var points = mesh.vertices;
            var otherMesh = new Mesh
            {
                vertices = new[] { points[3], points[4], points[5], points[6] + Vector3.forward * .3f,
                    points[7] + Vector3.forward * .3f, points[8] + Vector3.forward * .3f },
                triangles = new[] { 0, 1, 2, 3, 4, 5 }
            };
            try
            {
                opponent.AddComponent<MeshFilter>().sharedMesh = otherMesh;
                var renderer = opponent.AddComponent<MeshRenderer>();
                var frame = AuthorSurfaceIntersection.CheckMotionAsync(skin, -1, renderer, -1, chain, CancellationToken.None)
                    .GetAwaiter().GetResult();
                Assert.That(frame.CrossingPairs, Is.EqualTo(1));
                CollectionAssert.AreEqual(new[] { (0, 2) }, frame.FirstContacts);
                var faces = AuthorSurfaceIntersection.ContactArea(new[] { frame, frame });
                CollectionAssert.AreEqual(new[] { (0, 2) }, faces);
            }
            finally
            {
                Object.DestroyImmediate(opponent);
                Object.DestroyImmediate(otherMesh);
            }
        }

        [Test] public void ZeroCrossingsStillFrameTheSelectedGeometry()
        {
            // Select only the detached triangle at x=6 and compare it with an unrelated material slot at x=0.
            mesh.subMeshCount = 2;
            mesh.SetTriangles(new[] { 0, 1, 2 }, 0);
            mesh.SetTriangles(new[] { 3, 4, 5 }, 1);
            var result = AuthorSurfaceIntersection.CheckMotionAsync(skin, 0, skin, 1, chain, CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert.That(result.CrossingPairs, Is.Zero);
            var bounds = result.FirstWorldBounds;
            foreach (int i in new[] { 0, 1, 2 })
                Assert.That(bounds.SqrDistance(root.transform.TransformPoint(mesh.vertices[i])), Is.LessThan(1e-9f));
            Assert.That(bounds.Contains(root.transform.position), Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CullingBoxUsesTheActualRootSpaceAndKeepsExistingPadding(bool rotateRoot)
        {
            root.transform.localScale = new Vector3(.65f, 1.4f, 2.3f);
            var cullingRoot = new GameObject("Culling pivot").transform;
            cullingRoot.SetParent(root.transform, false);
            cullingRoot.localPosition = new Vector3(.1f, 2.3f, .7f);
            cullingRoot.localRotation = Quaternion.Euler(-60f, 25f, 18f);
            skin.rootBone = rotateRoot ? cullingRoot : null;
            var basis = rotateRoot ? cullingRoot : root.transform;
            var declared = new Bounds(new Vector3(12f, -4f, -5f), Vector3.one);
            skin.localBounds = declared;
            var world = Array.ConvertAll(mesh.vertices, root.transform.TransformPoint);
            var expected = new Bounds(basis.InverseTransformPoint(world[0]), Vector3.zero);
            var worldBox = new Bounds(world[0], Vector3.zero);
            foreach (var p in world) { expected.Encapsulate(basis.InverseTransformPoint(p)); worldBox.Encapsulate(p); }
            var measured = AuthorSkinnedBounds.MeasurePose(skin);
            Assert.That(Vector3.Distance(expected.min, measured.min), Is.LessThan(.00003f));
            Assert.That(Vector3.Distance(expected.max, measured.max), Is.LessThan(.00003f));
            Assert.That(AuthorSkinnedBounds.OutsideRenderedBounds(skin, worldBox), Is.True);
            UnityEditor.Undo.IncrementCurrentGroup();
            Assert.That(AuthorSkinnedBounds.ExpandToPose(skin), Is.True);
            var repaired = skin.localBounds;
            repaired.Expand(.0001f);
            Assert.That(repaired.Contains(declared.min) && repaired.Contains(declared.max), Is.True);
            Assert.That(repaired.Contains(expected.min) && repaired.Contains(expected.max), Is.True);
            Assert.That(AuthorSkinnedBounds.OutsideRenderedBounds(skin, worldBox), Is.False);
            Assert.That(AuthorSkinnedBounds.ExpandToPose(skin), Is.False);
            UnityEditor.Undo.FlushUndoRecordObjects();
            UnityEditor.Undo.PerformUndo();
            Assert.That(skin.localBounds, Is.EqualTo(declared));
        }

        [Test] public void DisjointSlotsIncludeTheWholeOpposingMaterial()
        {
            mesh.subMeshCount = 2;
            mesh.SetTriangles(new[] { 6, 7, 8 }, 0);
            mesh.SetTriangles(new[] { 3, 4, 5, 9, 10, 11, 12, 13, 14 }, 1);
            var result = AuthorSurfaceIntersection.CheckMotionAsync(skin, 0, skin, 1, chain, CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert.That(result.CrossingPairs, Is.EqualTo(3));
            foreach (var hit in result.Samples) Assert.That(hit.SecondSlot, Is.EqualTo(1));
            AuthorSurfaceIntersection.MotionBones(skin, 0, skin, 1, chain, out var left, out var right);
            CollectionAssert.AreEquivalent(new[] { child }, left);
            Assert.That(right.Length, Is.EqualTo(6));
            CollectionAssert.Contains(right, child);
        }

        [Test] public void AccessoryBreakdownKeepsMixedConnectionsAndAnUncappedTotal()
        {
            var elsewhere = skin.bones[0];
            var edge = new[] { new Vector3(0, -.6f, -1), new Vector3(0, -.6f, 1), new Vector3(0, .6f, 0) };
            var vertices = new List<Vector3> { new Vector3(-1, -1, 0), new Vector3(1, -1, 0), new Vector3(0, 1, 0) };
            vertices.AddRange(edge); vertices.AddRange(edge);
            var weights = new BoneWeight[vertices.Count];
            for (int i = 0; i < weights.Length; i++)
                weights[i] = new BoneWeight { boneIndex0 = i < 3 ? 0 : 2, weight0 = 1 };
            // Only one vertex on this opposing face has nonzero accessory influence.
            weights[6] = new BoneWeight { boneIndex0 = 2, weight0 = .99f, boneIndex1 = 1, weight1 = .01f };
            var bones = new[] { child, chain, elsewhere };
            mesh.Clear(); mesh.vertices = vertices.ToArray();
            mesh.bindposes = Array.ConvertAll(bones, t => t.worldToLocalMatrix * root.transform.localToWorldMatrix);
            mesh.boneWeights = weights; skin.bones = bones;
            var ids = new List<int> { 0, 1, 2 };
            for (int i = 0; i < 74; i++) ids.AddRange(new[] { 3, 4, 5 });
            ids.AddRange(new[] { 6, 7, 8 }); mesh.triangles = ids.ToArray();

            var result = AuthorSurfaceIntersection.CheckMotionAsync(skin, 0, skin, 0, child, CancellationToken.None, chain)
                .GetAwaiter().GetResult();
            Assert.That(result.CrossingPairs, Is.EqualTo(75));
            Assert.That(result.Outside.CrossingPairs, Is.EqualTo(74));
            Assert.That(result.Accessory.CrossingPairs, Is.EqualTo(1));
            Assert.That(result.Outside.OpposingFaces + result.Accessory.OpposingFaces, Is.EqualTo(result.OpposingFaces));
            Assert.That(result.Samples.Count, Is.EqualTo(64));
            Assert.That(result.Outside.Samples.Count, Is.EqualTo(64));
            Assert.That(result.Accessory.Samples[0].SecondTriangle, Is.EqualTo(75));
            Assert.That(result.For(AuthorSurfaceIntersection.ContactSet.Outside), Is.SameAs(result.Outside));
            Assert.Throws<InvalidOperationException>(() => AuthorSurfaceIntersection.CheckMotionAsync(skin, 0, skin, 0,
                child, CancellationToken.None, elsewhere));
        }

        [Test] public void EmptyAccessoryCategoryIsDifferentFromAValidNonIntersectingSurface()
        {
            mesh.subMeshCount = 1;
            // The selected flat face uses child. Its only opposing face at x=6 is on chain.
            mesh.SetTriangles(new[] { 6, 7, 8, 0, 1, 2 }, 0);
            var result = AuthorSurfaceIntersection.CheckMotionAsync(skin, 0, skin, 0, child, CancellationToken.None, chain)
                .GetAwaiter().GetResult();
            Assert.That(result.Outside.OpposingFaces, Is.Zero);
            Assert.That(result.Accessory.OpposingFaces, Is.EqualTo(1));
            Assert.That(result.Accessory.CrossingPairs, Is.Zero);
            Assert.That(result.Accessory.Samples, Is.Empty);
            Assert.That(result.Accessory.SecondWorldBounds.Contains(root.transform.TransformPoint(new Vector3(6, 0, 0))), Is.True);
        }

        [Test] public void EmptyOrDestroyedBoneSelectionCannotReportClean()
        {
            var missing = new GameObject("Unrelated").transform;
            missing.SetParent(root.transform, false);
            Assert.Throws<InvalidOperationException>(() =>
                AuthorSurfaceIntersection.CheckMotionAsync(skin, 0, skin, 0, missing, CancellationToken.None)
                    .GetAwaiter().GetResult());
            Object.DestroyImmediate(missing.gameObject);
            Assert.Throws<InvalidOperationException>(() =>
                AuthorSurfaceIntersection.CheckMotionAsync(skin, 0, skin, 0, missing, CancellationToken.None));
            Assert.Throws<InvalidOperationException>(() =>
                AuthorSurfaceIntersection.CheckMotionAsync(skin, 0, skin, 0, null, CancellationToken.None));
        }
    }
}
