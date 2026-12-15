using System;
using NUnit.Framework;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorWornShapeTests
    {
        [Test]
        public void WornShapeRestoresNonzeroOriginalAcrossBothWardrobeCycles()
        {
            Assert.DoesNotThrow(() => AuthorWornShape.VerifyMenuWeights(new[] { 18f, 55f, 18f, 55f }, 18f, 55f));
            Assert.Throws<InvalidOperationException>(() =>
                AuthorWornShape.VerifyMenuWeights(new[] { 18f, 55f, 0f, 55f }, 18f, 55f));
            Assert.Throws<InvalidOperationException>(() =>
                AuthorWornShape.VerifyMenuWeights(new[] { 18f, 55f, 55f, 55f }, 18f, 55f));
        }
    }
}
