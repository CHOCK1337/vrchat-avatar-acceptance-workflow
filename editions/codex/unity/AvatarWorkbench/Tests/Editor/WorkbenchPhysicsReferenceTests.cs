using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class WorkbenchPhysicsReferenceTests
    {
        GameObject avatar;
        GameObject external;
        Transform child;

        [SetUp]
        public void SetUp()
        {
            avatar = new GameObject("Preview avatar");
            external = new GameObject("External leaf");
            child = new GameObject("Owned child").transform;
            child.SetParent(avatar.transform);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(avatar);
            Object.DestroyImmediate(external);
        }

        [Test]
        public void ScalarTransformChecksTheReferencedLeaf()
        {
            Assert.That(external.transform.childCount, Is.Zero);
            Assert.DoesNotThrow(() => WorkbenchPhysicsPreview.CheckReferenceValue(avatar, avatar.transform));
            Assert.DoesNotThrow(() => WorkbenchPhysicsPreview.CheckReferenceValue(avatar, child));
            Assert.Throws<InvalidOperationException>(() => WorkbenchPhysicsPreview.CheckReferenceValue(avatar, external.transform));
        }

        [Test]
        public void OptionalRootAcceptsNullAndDestroyedTransforms()
        {
            Transform destroyed = child;
            Object.DestroyImmediate(child.gameObject);
            Assert.That(ReferenceEquals(destroyed, null), Is.False);
            Assert.That(destroyed == null, Is.True);
            Assert.DoesNotThrow(() => WorkbenchPhysicsPreview.CheckReferenceValue(avatar, null));
            Assert.DoesNotThrow(() => WorkbenchPhysicsPreview.CheckReferenceValue(avatar, destroyed));
        }

        [Test]
        public void ReferenceListRejectsAnExternalMemberAfterOwnedAndNullEntries()
        {
            var references = new List<Transform> { child, null };
            Assert.DoesNotThrow(() => WorkbenchPhysicsPreview.CheckReferenceValue(avatar, references));
            references.Add(external.transform);
            Assert.Throws<InvalidOperationException>(() => WorkbenchPhysicsPreview.CheckReferenceValue(avatar, references));
        }
    }
}
