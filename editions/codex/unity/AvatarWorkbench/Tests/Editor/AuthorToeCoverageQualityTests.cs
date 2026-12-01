using NUnit.Framework;
using UnityEngine;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorToeCoverageQualityTests
    {
        Mesh mesh;
        [SetUp] public void Triangle()
        {
            mesh = new Mesh();
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
            mesh.triangles = new[] {0,1,2};
        }

        [TearDown] public void Dispose() => Object.DestroyImmediate(mesh);

        [Test] public void TwoGoodEndpointsStillDetectIntermediateCollapseAndReversal()
        {
            var delta = new[] { Vector3.zero, Vector3.left*4, Vector3.down*1.5f };
            var result = AuthorToeCoverageQuality.Check(mesh, delta, new float[0]);
            Assert.AreEqual(1, result.Checked);
            Assert.AreEqual(1, result.Collapsed);
            Assert.AreEqual(1, result.Crossed);
            Assert.That(result.WorstAt, Is.InRange(.25f, .667f));
            CollectionAssert.AreEqual(new[] {Vector3.zero, Vector3.right, Vector3.up},mesh.vertices);
        }

        [Test] public void TouchingZeroAreaCanHappenWithoutAReversal()
        {
            var delta = new[] { Vector3.zero, Vector3.left*2, Vector3.down*2 };
            var r = AuthorToeCoverageQuality.Check(mesh, delta, new float[0]);
            Assert.AreEqual(0, r.Crossed);
            Assert.AreEqual(1, r.Collapsed);
            Assert.That(r.WorstAt,Is.EqualTo(.5f).Within(1e-6f));
        }

        [Test] public void AuthoredBodyShapeChangesTheRestArea()
        {
            mesh.AddBlendShapeFrame("Ankle",50,new[]{Vector3.zero,Vector3.zero,Vector3.up*.9f},null,null);
            mesh.AddBlendShapeFrame("Ankle",100,new[]{Vector3.zero,Vector3.zero,Vector3.up*2},null,null);
            var d = new[] {Vector3.forward,Vector3.forward,Vector3.forward+Vector3.down*1.5f};
            Assert.AreEqual(1,AuthorToeCoverageQuality.Check(mesh,d,new[]{0f}).Crossed);
            var worn = AuthorToeCoverageQuality.Check(mesh,d,new[]{50f});
            Assert.AreEqual(1,worn.Checked);
            Assert.IsFalse(worn.NeedsReview,worn.Summary);
            Assert.AreEqual(2,mesh.GetBlendShapeFrameCount(0));
        }

        [Test] public void RigidTranslationHasNoFoldsAtAnyWeight()
        {
            var d = new[]{Vector3.up,Vector3.up,Vector3.up};
            var r = AuthorToeCoverageQuality.Check(mesh,d,new float[0]);
            Assert.IsFalse(r.NeedsReview,r.Summary);
        }
    }
}
