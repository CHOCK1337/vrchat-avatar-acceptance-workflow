using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorFitVariant
    {
        internal static GameObject Save(GameObject source, AuthorGarmentFitBuild.FitReport basis, string name,
            Action<GameObject> apply, string note)
            => SaveGeometry(source, basis, name, (clone, _, __) => apply(clone), note);

        internal static GameObject SaveGeometry(GameObject source, AuthorGarmentFitBuild.FitReport basis, string name,
            Action<GameObject, string, AuthorGarmentFitBuild.FitReport> apply, string note)
        {
            if (!AuthorGarmentFitReportReview.Matches(source, basis))
                throw new InvalidOperationException("原报告已失效。");
            var sandbox = EditorSceneManager.NewPreviewScene();
            string folder = null;
            try
            {
                var clone = (GameObject)PrefabUtility.InstantiatePrefab(source, sandbox);
                var sourceFolder = Path.GetDirectoryName(AssetDatabase.GetAssetPath(source)).Replace('\\', '/');
                var unique = AssetDatabase.GenerateUniqueAssetPath(sourceFolder + "/" + name);
                var id = AssetDatabase.CreateFolder(sourceFolder, Path.GetFileName(unique));
                folder = AssetDatabase.GUIDToAssetPath(id);
                if (string.IsNullOrEmpty(folder)) throw new IOException("无法创建衣装候选文件夹。");

                var path = folder + "/Preview.prefab";
                var report = JsonUtility.FromJson<AuthorGarmentFitBuild.FitReport>(JsonUtility.ToJson(basis));
                if (report.parts.Any(part => part.originalLayerContacts?.Length > 0))
                {
                    foreach (var part in report.parts) part.originalLayerContacts = null;
                    report.status = "NeedsReview";
                    report.notes.Add("此候选已改动，请在构建预览重新检查与原有部件的交线。");
                }
                if (report.parts.Any(part => part.handChecks?.Length > 0))
                {
                    foreach (var part in report.parts)
                    {
                        part.handChecks = null;
                        part.handRestoredVertices = 0;
                    }
                    report.status = "NeedsReview";
                    report.notes.Add("此候选已更改原穿搭。请在预览中重新核对手势和手部形态。");
                }
                apply(clone, folder, report);
                var candidate = PrefabUtility.SaveAsPrefabAsset(clone, path);
                if (!candidate) throw new IOException("无法保存衣装候选。");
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
