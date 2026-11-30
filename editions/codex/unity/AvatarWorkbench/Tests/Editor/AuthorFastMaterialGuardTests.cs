using System.Text;
using NUnit.Framework;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorFastMaterialGuardTests
    {
        static byte[] MaterialText(string value, string other = "0.2") =>
            Encoding.UTF8.GetBytes("Material:\r\n  m_SavedProperties:\r\n    m_Floats:\r\n" +
                "    - _ShadowStrength: " + value + "\r\n    - _Glossiness: " + other + "\r\n    m_Colors: []\r\n");

        [Test]
        public void OnlyShadowFloatIsOmittedFromTheFileFingerprint()
        {
            Assert.That(AuthorFastMaterialGuard.TryShadowToken(MaterialText("0.4375"), out var before, out var stamp), Is.True);
            Assert.That(AuthorFastMaterialGuard.TryShadowToken(MaterialText("0.5625"), out var after, out var updated), Is.True);
            Assert.That(before, Is.EqualTo(.4375f));
            Assert.That(after, Is.EqualTo(.5625f));
            Assert.That(updated, Is.EqualTo(stamp));
            Assert.That(AuthorFastMaterialGuard.TryShadowToken(MaterialText("0.5625", "0.4"), out _, out var changed), Is.True);
            Assert.That(changed, Is.Not.EqualTo(stamp));
        }

        [Test]
        public void MissingDuplicateOrNonFiniteFloatCannotAuthorizeReuse()
        {
            var duplicate = Encoding.UTF8.GetBytes("    m_Floats:\n    - _ShadowStrength: 0.2\n    - _ShadowStrength: 0.4\n");
            var wrongBlock = Encoding.UTF8.GetBytes("    m_Floats:\n    - _Glossiness: 0.2\n    m_Colors:\n    - _ShadowStrength: 0.4\n");
            foreach (var bytes in new[] { duplicate, wrongBlock, MaterialText("NaN"), MaterialText("1.1") })
                Assert.That(AuthorFastMaterialGuard.TryShadowToken(bytes, out _, out _), Is.False);
        }

        [Test]
        public void ChangedMaterialMappingIsAReviewEvenIfOtherInputsChanged()
        {
            var after = Snapshot(.5625f);
            after.mapping = "new-slot";
            after.dependencies = "other-dependency";
            var decision = AuthorFastMaterialGuard.Decide(Snapshot(.4375f), after);
            Assert.That(decision.status, Is.EqualTo(AuthorFastMaterialStatus.NeedsReview));
            Assert.That(decision.stamp, Is.Null.Or.Empty);
        }

        [Test]
        public void EligibleChangeRequiresAReceiptAndUnchangedNonMaterialInputs()
        {
            var before = Snapshot(.4375f);
            var after = Snapshot(.5625f);
            Assert.That(AuthorFastMaterialGuard.Decide(null, after).status, Is.EqualTo(AuthorFastMaterialStatus.NeedsBaseline));
            Assert.That(AuthorFastMaterialGuard.Decide(before, before).status, Is.EqualTo(AuthorFastMaterialStatus.Unsupported));
            var decision = AuthorFastMaterialGuard.Decide(before, after);
            Assert.That(decision.status, Is.EqualTo(AuthorFastMaterialStatus.Eligible));
            Assert.That(decision.stamp, Is.Not.Null.And.Not.Empty);
            after.geometry = "another-mesh";
            Assert.That(AuthorFastMaterialGuard.Decide(before, after).status, Is.EqualTo(AuthorFastMaterialStatus.Unsupported));
        }

        static AuthorFastMaterialGuard.Receipt Snapshot(float shadow) => new AuthorFastMaterialGuard.Receipt
        {
            version = 1, sourceKey = "previous-source", route = "profiles", mapping = "known-slot", geometry = "mesh",
            dependencies = "all", materialShape = "same-fields", materialBytes = "mat-" + shadow,
            manifestInput = "last-committed-build", shadow = shadow
        };
    }
}

