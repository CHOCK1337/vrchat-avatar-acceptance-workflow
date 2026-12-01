
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorFitLimbClearanceTests
    {
        [Test]
        public void AnIslandWithMixedAnchorsKeepsItsOriginalGeometryAndASplitSeamStaysTogether()
        {
            var a = Vector3.zero;
            var b = Vector3.right;
            var c = Vector3.up;
            var positions = new[] { a, b, c, a, c, -b,
                Vector3.one * 4f, Vector3.one * 4f + b, Vector3.one * 4f + c,
                Vector3.one * 8f, Vector3.one * 8f + b, Vector3.one * 8f + c };
            var faces = new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 };
            var primary = new[] { 0, 0, 0, 0, 0, 0, 1, 1, 0, 1, 1, 1 };
            CollectionAssert.AreEqual(new[] { 0, 0, 0, 0, 0, 0, -1, -1, -1, 1, 1, 1 },
                AuthorFitLimbClearance.Owners(positions, faces, primary));
        }

        [Test]
        public void GeneratedShapeFramesFollowTheSameAffineMapAndPreserveSuppression()
        {
            var source = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.one * 3f },
                triangles = new[] { 0, 1, 2 },
                normals = new[] { Vector3.forward, Vector3.forward, Vector3.forward, Vector3.forward }
            };
            Mesh target = null;
            try
            {
                var original = source.vertices;
                var shape = new Vector3[original.Length];
                shape[0] = shape[1] = shape[2] = Vector3.forward * .5f;
                source.AddBlendShapeFrame("Foldable", 40f, shape, null, null);
                shape[1] -= Vector3.right;
                shape[2] -= Vector3.up;
                source.AddBlendShapeFrame("Foldable", 100f, shape, null, null);
                target = Object.Instantiate(source);
                var segments = new[] { new AuthorFitLimbClearance.Segment(0, Vector3.zero, Vector3.up) };
                var moves = new[] { new AuthorFitLimbClearance.Adjustment(.2f, Vector3.forward * .08f) };
                AuthorFitLimbClearance.Apply(source, target, segments, new[] { 0, 0, 0, -1 }, moves, true);
                Assert.AreEqual("Foldable", target.GetBlendShapeName(0));
                Assert.AreEqual(40f, target.GetBlendShapeFrameWeight(0, 0));
                Assert.AreEqual(100f, target.GetBlendShapeFrameWeight(0, 1));
                Assert.AreEqual(original[3], target.vertices[3]);
                CollectionAssert.AreEqual(original, source.vertices);
                CollectionAssert.AreEqual(source.triangles, target.triangles);
                var result = new Vector3[4];
                target.GetBlendShapeFrameVertices(0, 1, result, null, null);
                var points = target.vertices;
                var hidden = points[0] + result[0];
                Assert.That(Vector3.Distance(hidden, points[1] + result[1]), Is.LessThan(1e-6f));
                Assert.That(Vector3.Distance(hidden, points[2] + result[2]), Is.LessThan(1e-6f));
            }
            finally
            {
                if (target) Object.DestroyImmediate(target);
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void EveryMeasuredPoseMustBeAtLeastAsGood()
        {
            var before = new long[] { 15, 7, 10 };
            var worse = new long[] { 8, 8, 9 };
            var better = new long[] { 14, 7, 6 };
            Assert.IsNull(AuthorFitLimbClearance.MeasureImprovement(before, 32, (i, limit) => System.Math.Min(worse[i], limit)));
            CollectionAssert.AreEqual(better, AuthorFitLimbClearance.MeasureImprovement(before, 32, (i, limit) => System.Math.Min(better[i], limit)));
            Assert.IsNull(AuthorFitLimbClearance.MeasureImprovement(before, 27, (i, limit) => System.Math.Min(better[i], limit)));
            int poses = 0;
            Assert.IsNull(AuthorFitLimbClearance.MeasureImprovement(before, 32, (i, limit) =>
            {
                poses++;
                Assert.AreEqual(16, limit);
                return limit;
            }));
            Assert.AreEqual(1, poses);
        }
    }
}
