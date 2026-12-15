
using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorGarmentReportReviewTests
    {
        string folder;
        GameObject sceneAvatar;
        Mesh garmentMesh, bodyMesh;
        AuthorGarmentFitBuild.FitReport report;
        AuthorGarmentFitBuild.PartReport row;

        [SetUp]
        public void CreateCandidate()
        {
            folder = "Assets/AWFitReport-" + Guid.NewGuid().ToString("N");
            AuthorAssets.Folder(folder);
            garmentMesh = NewMesh("Part");
            bodyMesh = NewMesh("Body");
            sceneAvatar = new GameObject("Avatar");
            Part(sceneAvatar.transform, "Actual Body", bodyMesh);
            var outfit = new GameObject("Actual Outfit").transform;
            outfit.SetParent(sceneAvatar.transform, false);
            Part(outfit, "Sleeve", garmentMesh);
            report = new AuthorGarmentFitBuild.FitReport {
                targetBody = "Actual Body", status = "NeedsReview", preview = folder + "/Preview.prefab"
            };
            row = new AuthorGarmentFitBuild.PartReport {
                path = "Sleeve", meshAsset = AssetDatabase.GetAssetPath(garmentMesh), builtAfter = new long[] { 0, 2, 3, 2 }
            };
        }

        [TearDown]
        public void RemoveCandidate()
        {
            if (sceneAvatar) Object.DestroyImmediate(sceneAvatar);
            AssetDatabase.DeleteAsset(folder);
        }

        Mesh NewMesh(string name)
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.up, Vector3.right }, triangles = new[] { 0, 1, 2 } };
            AssetDatabase.CreateAsset(mesh, folder + "/" + name + ".asset");
            return mesh;
        }

        static void Part(Transform parent, string label, Mesh mesh)
        {
            var child = new GameObject(label);
            child.transform.SetParent(parent, false);
            child.AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
        }

        [Test]
        public void LegacyReportBindsRecordedGeneratedMeshAndRefusesAnotherPreview()
        {
            report.version = 1;
            var good = PrefabUtility.SaveAsPrefabAsset(sceneAvatar, report.preview);
            var binding = AuthorGarmentFitReportReview.Resolve(good, report, row);
            Assert.AreEqual("Actual Outfit", binding.outfit.name);
            Assert.AreEqual(garmentMesh, binding.garment.sharedMesh);
            Assert.AreEqual(bodyMesh, binding.body.sharedMesh);
            AuthorAssets.Folder(folder + "/Other");
            var unrelated = PrefabUtility.SaveAsPrefabAsset(sceneAvatar, folder + "/Other/Preview.prefab");
            Assert.Throws<InvalidOperationException>(() => AuthorGarmentFitReportReview.Resolve(unrelated, report, row));
        }

        [Test]
        public void PersistentReportFollowsMoveAndRejectsDuplicatePath()
        {
            var original = PrefabUtility.SaveAsPrefabAsset(sceneAvatar, report.preview);
            report.previewId = AuthorAssets.ObjectId(original);
            report.targetBodyMeshId = AuthorAssets.ObjectId(bodyMesh);
            report.outfitPath = "Actual Outfit";
            row.candidateMeshId = AuthorAssets.ObjectId(garmentMesh);
            string moved = folder + "/Renamed.prefab";
            Assert.IsEmpty(AssetDatabase.MoveAsset(report.preview, moved));
            Assert.IsEmpty(AssetDatabase.MoveAsset(row.meshAsset, folder + "/RenamedPiece.asset"));
            var restored = AssetDatabase.LoadAssetAtPath<GameObject>(moved);
            Assert.AreEqual("Sleeve", AuthorGarmentFitReportReview.Resolve(restored, report, row).garment.name);
            Part(sceneAvatar.transform.Find("Actual Outfit"), "Sleeve", NewMesh("Other"));
            PrefabUtility.SaveAsPrefabAsset(sceneAvatar, moved);
            Assert.Throws<InvalidOperationException>(() =>
                AuthorGarmentFitReportReview.Resolve(AssetDatabase.LoadAssetAtPath<GameObject>(moved), report, row));
        }

        [Test]
        public void LegacyFootwearReceiptRebindsBodyAndSocksButRequiresFreshPoseChecks()
        {
            var sock = NewMesh("Socks");
            var body = sceneAvatar.transform.Find("Actual Body").GetComponent<SkinnedMeshRenderer>();
            var outfit = sceneAvatar.transform.Find("Actual Outfit");
            Part(outfit, "Socks", sock);
            var socks = outfit.Find("Socks").GetComponent<SkinnedMeshRenderer>();
            report.parts.Add(row);
            row.originalLayerContacts = new[] { new AuthorGarmentFitBuild.OriginalLayerContact {
                path = "Tail", crossings = new long[] { 0, 0, 1, 0 }
            }};
            row.handChecks = new[] { new AuthorGarmentFitBuild.HandCheck { before = 2, after = 1 } };
            report.parts.Add(new AuthorGarmentFitBuild.PartReport {
                path = "Socks", candidateMeshId = AuthorAssets.ObjectId(sock), builtAfter = new long[4]
            });
            var fittedBody = NewMesh("CoveredBody");
            var fittedSock = NewMesh("CoveredSock");
            var preview = FootwearCandidate(body, fittedBody, socks, fittedSock);
            var originalReport = folder + "/" + AuthorGarmentFitBuild.ReportName;
            var originalText = File.ReadAllText(originalReport);

            var current = AuthorGarmentFitReportReview.Load(preview, out var message);
            Assert.IsNull(message);
            Assert.IsNotNull(current);
            Assert.AreEqual("NeedsReview", current.status);
            Assert.AreEqual(AuthorAssets.ObjectId(preview), current.previewId);
            Assert.AreEqual(2, current.parts.Count);
            Assert.IsTrue(current.parts.TrueForAll(part => part.recheckPose && !AuthorGarmentFitReportReview.HasPoseCounts(part)));
            Assert.IsNull(current.parts[0].originalLayerContacts);
            Assert.IsNull(current.parts[0].handChecks);
            Assert.AreEqual(garmentMesh, AuthorGarmentFitReportReview.Resolve(preview, current, current.parts[0]).garment.sharedMesh);
            var binding = AuthorGarmentFitReportReview.Resolve(preview, current, current.parts[1]);
            Assert.AreEqual(fittedBody, binding.body.sharedMesh);
            Assert.AreEqual(fittedSock, binding.garment.sharedMesh);
            Assert.AreEqual(originalText, File.ReadAllText(originalReport));
        }

        [Test]
        public void FootwearReceiptRefusesChangedGarmentOrMismatchedDirectReport()
        {
            report.parts.Add(row);
            var body = sceneAvatar.transform.Find("Actual Body").GetComponent<SkinnedMeshRenderer>();
            var preview = FootwearCandidate(body, NewMesh("CoveredBody"));
            var path = AssetDatabase.GetAssetPath(preview);
            var garment = sceneAvatar.transform.Find("Actual Outfit/Sleeve").GetComponent<SkinnedMeshRenderer>();
            garment.sharedMesh = NewMesh("UnexpectedSleeve");
            preview = PrefabUtility.SaveAsPrefabAsset(sceneAvatar, path);
            Assert.IsNull(AuthorGarmentFitReportReview.Load(preview, out var message));
            StringAssert.Contains("Actual Outfit/Sleeve", message);

            garment.sharedMesh = garmentMesh;
            preview = PrefabUtility.SaveAsPrefabAsset(sceneAvatar, path);
            Assert.IsNotNull(AuthorGarmentFitReportReview.Load(preview, out _));
            WriteJson(folder + "/Footwear/" + AuthorGarmentFitBuild.ReportName, report);
            Assert.IsNull(AuthorGarmentFitReportReview.Load(preview, out message));
            StringAssert.Contains("身份不匹配", message);
        }

        GameObject FootwearCandidate(SkinnedMeshRenderer body, Mesh fittedBody, SkinnedMeshRenderer socks = null, Mesh fittedSock = null)
        {
            var source = PrefabUtility.SaveAsPrefabAsset(sceneAvatar, report.preview);
            report.previewId = AuthorAssets.ObjectId(source);
            report.targetBodyMeshId = AuthorAssets.ObjectId(body.sharedMesh);
            report.outfitPath = "Actual Outfit";
            WriteJson(folder + "/" + AuthorGarmentFitBuild.ReportName, report);
            AuthorAssets.Folder(folder + "/Footwear");
            var preview = folder + "/Footwear/Preview.prefab";
            var receipt = new AuthorToeCoverageVariant.Record { source = report.preview, preview = preview, verified = true };
            void Cover(SkinnedMeshRenderer skin, Mesh replacement)
            {
                receipt.layers.Add(new AuthorToeCoverageVariant.LayerRecord {
                    path = AnimationUtility.CalculateTransformPath(skin.transform, sceneAvatar.transform),
                    sourceMesh = AuthorAssets.ObjectId(skin.sharedMesh), markedMesh = AssetDatabase.GetAssetPath(replacement)
                });
                skin.sharedMesh = replacement;
            }
            Cover(body, fittedBody);
            if (socks) Cover(socks, fittedSock);
            var candidate = PrefabUtility.SaveAsPrefabAsset(sceneAvatar, preview);
            WriteJson(folder + "/Footwear/" + AuthorToeCoverageVariant.Receipt, receipt);
            return candidate;
        }

        static void WriteJson(string path, object data)
        {
            File.WriteAllText(path, JsonUtility.ToJson(data, true));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        }

        [Test]
        public void BuiltReportFollowsMovedMeshOnlyWhenTheWholeOutfitIsUnique()
        {
            var sourceOutfit = sceneAvatar.transform.Find("Actual Outfit");
            var sourceBody = sceneAvatar.transform.Find("Actual Body").GetComponent<SkinnedMeshRenderer>();
            var sleeve = sourceOutfit.Find("Sleeve").GetComponent<SkinnedMeshRenderer>();
            var liningMesh = NewMesh("Lining");
            Part(sourceOutfit, "Lining", liningMesh);
            var builtAvatar = Object.Instantiate(sceneAvatar);
            try
            {
                var flattened = builtAvatar.transform.Find("Actual Outfit");
                var armature = new GameObject("Armature").transform;
                armature.SetParent(builtAvatar.transform, false);
                var moved = flattened.Find("Sleeve");
                moved.SetParent(armature, false);
                moved.name = "Built Sleeve";
                flattened.Find("Lining").SetParent(armature, false);
                Object.DestroyImmediate(flattened.gameObject);

                var mapped = AuthorGarmentFitReportReview.ResolveBuilt(sceneAvatar.transform, sourceOutfit, sourceBody, builtAvatar.transform);
                Assert.IsNull(mapped.outfit);
                Assert.AreEqual(2, mapped.owned.Length);
                Assert.AreEqual(moved.GetComponent<SkinnedMeshRenderer>(), mapped.parts[sleeve]);
                Part(armature, "Duplicate", garmentMesh);
                Assert.Throws<InvalidOperationException>(() =>
                    AuthorGarmentFitReportReview.ResolveBuilt(sceneAvatar.transform, sourceOutfit, sourceBody, builtAvatar.transform));
            }
            finally { Object.DestroyImmediate(builtAvatar); }
        }

        [Test]
        public void BodyClearGarmentRecordsVisibleOriginalLayerAndRefusesAnAmbiguousReopen()
        {
            var avatar = sceneAvatar.transform;
            var outfit = avatar.Find("Actual Outfit");
            var body = avatar.Find("Actual Body").GetComponent<SkinnedMeshRenderer>();
            var sleeve = outfit.Find("Sleeve").GetComponent<SkinnedMeshRenderer>();
            sleeve.rootBone = sleeve.transform;
            sleeve.bones = new[] { sleeve.transform };
            garmentMesh.bindposes = new[] { Matrix4x4.identity };
            var weight = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
            garmentMesh.boneWeights = new[] { weight, weight, weight };

            var tailMesh = NewMesh("Tail");
            tailMesh.vertices = new[] { new Vector3(.25f, .2f, -1), new Vector3(.25f, .2f, 1), new Vector3(.25f, .6f, 0) };
            var tailObject = new GameObject("Original Tail");
            tailObject.transform.SetParent(avatar, false);
            tailObject.AddComponent<MeshFilter>().sharedMesh = tailMesh;
            var tail = tailObject.AddComponent<MeshRenderer>();
            Part(avatar, "Hidden", tailMesh);
            avatar.Find("Hidden").gameObject.SetActive(false);
            var effect = new GameObject("Visible Particles");
            effect.transform.SetParent(avatar, false);
            effect.AddComponent<ParticleSystem>();
            Assert.IsTrue(effect.GetComponent<ParticleSystemRenderer>());

            report.status = "Preview";
            row.builtAfter = new long[4];
            report.parts.Add(row);
            var originals = AuthorFootwearReview.VisibleOriginalLayers(avatar.GetComponentsInChildren<Renderer>(true), outfit, body);
            CollectionAssert.AreEqual(new Renderer[] { tail }, originals);
            AuthorFitBuiltReview.RecordOriginalLayerContacts(report, avatar,
                new Dictionary<AuthorGarmentFitBuild.PartReport, SkinnedMeshRenderer> { { row, sleeve } }, originals,
                pose => tail.transform.localPosition = pose % 2 == 0 ? Vector3.zero : Vector3.right * 2, null);

            Assert.AreEqual(Vector3.zero, tail.transform.localPosition);
            Assert.That(report.status, Is.EqualTo("NeedsReview"));
            Assert.That(row.needsReview, Is.True);
            CollectionAssert.AreEqual(new long[4], row.builtAfter);
            var recorded = JsonUtility.FromJson<AuthorGarmentFitBuild.FitReport>(JsonUtility.ToJson(report)).parts[0].originalLayerContacts;
            Assert.That(recorded, Has.Length.EqualTo(1));
            Assert.That(recorded[0].path, Is.EqualTo("Original Tail"));
            CollectionAssert.AreEqual(new long[] { 1, 0, 1, 0 }, recorded[0].crossings);
            Assert.AreEqual(tail, AuthorGarmentFitReportReview.ResolveOriginalLayer(avatar, originals, recorded[0]));
            tailObject.name = "Moved Tail";
            Assert.AreEqual(tail, AuthorGarmentFitReportReview.ResolveOriginalLayer(avatar, originals, recorded[0]));
            avatar.Find("Hidden").gameObject.SetActive(true);
            originals = AuthorFootwearReview.VisibleOriginalLayers(avatar.GetComponentsInChildren<Renderer>(true), outfit, body);
            Assert.Throws<InvalidOperationException>(() => AuthorGarmentFitReportReview.ResolveOriginalLayer(avatar, originals, recorded[0]));
            tailObject.name = "Original Tail";
            avatar.Find("Hidden").name = "Original Tail";
            Assert.Throws<InvalidOperationException>(() => AuthorGarmentFitReportReview.ResolveOriginalLayer(avatar, originals, recorded[0]));
        }

        [Test]
        public void EditedVariantDoesNotInheritOldOriginalLayerCounts()
        {
            var prefab = PrefabUtility.SaveAsPrefabAsset(sceneAvatar, report.preview);
            report.previewId = AuthorAssets.ObjectId(prefab);
            row.originalLayerContacts = new[] { new AuthorGarmentFitBuild.OriginalLayerContact {
                path = "Original Tail", meshId = AuthorAssets.ObjectId(garmentMesh), crossings = new long[] { 1, 0, 1, 0 }
            }};
            report.parts.Add(row);
            var variant = AuthorFitVariant.Save(prefab, report, "Changed", clone => clone.transform.Find("Actual Outfit").localPosition = Vector3.up, "Edited");
            var path = System.IO.Path.GetDirectoryName(AssetDatabase.GetAssetPath(variant)) + "/" + AuthorGarmentFitBuild.ReportName;
            var next = JsonUtility.FromJson<AuthorGarmentFitBuild.FitReport>(AssetDatabase.LoadAssetAtPath<TextAsset>(path).text);
            Assert.That(next.parts[0].originalLayerContacts, Is.Null.Or.Empty);
            Assert.That(next.status, Is.EqualTo("NeedsReview"));
            Assert.That(row.originalLayerContacts, Has.Length.EqualTo(1));
        }
    }

    public sealed class AuthorGarmentReportComparisonTests
    {
        [Test]
        public void GarmentOverlapIgnoresOpenGapAndFabricAlreadyVisible()
        {
            Color32 skin = new Color32(255, 200, 200, 255);
            Color32 cloth = new Color32(90, 20, 30, 255);
            Color32 background = new Color32(20, 15, 30, 255);
            var mask = new Color32[3];
            var counts = AuthorFootwearReview.TallyGarmentOverlap(new[] { skin, skin, cloth },
                new[] { cloth, background, cloth }, new[] { background, background, background }, mask);
            Assert.AreEqual(2, counts.bodyChanged);
            Assert.AreEqual(1, counts.garmentOverlap);
            Assert.Greater(mask[0].a, 0);
            Assert.AreEqual(0, mask[1].a);
            Assert.AreEqual(0, mask[2].a);
        }

        [Test]
        public void GarmentOverlapRecoversDarkFabricAndKeepsRealOpenings()
        {
            Color32 skin = new Color32(215, 165, 178, 255);
            Color32 black = new Color32(0, 0, 1, 255);
            Color32 cloth = new Color32(90, 20, 30, 255);
            Color32 contrast = new Color32(138, 177, 222, 255);
            var worn = new[] { skin, skin, black, skin };
            var withoutOpponent = new[] { black, black, black, cloth };
            var mask = new Color32[worn.Length];

            var normal = AuthorFootwearReview.TallyGarmentOverlap(worn, withoutOpponent,
                new[] { black, black, black, black }, mask);
            Assert.That(normal.bodyChanged, Is.EqualTo(3));
            Assert.That(normal.garmentOverlap, Is.EqualTo(1));

            int recovered = AuthorFootwearReview.AddGarmentOverlap(worn, withoutOpponent,
                new[] { black, contrast, black, cloth }, new[] { contrast, contrast, contrast, contrast }, mask);
            Assert.That(recovered, Is.EqualTo(1));
            Assert.That(mask[0].a, Is.GreaterThan(0));
            Assert.That(mask[1].a, Is.Zero, "The opening has no fabric in either backdrop.");
            Assert.That(mask[2].a, Is.Zero, "Fabric already visible in the worn frame is not exposed skin.");
            Assert.That(mask[3].a, Is.GreaterThan(0));
        }

        [Test]
        public void VerifiedMenuRequiresUniqueFullRoute()
        {
            const string exact = "服装 › 绷带";
            Assert.AreEqual(1, AuthorGarmentFitReportReview.MenuIndex(new[] { "原菜单 › 绷带", exact }, exact));
            Assert.Throws<InvalidOperationException>(() => AuthorGarmentFitReportReview.MenuIndex(new[] { exact }, "绷带"));
            Assert.Throws<InvalidOperationException>(() => AuthorGarmentFitReportReview.MenuIndex(new[] { exact, exact }, exact));
        }
    }
}
