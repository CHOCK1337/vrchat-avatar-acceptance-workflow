using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal enum AuthorFastMaterialStatus { Eligible, Unsupported, NeedsReview, NeedsBaseline }

    internal readonly struct AuthorFastMaterialDecision
    {
        internal readonly AuthorFastMaterialStatus status;
        internal readonly string reason, stamp;

        internal AuthorFastMaterialDecision(AuthorFastMaterialStatus status, string reason, string stamp = null)
        {
            this.status = status;
            this.reason = reason;
            this.stamp = stamp;
        }
    }

    internal static class AuthorFastMaterialGuard
    {
        internal const string Property = "_ShadowStrength";
        const string ProductId = "811c1bf0f0e54107bc605616829216c4";
        const string TargetId = "1ddd3e28a54742e1a5789e26cd0d2108";
        const string MaterialId = "8641ae53999219141a0f73553b93867a:2100000";
        const string ShaderId = "3c79b10c7e0b2784aaa4c2f8dd17d55e:4800000";
        const string MaterialPath = "Assets/relee/Glitch/Materials/glitch.mat";
        const string SourceId = "93026d5c44a64ce4c912377b69c29c69:369337929899771130";
        const string SourceBodyId = "b9629c940ca5a254a823b0b683a50844:6874068358335044269";
        const string TargetBodyId = "118b879451ac28447a424e9ae0692c3e:6529682443306240231";
        const string ReverseProfileId = "184d040d9ecccda499022ab58936620d:4900000";
        const string ForwardProfileId = "7337ed543fc37b44c996493c153dfb6b:4900000";
        const string ProviderRoot = "Assets/OutfitRetargetingSystem/";
        const string RecipeStamp = "635407d3f2ebbf1acf170eaa8038de9062cd9b03c2884cd38ee0ff8b3da2606e";
        const string OriginalMeshStamp = "579ecdbbc9a2b330b44d0223502f82e84bd509159082b30366e85bff15972e05";
        const string MaterialShapeStamp = "c69fa825d31dca5493aa357124c58fe990b3af85a016efba892b206574fcbd14";
        const string ShaderStamp = "d8bcee18e944f8ca778bffe701a572fe552bf770e6d9f8e900a8c41d685653f1";
        const int ReceiptVersion = 1;
        static readonly string[] VerifiedParts = { "crop_windbreak", "goggle", "shirring_pants" };
        static readonly string[] RecipeFiles =
        {
            "Assets/Amatousagi/Chiffon/FBX/Chiffon_ver1.0.0.fbx",
            "Assets/Amatousagi/Salt/FBX/Salt.fbx",
            ProviderRoot + "Editor/OutfitRetargetingSystem.dll",
            ProviderRoot + "Editor/Template.fbx",
            ProviderRoot + "Editor/avatar_data_chiffon.json",
            ProviderRoot + "Editor/avatar_data_template.json",
            ProviderRoot + "Editor/config_chiffon2template.json",
            ProviderRoot + "Editor/deformation_Chiffon_to_template_Breasts_big.npz",
            ProviderRoot + "Editor/deformation_Chiffon_to_template_Breasts_small.npz",
            ProviderRoot + "Editor/deformation_Chiffon_to_template_Foot_HighHeel.npz",
            ProviderRoot + "Editor/deformation_chiffon_to_template.npz",
            ProviderRoot + "Editor/pose_basis_Chiffon.json",
            ProviderRoot + "Editor/pose_basis_template.json",
            ProviderRoot + "Editor/posediff_chiffon_to_template.json",
            ProviderRoot + "Editor/salt/avatar_data_salt.json",
            ProviderRoot + "Editor/salt/config_template2salt.json",
            ProviderRoot + "Editor/salt/deformation_template_to_salt.npz",
            ProviderRoot + "Editor/salt/deformation_template_to_salt_Breasts_small.npz",
            ProviderRoot + "Editor/salt/deformation_template_to_salt_Chest_flat.npz",
            ProviderRoot + "Editor/salt/deformation_template_to_salt_breasts_big.npz",
            ProviderRoot + "Editor/salt/deformation_template_to_salt_highheels.npz",
            ProviderRoot + "Editor/salt/pose_basis_salt.json",
            ProviderRoot + "Editor/salt/posediff_template_to_salt.json",
            ProviderRoot + "SuperMochiFitter/Editor/OutfitRetargetingSystem.exe"
        };

        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static readonly Regex ShadowLine = new Regex(
            @"(?m)^(    - _ShadowStrength: )([+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?)(?=\r?$)",
            RegexOptions.CultureInvariant);
        static readonly Regex FloatBlock = new Regex(@"(?m)^    m_Floats:\r?\n(?:    - [^\r\n]+\r?\n|      [^\r\n]+\r?\n)*",
            RegexOptions.CultureInvariant);

        [Serializable] internal sealed class Receipt
        {
            public int version;
            public string route, mapping, geometry, dependencies, materialShape, materialBytes, sourceKey, manifestInput;
            public float shadow;
        }

        readonly struct Probe
        {
            internal readonly AuthorFastMaterialDecision failure;
            internal readonly Receipt snapshot;

            internal Probe(Receipt snapshot) { this.snapshot = snapshot; failure = default; }
            internal Probe(AuthorFastMaterialStatus status, string reason)
            {
                snapshot = null;
                failure = new AuthorFastMaterialDecision(status, reason);
            }
        }

        internal static bool SupportsTarget(AuthorProject project, AuthorTarget target) =>
            project && project.productId == ProductId && target != null && target.id == TargetId &&
            project.targets.Contains(target);

        static string ReceiptPath(AuthorProject project, AuthorTarget target) =>
            "Library/AvatarWorkbenchAuthor/FastMaterial/" + AuthorAssets.SafeId(project.productId) +
            "/" + AuthorAssets.SafeId(target.id) + ".json";

        internal static AuthorBaselineRecordResult Seed(AuthorProject project, AuthorTarget target)
        {
            if (!SupportsTarget(project, target))
                return new AuthorBaselineRecordResult(AuthorBaselineRecordStatus.Unsupported,
                    "快速更新试用只开放给现有 Glitch／Chiffon → Salt 样例。");
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                return new AuthorBaselineRecordResult(AuthorBaselineRecordStatus.EditorBusy,
                    "Unity 正在编译或导入资产。完成后请再点「记录当前有效转换」。");

            Receipt snapshot;
            try
            {
                var validation = AuthorService.Validate(project, target);
                if (!string.IsNullOrEmpty(validation))
                    return new AuthorBaselineRecordResult(AuthorBaselineRecordStatus.NeedsReview, validation);

                var manifestInput = AuthorAssets.ReadManifest(project, target)?.input;
                if (!target.converted || string.IsNullOrEmpty(target.convertedFor) || string.IsNullOrEmpty(manifestInput))
                    return new AuthorBaselineRecordResult(AuthorBaselineRecordStatus.NeedsCurrentBuild,
                        "先接回一次完整转换并提交候选，再记录基线。");

                var sourceKey = AuthorAssets.SourceKey(project, target);
                if (target.convertedFor != sourceKey || !AuthorAssets.Current(project, target))
                    return ChangedBuild();

                var result = Inspect(project, target);
                snapshot = result.snapshot;
                if (snapshot == null)
                {
                    var status = result.failure.status switch
                    {
                        AuthorFastMaterialStatus.Unsupported => AuthorBaselineRecordStatus.Unsupported,
                        AuthorFastMaterialStatus.NeedsBaseline => AuthorBaselineRecordStatus.NeedsCurrentBuild,
                        _ => AuthorBaselineRecordStatus.NeedsReview
                    };
                    return new AuthorBaselineRecordResult(status, result.failure.reason);
                }
                if (snapshot.sourceKey != sourceKey || snapshot.sourceKey != target.convertedFor ||
                    snapshot.manifestInput != manifestInput || !AuthorAssets.Current(project, target))
                    return ChangedBuild();
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                error is InvalidOperationException || error is ArgumentException)
            {
                return new AuthorBaselineRecordResult(AuthorBaselineRecordStatus.ReadFailed,
                    "无法读取输入或上次成品。请检查文件是否被占用、刷新资产后重试。\n" + error.Message);
            }

            return StoreReceipt(ReceiptPath(project, target), snapshot);
        }

        static AuthorBaselineRecordResult ChangedBuild() =>
            new AuthorBaselineRecordResult(AuthorBaselineRecordStatus.NeedsCurrentBuild,
                "当前输入或成品与上次生成记录不同。已有基线时可直接尝试快速材质更新。需要新基线时，请先核对并提交当前输入的生成结果。");

        internal static AuthorBaselineRecordResult StoreReceipt(string path, Receipt snapshot)
        {
            try
            {
                AuthorAssets.WriteAtomicText(path, JsonUtility.ToJson(snapshot, true));
                return new AuthorBaselineRecordResult(AuthorBaselineRecordStatus.Recorded,
                    "已记录当前有效转换，可以修改源材质的阴影强度。");
            }
            catch (IOException error) when (AuthorAssets.IsFileBusy(error))
            {
                return new AuthorBaselineRecordResult(AuthorBaselineRecordStatus.ReceiptBusy,
                    "基线文件被占用，本次未保存。请关闭占用文件的程序后重试，原记录仍可使用。\n" + path);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                return new AuthorBaselineRecordResult(AuthorBaselineRecordStatus.WriteFailed,
                    "无法保存基线。请检查工程 Library 的写入权限和磁盘空间后重试。\n" + error.Message);
            }
        }

        internal static AuthorFastMaterialDecision Check(AuthorProject project, AuthorTarget target)
        {
            if (!SupportsTarget(project, target))
                return new AuthorFastMaterialDecision(AuthorFastMaterialStatus.Unsupported, "快速更新试用只开放给现有 Glitch／Chiffon → Salt 样例。");
            try
            {
                var probe = Inspect(project, target);
                if (probe.snapshot == null) return probe.failure;
                string path = ReceiptPath(project, target);
                var saved = File.Exists(path) ? JsonUtility.FromJson<Receipt>(File.ReadAllText(path)) : null;
                return Decide(saved, probe.snapshot);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is ArgumentException || ex is InvalidOperationException)
            {
                return new AuthorFastMaterialDecision(AuthorFastMaterialStatus.NeedsReview,
                    "无法验证快速更新的输入或收据。请核对上次成品和源材质。" + ex.Message);
            }
        }

        internal static AuthorFastMaterialDecision Decide(Receipt seed, Receipt current)
        {
            if (seed == null || seed.version != ReceiptVersion || string.IsNullOrEmpty(seed.sourceKey))
                return new AuthorFastMaterialDecision(AuthorFastMaterialStatus.NeedsBaseline, "缺少已验证的有效基线。请在一次正式生成成功后记录。");
            if (seed.mapping != current.mapping)
                return new AuthorFastMaterialDecision(AuthorFastMaterialStatus.NeedsReview, "源衣片、已接收的转换衣片或上次成品的材质槽对应关系已改变。");
            if (seed.geometry != current.geometry || seed.route != current.route ||
                seed.dependencies != current.dependencies || seed.materialShape != current.materialShape ||
                seed.manifestInput != current.manifestInput || seed.sourceKey != current.sourceKey)
                return new AuthorFastMaterialDecision(AuthorFastMaterialStatus.Unsupported, "输入变化超出了已验证的阴影强度范围。请生成完整转换候选。");
            if (seed.shadow == current.shadow || seed.materialBytes == current.materialBytes)
                return new AuthorFastMaterialDecision(AuthorFastMaterialStatus.Unsupported, "阴影强度没有新的数值变化。");
            return new AuthorFastMaterialDecision(AuthorFastMaterialStatus.Eligible,
                "本次只更新已验证的阴影强度，复用上次转换几何。",
                AuthorAssets.Hash(JsonUtility.ToJson(seed) + "\n" + JsonUtility.ToJson(current)));
        }

        static Probe Inspect(AuthorProject project, AuthorTarget target)
        {
            if (Application.unityVersion != "2022.3.22f1" || AuthorBridge.FitterType == null ||
                AuthorAssets.ObjectId(project.sourceOutfit) != SourceId ||
                AuthorAssets.ObjectId(project.sourceBody) != SourceBodyId ||
                AuthorAssets.ObjectId(target.body) != TargetBodyId ||
                AuthorAssets.ObjectId(target.reverseProfile) != ReverseProfileId ||
                AuthorAssets.ObjectId(target.forwardProfile) != ForwardProfileId ||
                target.sourceProfileName != "Chiffon" || target.targetProfileName != "Salt" ||
                target.conversionOptions != "SuperMochiFitter 默认形态；Chiffon → Template → Salt")
                return new Probe(AuthorFastMaterialStatus.Unsupported, "本体、Profile、转换选项或工具版本超出快速更新试用范围。");

            var baseline = AuthorService.Baseline(project, target);
            var output = AuthorService.Output(project, target);
            if (!target.converted || !baseline || !output || string.IsNullOrEmpty(target.convertedFor))
                return new Probe(AuthorFastMaterialStatus.NeedsBaseline, "先接回一次正式转换，并提交生成有效衣装。");
            var manifestInput = AuthorAssets.ReadManifest(project, target)?.input;
            if (string.IsNullOrEmpty(manifestInput))
                return new Probe(AuthorFastMaterialStatus.NeedsBaseline, "当前成品没有有效的生成记录。");

            var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (!material || AuthorAssets.ObjectId(material) != MaterialId)
                return new Probe(AuthorFastMaterialStatus.NeedsReview, "试用样例的源材质已丢失或被替换。");
            var shader = material.shader;
            if (!shader || AuthorAssets.ObjectId(shader) != ShaderId || !IsShadowFloat(shader))
                return new Probe(AuthorFastMaterialStatus.Unsupported, "Shader 或阴影强度属性超出快速更新试用范围。");
            if (EditorUtility.IsDirty(material) || EditorUtility.IsDirty(project.sourceOutfit) ||
                EditorUtility.IsDirty(target.converted) || EditorUtility.IsDirty(baseline) || EditorUtility.IsDirty(output))
                return new Probe(AuthorFastMaterialStatus.NeedsReview, "参与快速更新的资产尚有未保存修改。请保存后重新核对。");

            var stamps = new FileFingerprints();
            if (stamps.Group(RecipeFiles) != RecipeStamp || stamps.File(AuthorAssets.AssetPath(shader)) != ShaderStamp)
                return new Probe(AuthorFastMaterialStatus.Unsupported, "官方转换器、Profile 文件、相关导入设置或 Shader 文件已改变。");

            if (!TryMap(project, target, material, baseline, output, out var mapping, out var mappingIssue))
                return new Probe(AuthorFastMaterialStatus.NeedsReview, mappingIssue);

            var rawBytes = File.ReadAllBytes(MaterialPath);
            if (!TryShadowToken(rawBytes, out var shadow, out var materialShape) ||
                materialShape != MaterialShapeStamp || !material.GetFloat(Property).Equals(shadow))
                return new Probe(AuthorFastMaterialStatus.Unsupported, "源材质只有一个经过验证的阴影强度浮点值可以快速更新。请核对源文件并生成完整转换候选。");

            var assets = new Object[] { project.sourceOutfit, project.sourceBody, target.body, target.reverseProfile,
                target.forwardProfile, target.converted, baseline, output, shader };
            var dependencies = AssetDatabase.GetDependencies(assets.Select(AuthorAssets.AssetPath).ToArray(), true)
                .Concat(RecipeFiles).Distinct(StringComparer.Ordinal).Where(x => x != "Resources/unity_builtin_extra" &&
                    x != "Library/unity default resources" && x != "Library/unity editor resources").ToArray();
            if (!dependencies.Contains(MaterialPath))
                return new Probe(AuthorFastMaterialStatus.NeedsReview, "衣装依赖里缺少已验证的源材质。");

            var meshes = target.converted.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Select(r => AuthorAssets.AssetPath(r.sharedMesh))
                .Where(p => p.EndsWith(".omochi", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.Ordinal).ToArray();
            if (meshes.Length != 1 || stamps.File(meshes[0]) != OriginalMeshStamp)
                return new Probe(AuthorFastMaterialStatus.Unsupported, "转换网格超出试用验证范围。");

            var snapshot = new Receipt
            {
                version = ReceiptVersion,
                route = AuthorAssets.RouteKey(project, target, SourceId),
                mapping = mapping,
                geometry = stamps.Group(meshes),
                dependencies = stamps.Group(dependencies, materialShape),
                materialShape = materialShape,
                materialBytes = Hash(rawBytes),
                sourceKey = target.convertedFor,
                manifestInput = manifestInput,
                shadow = shadow
            };
            return new Probe(snapshot);
        }

        static bool IsShadowFloat(Shader shader)
        {
            var indices = Enumerable.Range(0, shader.GetPropertyCount()).Where(i => shader.GetPropertyName(i) == Property).ToArray();
            return indices.Length == 1 &&
                (shader.GetPropertyType(indices[0]) == ShaderPropertyType.Float ||
                 shader.GetPropertyType(indices[0]) == ShaderPropertyType.Range);
        }

        internal static bool TryShadowToken(byte[] bytes, out float value, out string stamp)
        {
            value = 0;
            stamp = null;
            var text = Utf8.GetString(bytes);
            var matches = ShadowLine.Matches(text);
            var block = FloatBlock.Match(text);
            if (matches.Count != 1 || !block.Success || matches[0].Index < block.Index ||
                matches[0].Index + matches[0].Length > block.Index + block.Length)
                return false;
            var token = matches[0].Groups[2];
            if (!float.TryParse(token.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                float.IsNaN(value) || float.IsInfinity(value) || value < 0f || value > 1f)
                return false;
            stamp = AuthorAssets.Hash(text.Substring(0, token.Index) + "<shadow>" +
                text.Substring(token.Index + token.Length));
            return true;
        }

        static bool TryMap(AuthorProject project, AuthorTarget target, Material material, GameObject baseline,
            GameObject output, out string stamp, out string reason)
        {
            stamp = null;
            reason = "";
            foreach (var patch in target.patches.entries)
            {
                bool managedMenu = patch.path == AuthorBridge.MenuNode && project.managedToggle &&
                    (patch.kind == PatchKind.MenuLabel || patch.kind == PatchKind.MenuDefault);
                try
                {
                    var saved = AuthorPatches.Find(output.transform, patch.path);
                    AuthorPatches.Read(saved, patch.kind, patch.field);
                    if (managedMenu) continue;
                    var converted = AuthorPatches.Find(target.converted.transform, patch.path);
                    if (AuthorAssets.ObjectId(converted) != patch.identity)
                    {
                        reason = "无法确认作者修正仍绑定到原对象 " + patch.path + "。";
                        return false;
                    }
                }
                catch (InvalidOperationException)
                {
                    reason = "无法唯一定位或读取作者修正的目标 " + patch.path + "。";
                    return false;
                }
            }

            var rows = new List<string>();
            foreach (var root in new[] { project.sourceOutfit, target.converted, baseline })
            {
                var parts = new List<string>();
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                {
                    var materials = renderer.sharedMaterials;
                    for (int index = 0; index < materials.Length; index++)
                        if (materials[index] == material) parts.Add(AnimationUtility.CalculateTransformPath(renderer.transform,
                            root.transform) + ":" + index.ToString(CultureInfo.InvariantCulture));
                }

                if (!parts.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(VerifiedParts.Select(x => x + ":0")))
                {
                    reason = "源材质与已验证衣片的对应关系已改变。请核对外套、护目镜和裤子的材质槽。";
                    return false;
                }
                foreach (var path in VerifiedParts)
                {
                    var renderer = UniqueRenderer(root, path);
                    if (!renderer || renderer.sharedMaterials.Length == 0 || renderer.sharedMaterials[0] != material)
                    {
                        reason = "无法唯一定位衣片 " + path + " 或确认其材质槽。";
                        return false;
                    }
                    rows.Add(AuthorAssets.ObjectId(root) + "|" + AuthorAssets.ObjectId(renderer) + "|" +
                        renderer.sharedMaterials.Length.ToString(CultureInfo.InvariantCulture));
                }
            }

            foreach (var path in VerifiedParts)
            {
                var renderer = UniqueRenderer(output, path);
                if (!renderer || renderer.sharedMaterials.Length == 0)
                {
                    reason = "无法在上次成品中唯一定位衣片 " + path + " 的材质槽。";
                    return false;
                }
                var saved = renderer.sharedMaterials[0];
                if (saved != material)
                {
                    var matches = target.patches.entries.Where(p => p.path == path && p.kind == PatchKind.MaterialColor &&
                        p.field.StartsWith("0:", StringComparison.Ordinal)).ToArray();
                    bool provenCopy = matches.Length == 1 && matches[0].sourceMaterialId == MaterialId && saved &&
                        saved.shader == material.shader && AuthorAssets.AssetPath(saved) == (AuthorAssets.Dir(project, target) +
                            "/Color-" + AuthorAssets.Hash(matches[0].Key).Substring(0, 16) + ".mat");
                    if (!provenCopy)
                    {
                        reason = "上次成品的 " + path + " 材质与源槽的对应无法验证。";
                        return false;
                    }
                }
                rows.Add(AuthorAssets.ObjectId(renderer) + "|" + AuthorAssets.ObjectId(saved));
            }
            stamp = AuthorAssets.Hash(string.Join("\n", rows));
            return true;
        }

        static Renderer UniqueRenderer(GameObject root, string path)
        {
            try
            {
                var node = AuthorPatches.Find(root.transform, path);
                var renderers = node.GetComponents<Renderer>();
                return renderers.Length == 1 ? renderers[0] : null;
            }
            catch (InvalidOperationException) { return null; }
        }

        static string Hash(byte[] bytes)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        sealed class FileFingerprints
        {
            readonly Dictionary<string, string> hashes = new Dictionary<string, string>(StringComparer.Ordinal);

            static string PhysicalPath(string assetPath)
            {
                if (System.IO.File.Exists(assetPath)) return assetPath;
                if (!assetPath.StartsWith("Packages/", StringComparison.Ordinal)) return assetPath;
                var pkg = PackageInfo.FindForAssetPath(assetPath);
                if (pkg != null && assetPath.StartsWith(pkg.assetPath + "/", StringComparison.Ordinal))
                    return Path.Combine(pkg.resolvedPath, assetPath.Substring(pkg.assetPath.Length + 1));
                return assetPath;
            }

            internal string File(string path, bool required = true)
            {
                if (!hashes.TryGetValue(path, out var hash))
                {
                    var physical = PhysicalPath(path);
                    hash = System.IO.File.Exists(physical) ? AuthorAssets.FileHash(physical) : "-";
                    hashes[path] = hash;
                }
                if (required && hash == "-") throw new FileNotFoundException("无法读取依赖 " + path);
                return hash;
            }

            internal string Group(IEnumerable<string> paths, string materialShape = null)
            {
                var rows = new List<string>();
                foreach (var path in paths.OrderBy(x => x, StringComparer.Ordinal))
                {
                    rows.Add(path + "=" + (path == MaterialPath && materialShape != null ? materialShape : File(path)));
                    rows.Add(path + ".meta=" + File(path + ".meta", false));
                }
                return AuthorAssets.Hash(string.Join("\n", rows));
            }
        }
    }
}

