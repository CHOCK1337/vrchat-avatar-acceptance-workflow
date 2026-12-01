using System;
using System.Collections.Generic;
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

