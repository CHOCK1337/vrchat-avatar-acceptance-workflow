using NUnit.Framework;
using UnityEngine;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorWearBindingTests
    {
        [Test]
        public void BodySyncRequiresUniqueNamesAndMatchingFrameWeights()
        {
            var source = new Mesh { vertices = new[] { Vector3.zero } };
            var target = new Mesh { vertices = new[] { Vector3.zero } };
            var delta = new[] { Vector3.right };
            try
            {
                source.AddBlendShapeFrame("Waist_slim", 100, delta, null, null);
                source.AddBlendShapeFrame("Breasts_small", 100, delta, null, null);
                target.AddBlendShapeFrame("waist_slim", 100, delta, null, null);
                target.AddBlendShapeFrame("breasts_small", 50, delta, null, null);

                Assert.AreEqual("waist_slim", AuthorGarmentFitBuild.MatchBodySyncKey(source, target, "Waist_slim", out var issue));
                Assert.IsNull(issue);
                Assert.IsNull(AuthorGarmentFitBuild.MatchBodySyncKey(source, target, "Breasts_small", out issue));
                StringAssert.Contains("帧权重", issue);
                Assert.IsNull(AuthorGarmentFitBuild.MatchBodySyncKey(source, target, "Breasts_big", out issue));
                StringAssert.Contains("源身体", issue);

                source.AddBlendShapeFrame("Breasts_big", 100, delta, null, null);
                Assert.IsNull(AuthorGarmentFitBuild.MatchBodySyncKey(source, target, "Breasts_big", out issue));
                StringAssert.Contains("没有同名", issue);

                target.AddBlendShapeFrame("WAIST_SLIM", 100, delta, null, null);
                Assert.IsNull(AuthorGarmentFitBuild.MatchBodySyncKey(source, target, "Waist_slim", out issue));
                StringAssert.Contains("多个同名", issue);
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(target);
            }
        }
    }
}
