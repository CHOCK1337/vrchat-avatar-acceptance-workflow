using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorFitVariant
    {
        internal static GameObject Save(GameObject source, AuthorGarmentFitBuild.FitReport basis, string name,
            Action<GameObject> apply, string note)
        {
            if (!AuthorGarmentFitReportReview.Matches(source, basis))
                throw new InvalidOperationException("原报告已失效。");
            var sandbox = EditorSceneManager.NewPreviewScene();
            string folder = null;
            try
            {
                var clone = (GameObject)PrefabUtility.InstantiatePrefab(source, sandbox);
                apply(clone);
                var sourceFolder = Path.GetDirectoryName(AssetDatabase.GetAssetPath(source)).Replace('\\', '/');
                var unique = AssetDatabase.GenerateUniqueAssetPath(sourceFolder + "/" + name);
                var id = AssetDatabase.CreateFolder(sourceFolder, Path.GetFileName(unique));
                folder = AssetDatabase.GUIDToAssetPath(id);
                if (string.IsNullOrEmpty(folder)) throw new IOException("无法创建衣装候选文件夹。");

                var path = folder + "/Preview.prefab";
                var candidate = PrefabUtility.SaveAsPrefabAsset(clone, path);
                if (!candidate) throw new IOException("无法保存衣装候选。");
                var report = JsonUtility.FromJson<AuthorGarmentFitBuild.FitReport>(JsonUtility.ToJson(basis));
                report.preview = path;
                report.previewId = AuthorAssets.ObjectId(candidate);
                report.notes.Add(note);
                var reportPath = folder + "/" + AuthorGarmentFitBuild.ReportName;
                File.WriteAllText(reportPath, JsonUtility.ToJson(report, true));
                AssetDatabase.ImportAsset(reportPath);
                return candidate;
            }
            catch
            {
                if (!string.IsNullOrEmpty(folder)) AssetDatabase.DeleteAsset(folder);
                throw;
            }
            finally { EditorSceneManager.ClosePreviewScene(sandbox); }
        }
    }
}
