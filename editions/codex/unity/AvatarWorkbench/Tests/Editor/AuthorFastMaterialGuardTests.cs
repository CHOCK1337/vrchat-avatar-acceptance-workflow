using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;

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

        [Test]
        public void FileChecksumMatchesManagedSha256AcrossBufferBoundaries()
        {
            var file = System.IO.Path.GetTempFileName();
            try
            {
                var random = new System.Random(581);
                foreach (int size in new[] { 0, 3, 65535, 65536, 65537, 196625 })
                {
                    var bytes = new byte[size];
                    random.NextBytes(bytes);
                    System.IO.File.WriteAllBytes(file, bytes);
                    string expected;
                    using (var sha = System.Security.Cryptography.SHA256.Create())
                        expected = System.BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
                    Assert.That(AuthorAssets.FileHash(file), Is.EqualTo(expected), "Size " + size);
                }
            }
            finally { System.IO.File.Delete(file); }
        }

        [Test]
        public void FileChecksumRereadsContentEvenWithTheSameFileSizeAndTimestamp()
        {
            var file = System.IO.Path.GetTempFileName();
            try
            {
                var data = new byte[65539];
                System.IO.File.WriteAllBytes(file, data);
                var stamp = System.IO.File.GetLastWriteTimeUtc(file);
                var original = AuthorAssets.FileHash(file);
                data[data.Length - 1] = 231;
                System.IO.File.WriteAllBytes(file, data);
                System.IO.File.SetLastWriteTimeUtc(file, stamp);
                Assert.That(System.IO.File.GetLastWriteTimeUtc(file), Is.EqualTo(stamp));
                Assert.That(AuthorAssets.FileHash(file), Is.Not.EqualTo(original));
            }
            finally { System.IO.File.Delete(file); }
        }

        [Test]
        public void LockedBaselineKeepsOriginalReceiptAndCanBeRecordedAfterRelease()
        {
            if (Application.platform != RuntimePlatform.WindowsEditor)
                Assert.Ignore("用于验证 Windows 原子替换和文件共享。");

            string folder = Path.Combine(Path.GetTempPath(), "AWBaseline-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(folder, "baseline.json");
            try
            {
                var original = Snapshot(.4375f);
                var updated = Snapshot(.5625f);
                Assert.That(AuthorFastMaterialGuard.StoreReceipt(path, original).Status, Is.EqualTo(AuthorBaselineRecordStatus.Recorded));
                var bytes = File.ReadAllBytes(path);
                var timestamp = File.GetLastWriteTimeUtc(path);

                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var result = AuthorFastMaterialGuard.StoreReceipt(path, updated);
                    Assert.That(result.Status, Is.EqualTo(AuthorBaselineRecordStatus.ReceiptBusy));
                    Assert.That(result.Message, Does.Contain("被占用").And.Contain("重试"));
                    CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
                    Assert.That(File.GetLastWriteTimeUtc(path), Is.EqualTo(timestamp));
                    Assert.That(Directory.GetFiles(folder, "*.tmp"), Is.Empty);
                }

                Assert.That(AuthorFastMaterialGuard.StoreReceipt(path, updated).Status, Is.EqualTo(AuthorBaselineRecordStatus.Recorded));
                Assert.That(JsonUtility.FromJson<AuthorFastMaterialGuard.Receipt>(File.ReadAllText(path)).shadow, Is.EqualTo(updated.shadow));
                Assert.That(Directory.GetFiles(folder, "*.tmp"), Is.Empty);
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        [Test]
        public void UnwritableBaselinePathReportsWriteFailure()
        {
            var file = Path.GetTempFileName();
            try
            {
                var result = AuthorFastMaterialGuard.StoreReceipt(Path.Combine(file, "baseline.json"), Snapshot(.4375f));
                Assert.That(result.Status, Is.EqualTo(AuthorBaselineRecordStatus.WriteFailed));
                Assert.That(result.Message, Does.Contain("写入权限"));
                Assert.That(new FileInfo(file).Length, Is.Zero);
            }
            finally { File.Delete(file); }
        }

        static AuthorFastMaterialGuard.Receipt Snapshot(float shadow) => new AuthorFastMaterialGuard.Receipt
        {
            version = 1, sourceKey = "previous-source", route = "profiles", mapping = "known-slot", geometry = "mesh",
            dependencies = "all", materialShape = "same-fields", materialBytes = "mat-" + shadow,
            manifestInput = "last-committed-build", shadow = shadow
        };
    }
}

