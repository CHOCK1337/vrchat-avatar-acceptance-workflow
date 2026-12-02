using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorFootwearReviewTests
    {
        [Test]
        public void HandContactRegionsReferToCompleteTrianglesInTheirOriginalSlots()
        {
            var root = new GameObject("Avatar");
            var mesh = new Mesh();
            try
            {
                Transform Child(string name, Transform parent)
                {
                    var t = new GameObject(name).transform;
                    t.SetParent(parent);
                    return t;
                }
                var left = Child("LeftHand", root.transform);
                var index = Child("Index", left);
                var tip = Child("IndexTip", index);
                var right = Child("RightHand", root.transform);
                var skin = root.AddComponent<SkinnedMeshRenderer>();
                skin.bones = new[] { left, index, tip, right };
                mesh.vertices = new Vector3[9];
                mesh.bindposes = Enumerable.Repeat(Matrix4x4.identity, 4).ToArray();
                BoneWeight Bound(int bone) => new BoneWeight { boneIndex0 = bone, weight0 = 1f };
                mesh.boneWeights = new[] { Bound(1), Bound(2), Bound(2), Bound(1), Bound(0), Bound(0), Bound(3), Bound(3), Bound(3) };
                skin.sharedMesh = mesh;
                var parts = new[] { new[] { 0, 1, 2, 3, 4, 5 }, new[] { 6, 7, 8 } };
                var regions = new AuthorHandContactRegions(skin, parts, new[] { new[] { left }, new[] { right }, new[] { index, tip } });
                var hits = new Dictionary<(int, int), long> { [(0, 0)] = 7, [(0, 1)] = 11, [(1, 0)] = 5 };
                Assert.That(regions.CountPairs(hits), Is.EqualTo(new long[] { 18, 5, 7 }));
                Assert.That(regions.Includes(2, (0, 0)), Is.True);
                Assert.That(regions.Includes(2, (0, 1)), Is.False);
                Assert.That(regions.Includes(2, (1, 0)), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void HandContactRollbackLeavesOtherFacesAloneAndKeepsSeamsTogether()
        {
            var previous = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.zero,
                Vector3.back, new Vector3(1, 0, -1), new Vector3(0, 1, -1) };
            var faces = new[] { new[] { 4, 5, 6 }, new[] { 0, 1, 2 } };
            var rollback = new AuthorFitContactRollback(previous, faces);
            var known = new Dictionary<(int, int), long> { [(0, 0)] = 1 };
            var proposal = previous.Select(p => p + Vector3.forward * .03f).ToArray();
            Assert.That(rollback.Protect(known, new Dictionary<(int, int), long> { [(0, 0)] = 2, [(1, 0)] = 1 }), Is.True);
            var partlyRestored = rollback.Restore(proposal, out int restored);
            Assert.That(restored, Is.EqualTo(4));
            Assert.That(partlyRestored.Take(4), Is.EqualTo(previous.Take(4)));
            Assert.That(partlyRestored.Skip(4), Is.EqualTo(proposal.Skip(4)));
            Assert.That(rollback.Protect(known, new Dictionary<(int, int), long> { [(0, 0)] = 2 }), Is.True);
            Assert.That(rollback.Restore(proposal, out restored), Is.EqualTo(previous));
            Assert.That(restored, Is.EqualTo(previous.Length));
        }

        [Test]
        public void GripRepairScopeRespectsDominantHandWeightsOnEitherSide()
        {
            var root = new GameObject("Avatar");
            var mesh = new Mesh();
            try
            {
                Transform Add(string name, Transform parent)
                {
                    var child = new GameObject(name).transform;
                    child.SetParent(parent, false);
                    return child;
                }
                var left = Add("Left hand", root.transform);
                var right = Add("Right hand", root.transform);
                var renderer = root.AddComponent<SkinnedMeshRenderer>();
                renderer.bones = new[] { Add("Left digit", left), Add("Right digit", right), root.transform };
                mesh.vertices = new Vector3[4];
                mesh.bindposes = Enumerable.Repeat(Matrix4x4.identity, 3).ToArray();
                mesh.boneWeights = new[]
                {
                    new BoneWeight { boneIndex0 = 0, weight0 = .6f, boneIndex1 = 2, weight1 = .4f },
                    new BoneWeight { boneIndex0 = 1, weight0 = 1f },
                    new BoneWeight { boneIndex0 = 0, weight0 = .5f, boneIndex1 = 2, weight1 = .5f },
                    new BoneWeight { boneIndex0 = 2, weight0 = 1f }
                };
                renderer.sharedMesh = mesh;
                Assert.That(AuthorFitGripReview.HandVertices(renderer, left, right),
                    Is.EqualTo(new[] { AuthorHandPoses.Left, AuthorHandPoses.Right, 0, 0 }));
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void GeneratedBoundsIncludeBentAndExtendedPosesWithoutChangingTheReviewRig()
        {
            var avatar = new GameObject("Avatar");
            var root = new GameObject("Root").transform;
            root.SetParent(avatar.transform, false);
            var joint = new GameObject("Joint").transform;
            joint.SetParent(root, false);
            var mesh = new Mesh();
            var skin = avatar.AddComponent<SkinnedMeshRenderer>();
            var original = new Bounds(Vector3.zero, Vector3.one * .2f);
            GameObject review = null;
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.right * .04f, Vector3.up * .04f };
                mesh.triangles = new[] { 0, 1, 2 };
                mesh.bindposes = new[] { Matrix4x4.identity };
                var weight = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                mesh.boneWeights = new[] { weight, weight, weight };
                skin.sharedMesh = mesh;
                skin.bones = new[] { joint };
                skin.rootBone = root;
                skin.localBounds = original;
                review = Object.Instantiate(avatar);
                var posed = review.GetComponent<SkinnedMeshRenderer>();
                Assert.That(AuthorFitBuiltReview.SameBoundsBasis(skin, avatar.transform, posed, review.transform), Is.True);
                var poses = new[] { Vector3.left * .8f, Vector3.up * 1.2f };
                var measured = new Bounds[poses.Length];
                Assert.That(AuthorSkinnedBounds.ExpandToSampledPoses(skin, posed, capture =>
                {
                    for (int i = 0; i < poses.Length; i++)
                    {
                        posed.bones[0].localPosition = poses[i];
                        measured[i] = AuthorSkinnedBounds.MeasurePose(posed);
                        capture();
                    }
                    posed.bones[0].localPosition = Vector3.zero;
                }), Is.True);
                var saved = skin.localBounds;
                saved.Expand(.000002f);
                Assert.That(saved.Contains(original.min) && saved.Contains(original.max), Is.True);
                Assert.That(measured.All(b => saved.Contains(b.min) && saved.Contains(b.max)), Is.True);
                Assert.That(measured.All(b => !original.Contains(b.center)), Is.True);
                Assert.That(posed.localBounds, Is.EqualTo(original));
                Assert.That(joint.localPosition, Is.EqualTo(Vector3.zero));

                posed.rootBone = posed.bones[0];
                Assert.That(AuthorFitBuiltReview.SameBoundsBasis(skin, avatar.transform, posed, review.transform), Is.False);
            }
            finally
            {
                if (review) Object.DestroyImmediate(review);
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void ShapeSwitchRendersTheNewSilhouetteOnTheVeryNextDraw()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Requires an editor graphics device.");
            var source = new GameObject("Source");
            var mesh = new Mesh();
            var material = new Material(Shader.Find("Unlit/Color")) { color = Color.red };
            var texture = new Texture2D(96, 96, TextureFormat.RGB24, false);
            var camera = new AuthorFootwearCamera { Distance = 2f };
            var oldTarget = RenderTexture.active;
            GameObject copy = null;
            try
            {
                var skin = source.AddComponent<SkinnedMeshRenderer>();
                skin.forceMatrixRecalculationPerRender = false;
                mesh.vertices = new[] { new Vector3(-.32f,-.12f,0), new Vector3(-.06f,-.12f,0), new Vector3(-.19f,.13f,0) };
                mesh.triangles = new[] { 0, 1, 2, 2, 1, 0 };
                mesh.bindposes = new[] { Matrix4x4.identity };
                var weight = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                mesh.boneWeights = new[] { weight, weight, weight };
                var delta = Vector3.right * .38f;
                mesh.AddBlendShapeFrame("Move", 100f, new[] { delta, delta, delta }, new Vector3[3], new Vector3[3]);
                skin.sharedMesh = mesh; skin.bones = new[] { source.transform }; skin.rootBone = source.transform;
                skin.localBounds = new Bounds(Vector3.zero, Vector3.one);
                skin.sharedMaterial = material;
                copy = Object.Instantiate(source);
                camera.Open(copy);
                var garment = copy.GetComponent<SkinnedMeshRenderer>();
                var viewport = new Rect(0, 0, 96, 96);
                var before = ReadSilhouette(camera, viewport, texture);
                garment.SetBlendShapeWeight(0, 100);
                var after = ReadSilhouette(camera, viewport, texture);
                Assert.That(before.Count(on => on), Is.GreaterThan(30));
                Assert.That(after.Count(on => on), Is.GreaterThan(30));
                Assert.That(before.Zip(after, (a,b) => a != b).Count(moved => moved), Is.GreaterThan(60));
                Assert.That(skin.forceMatrixRecalculationPerRender, Is.False);
                Assert.That(skin.GetBlendShapeWeight(0), Is.Zero);
            }
            finally
            {
                RenderTexture.active = oldTarget;
                camera.Dispose();
                if (copy) Object.DestroyImmediate(copy);
                Object.DestroyImmediate(source); Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(material); Object.DestroyImmediate(texture);
            }
        }

        static bool[] ReadSilhouette(AuthorFootwearCamera camera, Rect viewport, Texture2D texture)
        {
            camera.Dirty = true;
            RenderTexture.active = (RenderTexture)camera.Render(viewport);
            texture.ReadPixels(viewport, 0, 0);
            texture.Apply();
            return texture.GetPixels32().Select(pixel => pixel.r > 150 && pixel.g < 60).ToArray();
        }

        [Test]
        public void OriginalLayerReviewKeepsVisibleSkinAndStaticMeshesOutsideTheOutfit()
        {
            var avatar = new GameObject("Target");
            var mesh = new Mesh();
            GameObject Child(Transform parent, string name)
            {
                var child = new GameObject(name);
                child.transform.SetParent(parent, false);
                return child;
            }
            SkinnedMeshRenderer Skin(Transform parent, string name)
            {
                var skin = Child(parent, name).AddComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = mesh;
                return skin;
            }

            try
            {
                var outfit = Child(avatar.transform, "New clothes");
                outfit.AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
                Skin(outfit.transform, "Layer");
                var body = Skin(avatar.transform, "Body");
                var anotherSkin = Skin(avatar.transform, "Body");
                var staticLayer = Child(avatar.transform, "Body");
                staticLayer.AddComponent<MeshFilter>().sharedMesh = mesh;
                var staticRenderer = staticLayer.AddComponent<MeshRenderer>();
                Skin(avatar.transform, "Disabled").enabled = false;
                Skin(avatar.transform, "Inactive").gameObject.SetActive(false);
                Skin(avatar.transform, "Hidden").forceRenderingOff = true;
                Child(avatar.transform, "Empty").AddComponent<SkinnedMeshRenderer>();

                var all = avatar.GetComponentsInChildren<Renderer>(true);
                Assert.That(AuthorFootwearReview.VisibleOriginalLayers(all, outfit.transform, body),
                    Is.EquivalentTo(new Renderer[] { anotherSkin, staticRenderer }));
            }
            finally
            {
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test] public void IsolationKeepsOriginalVisibilityAcrossEveryComparison()
        {
            for (int role = 0; role < 3; role++)
                for (int mode = 0; mode < 3; mode++)
                {
                    Assert.That(AuthorFootwearReview.Visible(false, role, mode), Is.False);
                    bool expected = mode == 0 || (mode == 1 && role != 1) || (mode == 2 && role == 2);
                    Assert.That(AuthorFootwearReview.Visible(true, role, mode), Is.EqualTo(expected));
                }
        }

        [Test]
        public void LayerToggleMustRestoreTheSelectedLayerWithoutTakingOverTheOthers()
        {
            AuthorFitLayerToggle.Readback Frames(params bool[] layer) => new AuthorFitLayerToggle.Readback {
                Targets = new[] { 1 },
                RenderPaths = new[] { "Body", "Underlay", "Tail", "Dress" },
                Menus = new[] { "Dress toggle" },
                Worn = new[] { true, false, true, false, true },
                Visible = layer.Select((shown, i) => new[] { true, shown, true, i % 2 == 0 }).ToArray(),
            };
            var original = Frames(true, true, true, true, true);
            var trial = Frames(false, true, false, true, false);
            Assert.DoesNotThrow(() => AuthorFitLayerToggle.ValidateReadback(original, trial));

            trial.Visible[3][1] = false;
            Assert.Throws<System.InvalidOperationException>(() => AuthorFitLayerToggle.ValidateReadback(original, trial));
            trial.Visible[3][1] = true;
            trial.Visible[2][2] = false;
            Assert.Throws<System.InvalidOperationException>(() => AuthorFitLayerToggle.ValidateReadback(original, trial));
        }

        [Test]
        public void LayerToggleBatchChecksEachSelectedLayerAndKeepsUnselectedVisibility()
        {
            var worn = new[] { true, false, true, false, true };
            var original = new AuthorFitLayerToggle.Readback {
                Targets = new[] { 1, 2 },
                RenderPaths = new[] { "Body", "Underlay", "Tail", "Hair", "Cape" },
                Menus = new[] { "Cape toggle" },
                Worn = worn,
                Visible = worn.Select((on, i) => new[] { true, true, i != 1, true, on }).ToArray(),
            };
            var trial = new AuthorFitLayerToggle.Readback {
                Targets = original.Targets,
                RenderPaths = original.RenderPaths,
                Menus = original.Menus,
                Worn = worn,
                Visible = original.Visible.Select((visibility, i) =>
                    visibility.Select((shown, target) => shown && (!worn[i] || !original.Targets.Contains(target))).ToArray()).ToArray(),
            };
            Assert.DoesNotThrow(() => AuthorFitLayerToggle.ValidateReadback(original, trial));
            trial.Visible[1][2] = true;
            Assert.That(Assert.Throws<System.InvalidOperationException>(() => AuthorFitLayerToggle.ValidateReadback(original, trial)).Message,
                Does.Contain("Tail"));
            trial.Visible[1][2] = false;
            trial.Visible[2][3] = false;
            Assert.That(Assert.Throws<System.InvalidOperationException>(() => AuthorFitLayerToggle.ValidateReadback(original, trial)).Message,
                Does.Contain("Hair"));
        }

        [Test]
        public void LocalPatchUsesTheDominantContactAndRequiresEachLayerToPass()
        {
            var front = new[] { new Vector3(.01f, 0, .09f), new Vector3(.03f, 0, .1f), new Vector3(.02f, .02f, .12f) };
            var isolated = new Vector3(0, .01f, -.08f);
            var patch = AuthorFitLocalPatch.Cluster(front.Concat(new[] { isolated }).ToArray(), .05f);
            Assert.That(patch, Is.EquivalentTo(front));
            Assert.That(AuthorFitLocalPatch.LayersPreserved(new long[] { 95, 126, 0 }, new long[] { 18, 126, 0 }), Is.True);
            Assert.That(AuthorFitLocalPatch.LayersPreserved(new long[] { 95, 126, 0 }, new long[] { 18, 127, 0 }), Is.False);
        }
    }
}
