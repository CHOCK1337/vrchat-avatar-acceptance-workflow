using NUnit.Framework;
using UnityEngine;
using UnityEngine.Animations;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorParentFollowTests
    {
        Transform root;

        [SetUp]
        public void SetUp() => root = new GameObject("角色副本").transform;

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(root.gameObject);

        static Transform Child(Transform parent, string name, Vector3 position)
        {
            var child = new GameObject(name).transform;
            child.SetParent(parent, false);
            child.localPosition = position;
            return child;
        }

        [Test]
        public void ParentFollowersRespectUnityOffsetsAndRestoreScaledChains()
        {
            var ribbon = Child(root, "下一级", new Vector3(.4f, .7f, .1f));
            var anchor = Child(root, "锚点", new Vector3(.6f, .34f, -.2f));
            var guide = Child(anchor, "接点", new Vector3(.2f, .1f, .3f));
            var limb = Child(root, "人形骨", new Vector3(-.3f, .2f, -.7f));
            limb.localScale = new Vector3(2f, 3f, .5f);
            limb.rotation = Quaternion.Euler(23, -61, 17);
            anchor.rotation = Quaternion.Euler(-13, 25, 2);
            ribbon.rotation = Quaternion.Euler(40, 1, -32);
            AuthorParentFollow.Bind(ribbon, guide);
            AuthorParentFollow.Bind(anchor, limb);

            var poses = new AuthorParentFollow(root);
            var startLimbRotation = limb.rotation;
            var anchorStart = (position: anchor.position, rotation: anchor.rotation);
            var ribbonStart = (position: ribbon.position, rotation: ribbon.rotation);
            poses.Apply();
            AssertPose(anchor, anchorStart.position, anchorStart.rotation);
            AssertPose(ribbon, ribbonStart.position, ribbonStart.rotation);

            var delta = Quaternion.Euler(49, 28, -8);
            var startLimbPosition = limb.position;
            limb.SetPositionAndRotation(limb.position + new Vector3(.1f, -.12f, .2f), delta * startLimbRotation);
            poses.Apply();
            AssertPose(anchor, limb.position + delta * (anchorStart.position - startLimbPosition), delta * anchorStart.rotation);
            AssertPose(ribbon, limb.position + delta * (ribbonStart.position - startLimbPosition), delta * ribbonStart.rotation);
            poses.Restore();
            AssertPose(anchor, anchorStart.position, anchorStart.rotation);
            AssertPose(ribbon, ribbonStart.position, ribbonStart.rotation);
        }

        [Test]
        public void ParentFollowersFlagUnsupportedWritersAndTheirDependentSkin()
        {
            var limb = Child(root, "人形骨", Vector3.left);
            var partial = Child(root, "混合约束", Vector3.up);
            var child = Child(partial, "附属骨", Vector3.forward);
            var dependent = Child(root, "依赖锚点", Vector3.back);
            var competing = Child(root, "多个写入者", Vector3.right);
            var independent = Child(root, "独立锚点", Vector3.right * 2);
            AuthorParentFollow.Bind(partial, limb);
            partial.GetComponent<ParentConstraint>().weight = .5f;
            AuthorParentFollow.Bind(dependent, child);
            AuthorParentFollow.Bind(competing, limb);
            var rotation = competing.gameObject.AddComponent<RotationConstraint>();
            rotation.AddSource(new ConstraintSource { sourceTransform = limb, weight = 1f });
            rotation.constraintActive = true;
            AuthorParentFollow.Bind(independent, limb);
            var skin = Child(root, "衣片", Vector3.zero).gameObject.AddComponent<SkinnedMeshRenderer>();
            skin.bones = new[] { independent };

            var poses = new AuthorParentFollow(root);
            limb.position += Vector3.up;
            poses.Apply();

            Assert.That(poses.HasUnsampledParentFor(skin), Is.False);
            foreach (var unresolved in new[] { child, dependent, competing })
            {
                skin.bones = new[] { unresolved };
                Assert.That(poses.HasUnsampledParentFor(skin), Is.True, unresolved.name);
            }
            AssertPose(partial, Vector3.up, Quaternion.identity);
            AssertPose(dependent, Vector3.back, Quaternion.identity);
            AssertPose(competing, Vector3.right, Quaternion.identity);
            AssertPose(independent, Vector3.right * 2 + Vector3.up, Quaternion.identity);
        }

        [Test]
        public void ParentFollowersStopAtCyclicDependencies()
        {
            var first = Child(root, "第一个锚点", Vector3.up);
            var second = Child(root, "第二个锚点", Vector3.left);
            AuthorParentFollow.Bind(first, second);
            AuthorParentFollow.Bind(second, first);
            var skin = Child(root, "衣片", Vector3.zero).gameObject.AddComponent<SkinnedMeshRenderer>();
            skin.bones = new[] { first, second };

            var poses = new AuthorParentFollow(root);
            second.position = Vector3.right;
            poses.Apply();
            Assert.That(poses.HasUnsampledParentFor(skin), Is.True);
            AssertPose(first, Vector3.up, Quaternion.identity);
            AssertPose(second, Vector3.right, Quaternion.identity);
        }

        static void AssertPose(Transform node, Vector3 position, Quaternion rotation)
        {
            Assert.That(Vector3.Distance(node.position, position), Is.LessThan(1e-5f), node.name);
            Assert.That(Quaternion.Angle(node.rotation, rotation), Is.LessThan(.06f), node.name);
        }
    }
}
