using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorAssets
    {
        internal const string Root = "Assets/AvatarWorkbenchAuthor";
        internal const string Generator = "author-1.0.1";
        internal static string Id() => Guid.NewGuid().ToString("N");
        internal static string SafeId(string id) => Guid.TryParseExact(id, "N", out _) ? id : throw new InvalidOperationException("项目或目标标识无效。");
        internal static string Dir(AuthorProject p, AuthorTarget t) => Root + "/Generated/" + SafeId(p.productId) + "/" + SafeId(t.id);
        internal static string ProjectDir(AuthorProject p) => Root + "/Projects/" + SafeId(p.productId);
        internal static string Final(AuthorProject p, AuthorTarget t) => Dir(p,t) + "/Outfit.prefab";
        internal static string Baseline(AuthorProject p, AuthorTarget t) => Dir(p,t) + "/Baseline.prefab";
        internal static string Manifest(AuthorProject p, AuthorTarget t) => ProjectDir(p) + "/" + SafeId(t.id) + ".json";
        internal static string AssetPath(Object o) => o ? AssetDatabase.GetAssetPath(o) : "";
        internal static bool Prefab(GameObject o) => o && EditorUtility.IsPersistent(o) && AssetPath(o).EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) && AssetDatabase.LoadMainAssetAtPath(AssetPath(o)) == o;
        internal static void Folder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = path.Substring(0, path.LastIndexOf('/'));
            Folder(parent);
            if (string.IsNullOrEmpty(AssetDatabase.CreateFolder(parent, Path.GetFileName(path)))) throw new IOException("无法创建 " + path);
        }
        internal static string ObjectId(Object obj)
        {
            if (!obj) return "";
            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out string guid, out long id)) throw new InvalidOperationException("需要工程资产引用。");
            return guid + ":" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        internal static Object Resolve(string identity)
        {
            if (string.IsNullOrEmpty(identity)) return null;
            var key=identity.Split(':');
            return AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GUIDToAssetPath(key[0])).FirstOrDefault(x=>x && ObjectId(x)==identity);
        }
        internal static string Hash(string text)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "").ToLowerInvariant();
        }
        internal static string FileHash(string path)
        {
            using (var stream = File.OpenRead(path)) return BitConverter.ToString(AuthorFileHash.Compute(stream)).Replace("-", "").ToLowerInvariant();
        }
        internal static bool IsFileBusy(IOException error) =>
            error.HResult == unchecked((int)0x80070497) ||
            error.HResult == unchecked((int)0x80070020) ||
            error.HResult == unchecked((int)0x80070021);

        internal static void WriteAtomicText(string destination, string contents)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            var temporary = destination + "." + Id() + ".tmp";
            try
            {
                File.WriteAllText(temporary, contents);
                if (File.Exists(destination)) ReplaceText(temporary, destination);
                else File.Move(temporary, destination);
            }
            catch (Exception writeError) when (writeError is IOException || writeError is UnauthorizedAccessException)
            {
                try { File.Delete(temporary); }
                catch (Exception cleanupError) when (cleanupError is IOException || cleanupError is UnauthorizedAccessException)
                {
                    throw new IOException(writeError.Message + " 临时文件清理失败。", new AggregateException(writeError, cleanupError));
                }
                throw;
            }
        }

        static void ReplaceText(string temporary, string destination)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { File.Replace(temporary, destination, null); return; }
                catch (IOException error) when (attempt < 2 && IsFileBusy(error) &&
                    File.Exists(destination) && File.Exists(temporary))
                {
                    // Indexers may briefly open files without delete sharing on Windows.
                    System.Threading.Thread.Sleep(attempt == 0 ? 15 : 35);
                }
            }
        }

        internal static string Dep(Object obj) => obj ? ObjectId(obj) + "/" + AssetDatabase.GetAssetDependencyHash(AssetPath(obj)) : "-";
        internal static string Version(Type type)
        {
            if (type == null) return "-";
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(type.Assembly);
            return (pkg?.version ?? type.Assembly.GetName().Version?.ToString()) + "/" + type.Module.ModuleVersionId;
        }
        internal static string SourceKey(AuthorProject p, AuthorTarget t)
        {
            // A prefab importer can keep its dependency hash when a shared .mat changes in place.
            var renderers = p.sourceOutfit ? p.sourceOutfit.GetComponentsInChildren<Renderer>(true) : Array.Empty<Renderer>();
            var materials = renderers
                .SelectMany(renderer => renderer.sharedMaterials).Where(material => material).Distinct()
                .Select(material => ObjectId(material) + "/" + AuthorBridge.FileStamp(AssetPath(material)))
                .OrderBy(stamp => stamp, StringComparer.Ordinal);
            return RouteKey(p,t,Dep(p.sourceOutfit) + "|" + string.Join("|",materials));
        }
        internal static string RouteKey(AuthorProject p, AuthorTarget t, string outfitStamp)
        {
            var parts=new List<string>{Generator, Application.unityVersion, outfitStamp, Dep(p.sourceBody), Dep(t.body), Version(AuthorBridge.MergeType)};
            if (p.sourceBody != t.body) parts.AddRange(new[]{t.sourceProfileName,t.targetProfileName,t.conversionOptions,AuthorBridge.ProfileSignature(t),Version(AuthorBridge.FitterType),AuthorBridge.ConverterFingerprint(),"standalone-omochi-mesh-1"});
            return Hash(string.Join("\n",parts));
        }
        internal static string Input(AuthorProject p, AuthorTarget t) => Hash(SourceKey(p,t) +
            AuthorObjectToggleBindings.OutputStamp(t.body==p.sourceBody?p.sourceOutfit:t.converted,p.managedToggle) + "|" + p.managedToggle + "|" + p.productName + "|" +
            (t.body == p.sourceBody ? "" : Dep(t.converted)+t.convertedFor) + "|" + string.Join("\n",t.patches.entries.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>x.Key+"|"+x.identity+"|"+x.structure+"|"+x.oldValue+"|"+x.authorValue+"|"+x.sourceMaterialId+"|"+x.colorProperty+"|"+x.conversionBinding+"|"+(x.kind==PatchKind.MaterialSlot?Dep(Resolve(x.authorValue)):""))));
        internal static AuthorBuildManifest ReadManifest(AuthorProject p,AuthorTarget t)
        {
            var path=Manifest(p,t);
            return File.Exists(path)?JsonUtility.FromJson<AuthorBuildManifest>(File.ReadAllText(path)):null;
        }
        internal static bool Current(AuthorProject p, AuthorTarget t)
        {
            var m=ReadManifest(p,t);
            var f=Final(p,t);var b=Baseline(p,t);
            return m!=null && m.input==Input(p,t) && File.Exists(f) && File.Exists(b) && m.output==Dep(AssetDatabase.LoadAssetAtPath<GameObject>(f)) && m.baseline==Dep(AssetDatabase.LoadAssetAtPath<GameObject>(b));
        }
        internal static void Save(AuthorProject p) { EditorUtility.SetDirty(p); AssetDatabase.SaveAssetIfDirty(p); }
    }
}
