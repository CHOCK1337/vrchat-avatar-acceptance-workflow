using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    [Serializable] public sealed class AuthorMeshCopySet
    {
        public int version;
        public AuthorMeshCopy[] copies;
    }

    [Serializable] public sealed class AuthorMeshCopy
    {
        public string owner, source, sourceStamp, published, publishedStamp;
    }

    internal sealed class AuthorMeshReuseException : InvalidOperationException
    {
        internal AuthorMeshReuseException(string message) : base(message) {}
    }

    internal static class AuthorMeshCopies
    {
        const int Version = 1;

        internal static string FileAndMeta(string path) =>
            AuthorAssets.Hash(AuthorAssets.FileHash(path) + "\n" + AuthorAssets.FileHash(path + ".meta"));

        internal static bool CanReuse(AuthorMeshCopy copy, Mesh source, string sourceStamp, Mesh published)
        {
            if (!source || !published || EditorUtility.IsDirty(source) || EditorUtility.IsDirty(published))
                return false;
            return copy.source == AuthorAssets.ObjectId(source) && copy.sourceStamp == sourceStamp &&
                copy.published == AuthorAssets.ObjectId(published) &&
                copy.publishedStamp == FileAndMeta(AuthorAssets.AssetPath(published));
        }

        internal static AuthorMeshCopySet Map(GameObject outfit, string targetDir, AuthorTransaction transaction,
            bool recordCopies, AuthorMeshCopySet preceding)
        {
            // OMOCHI sub-assets use an Editor importer. Installed outfits always reference standalone Unity meshes.
            Dictionary<string, AuthorMeshCopy> expected = null;
            if (preceding != null)
            {
                if (preceding.version != Version || preceding.copies == null || preceding.copies.Length == 0)
                    throw new AuthorMeshReuseException("上次的独立网格记录不完整，请重新执行完整转换。");
                expected = new Dictionary<string, AuthorMeshCopy>(StringComparer.Ordinal);
                foreach (var copy in preceding.copies)
                    if (copy == null || string.IsNullOrEmpty(copy.owner) || !expected.TryAdd(copy.owner, copy))
                        throw new AuthorMeshReuseException("上次的独立网格记录无法唯一配对，请重新执行完整转换。");
            }
            var issued = recordCopies ? new List<AuthorMeshCopy>() : null;
            var sourceFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            var mapped = new Dictionary<Mesh, Mesh>();
            var owners = new HashSet<string>(StringComparer.Ordinal);

            string SourceStamp(string path)
            {
                if (!sourceFiles.TryGetValue(path, out var stamp))
                {
                    stamp = FileAndMeta(path) + "/" + AssetDatabase.GetAssetDependencyHash(path);
                    sourceFiles.Add(path, stamp);
                }
                return stamp;
            }

            Mesh Standalone(Mesh source, Component owner)
            {
                var origin = AuthorAssets.AssetPath(source);
                if (!origin.EndsWith(".omochi", StringComparison.OrdinalIgnoreCase)) return source;
                if (mapped.TryGetValue(source, out var shared)) return shared;

                var key = AnimationUtility.CalculateTransformPath(owner.transform, outfit.transform) + "|" + owner.GetType().Name;
                if (!owners.Add(key))
                {
                    if (expected != null) throw new AuthorMeshReuseException("无法唯一定位转换网格：" + key);
                    throw new InvalidOperationException("转换网格对象定位重复：" + key);
                }
                var path = targetDir + "/Mesh-" + AuthorAssets.Hash(key).Substring(0, 20) + ".asset";
                var standalone = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                if (expected != null)
                {
                    var issue = "无法验证独立网格与上次有效发布一致：" + key + "。请检查网格或重新执行完整转换。";
                    try
                    {
                        if (!expected.TryGetValue(key, out var copy) || !CanReuse(copy, source, SourceStamp(origin), standalone))
                            throw new AuthorMeshReuseException(issue);
                        expected.Remove(key);
                        issued.Add(copy);
                    }
                    catch (IOException)
                    {
                        throw new AuthorMeshReuseException(issue);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        throw new AuthorMeshReuseException(issue);
                    }
                }
                else
                {
                    var sourceStamp = recordCopies ? SourceStamp(origin) : null;
                    transaction.Track(path);
                    if (!standalone)
                    {
                        standalone = Object.Instantiate(source);
                        standalone.name = source.name;
                        AssetDatabase.CreateAsset(standalone, path);
                    }
                    else
                    {
                        EditorUtility.CopySerialized(source, standalone);
                        EditorUtility.SetDirty(standalone);
                        AssetDatabase.SaveAssetIfDirty(standalone);
                    }
                    if (standalone.vertexCount != source.vertexCount || standalone.blendShapeCount != source.blendShapeCount ||
                        standalone.subMeshCount != source.subMeshCount)
                        throw new InvalidDataException("转换网格保存不完整：" + source.name);

                    if (recordCopies)
                    {
                        issued.Add(new AuthorMeshCopy
                        {
                            owner = key,
                            source = AuthorAssets.ObjectId(source),
                            sourceStamp = sourceStamp,
                            published = AuthorAssets.ObjectId(standalone),
                            publishedStamp = FileAndMeta(path)
                        });
                    }
                }
                mapped.Add(source, standalone);
                return standalone;
            }

            foreach (var renderer in outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                renderer.sharedMesh = Standalone(renderer.sharedMesh, renderer);
            foreach (var filter in outfit.GetComponentsInChildren<MeshFilter>(true))
                filter.sharedMesh = Standalone(filter.sharedMesh, filter);
            foreach (var collider in outfit.GetComponentsInChildren<MeshCollider>(true))
                collider.sharedMesh = Standalone(collider.sharedMesh, collider);

            if (expected != null && expected.Count != 0)
                throw new AuthorMeshReuseException("转换衣装的网格位置与上次记录不同，请重新执行完整转换。");
            return issued != null && issued.Count > 0 ? new AuthorMeshCopySet { version = Version, copies = issued.ToArray() } : null;
        }
    }
}
