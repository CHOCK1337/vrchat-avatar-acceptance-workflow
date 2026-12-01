using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorFootCoverage
    {
        // MA evaluates its plane in the target renderer's mesh space. Plane normals
        // transform as covectors, including when parent transforms scale unevenly.
        internal static void Plane(Transform avatar, Transform mesh, float height, out Vector3 center, out Vector3 axis)
        {
            var meshToAvatar = avatar.worldToLocalMatrix * mesh.localToWorldMatrix;
            if (float.IsNaN(height) || float.IsInfinity(height) || meshToAvatar.determinant == 0)
                throw new ArgumentException("请检查遮挡高度和目标网格的缩放。");
            center = meshToAvatar.inverse.MultiplyPoint3x4(new Vector3(0, height, 0));
            var down = meshToAvatar.transpose.MultiplyVector(Vector3.down);
            axis = down / down.magnitude;
        }

        static string PathOf(GameObject owner, SkinnedMeshRenderer target)
        {
            if (!target || !target.sharedMesh || !target.transform.IsChildOf(owner.transform))
                throw new InvalidOperationException("所选部件已改变，请重新选择有网格的部件。");
            var path = AnimationUtility.CalculateTransformPath(target.transform, owner.transform);
            var matches = AuthorReviewLocations.Find(owner.transform, path, out var match);
            if (match != ReviewLocationMatch.Exact || matches[0] != target.transform ||
                target.GetComponents<SkinnedMeshRenderer>().Length != 1)
                throw new InvalidOperationException("无法唯一定位网格，请先核对层级和同名部件：" + path);
            return path;
        }

        static void Configure(Transform menu, GameObject avatar, SkinnedMeshRenderer target, bool body, float height)
        {
            var path = PathOf(avatar, target);
            var childName = body ? "AW Boot Body Coverage" : "AW Boot Lining Coverage";
            if (menu.Find(childName))
                throw new InvalidOperationException("这份衣装已有对应的靴内遮挡。请从上一份输入衣装调整高度，或在该变体中编辑已有过滤器。");
            var cutterType = AuthorBridge.Ma("ModularAvatarMeshCutter");
            var filterType = AuthorBridge.Ma("vertex_filters.VertexFilterByAxisComponent");
            if (cutterType == null || filterType == null)
                throw new InvalidOperationException("安装的 Modular Avatar 需要支持 Mesh Cutter 和按轴筛选。");
            Plane(avatar.transform, target.transform, height, out var center, out var axis);
            // Mesh Cutter selects the posed vertices during the MA build.
            var node = new GameObject(childName);
            node.transform.SetParent(menu, false);
            var cutter = node.AddComponent(cutterType);
            using (var data = new SerializedObject(cutter))
            {
                var field = data.FindProperty("m_object");
                var relative = field?.FindPropertyRelative("referencePath");
                var direct = field?.FindPropertyRelative("targetObject");
                if (relative == null || direct == null) throw new InvalidOperationException("此 MA 版本未提供可保存的对象绑定。");
                relative.stringValue = path.Length == 0
                    ? (string)AuthorBridge.Ma("AvatarObjectReference").GetField("AVATAR_ROOT").GetValue(null) : path;
                // A body object is outside the outfit prefab. Its verified avatar-relative path survives saving.
                direct.objectReferenceValue = body ? null : target.gameObject;
                data.ApplyModifiedPropertiesWithoutUndo();
            }
            var filter = node.AddComponent(filterType);
            filterType.GetProperty("Center").SetValue(filter, center);
            filterType.GetProperty("Axis").SetValue(filter, axis);
            EditorUtility.SetDirty(filter);
        }

        internal static void ValidateDestination(string file)
        {
            if (string.IsNullOrEmpty(file) || !file.StartsWith("Assets/", StringComparison.Ordinal) ||
                !file.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) ||
                file.Contains("\\") || file.Split('/').Any(n => n == "." || n == ".." || n == "") ||
                file.StartsWith(AuthorAssets.Root + "/Generated/", StringComparison.OrdinalIgnoreCase) ||
                file.StartsWith(AuthorAssets.Root + "/Staging/", StringComparison.OrdinalIgnoreCase) ||
                !AssetDatabase.IsValidFolder(Path.GetDirectoryName(file).Replace('\\', '/')))
                throw new ArgumentException("请选择 Assets 中工作台生成目录以外的位置，保存为独立 Prefab。");
            if (File.Exists(file) || File.Exists(file + ".meta") || Directory.Exists(file))
                throw new IOException("该位置已有资产，请给新变体另取文件名。");
        }

        internal static GameObject Build(GameObject body, GameObject outfit, SkinnedMeshRenderer bodyPart,
            float bodyHeight, SkinnedMeshRenderer lining, float liningHeight, string file)
        {
            if (!AuthorAssets.Prefab(body) || !AuthorBridge.IsAvatar(body) || !AuthorAssets.Prefab(outfit) || AuthorBridge.IsAvatar(outfit))
                throw new ArgumentException("请选择目标本体和独立衣装 Prefab。");
            var descriptors = body.GetComponentsInChildren<Component>(true)
                .Where(c => c && c.GetType().Name == "VRCAvatarDescriptor").ToArray();
            if (descriptors.Length != 1 || descriptors[0].gameObject != body)
                throw new ArgumentException("请选择 Avatar Descriptor 位于根节点的单一本体 Prefab。");
            if (!bodyPart && !lining) throw new ArgumentException("请先选择要遮住的脚部或袜子网格。");
            if (file != null) ValidateDestination(file);
            string bodyPath = bodyPart ? PathOf(body, bodyPart) : null;
            string liningPath = lining ? PathOf(outfit, lining) : null;
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var avatar = (GameObject)PrefabUtility.InstantiatePrefab(body, scene);
                PrefabUtility.UnpackPrefabInstance(avatar, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                var garment = (GameObject)PrefabUtility.InstantiatePrefab(outfit, avatar.transform);
                garment.name = "Outfit";
                var nodes = AuthorReviewLocations.Find(garment.transform, AuthorBridge.MenuNode, out var match);
                var menu = nodes[0];
                var menuType = AuthorBridge.Ma("ModularAvatarMenuItem");
                var toggleType = AuthorBridge.Ma("ModularAvatarObjectToggle");
                if (match != ReviewLocationMatch.Exact || menuType == null || toggleType == null ||
                    !menu.GetComponent(menuType) || !menu.GetComponent(toggleType))
                    throw new InvalidOperationException("请在工作台启用衣装开关并生成衣装，再选择这份成品或它的变体。");
                if (bodyPart) Configure(menu, avatar, Find(avatar, bodyPath), true, bodyHeight);
                if (lining) Configure(menu, avatar, Find(garment, liningPath), false, liningHeight);
                if (file == null)
                {
                    EditorWindow.GetWindow<AuthorFootwearReview>("鞋尖复核").Open(avatar, null, "靴内遮挡试穿 · " + outfit.name);
                    return null;
                }
                // Reparenting the mounted prefab is unnecessary: saving the outermost clothing instance creates a variant.
                var result = PrefabUtility.SaveAsPrefabAsset(garment, file, out bool success);
                if (!success || !result || PrefabUtility.GetCorrespondingObjectFromSource(result) != outfit)
                {
                    if (result && AssetDatabase.GetAssetPath(result) == file && !AssetDatabase.DeleteAsset(file))
                        throw new IOException("无法移除刚生成的无效变体，请核对：" + file);
                    throw new IOException("未能保存链接到原衣装的新变体：" + file);
                }
                return result;
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        static SkinnedMeshRenderer Find(GameObject root, string path)
        {
            var hits = AuthorReviewLocations.Find(root.transform, path, out var match);
            if (match != ReviewLocationMatch.Exact) throw new InvalidOperationException("试穿副本的部件位置已改变：" + path);
            return hits[0].GetComponent<SkinnedMeshRenderer>();
        }
    }
}
