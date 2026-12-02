using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        sealed class OriginalLayer
        {
            internal Renderer Renderer;
            internal string Path;
            internal AuthorSurfaceIntersectionWindow.PoseStamp Pose;
            internal long Crossings;
            internal string Error;
        }

        sealed class OriginalLayerScan
        {
            internal AuthorSurfaceIntersectionWindow.PoseStamp GarmentPose;
            internal OriginalLayer[] Layers;
            internal readonly CancellationTokenSource Cancel = new CancellationTokenSource();
            internal Task<AuthorSurfaceIntersection.Result> Pending;
            internal int Index;
        }

        OriginalLayerScan layerScan;
        OriginalLayer[] originalLayers = Array.Empty<OriginalLayer>();
        string layerStatus;
        int layerChoice;
        bool showLayerErrors;

        internal static Renderer[] VisibleOriginalLayers(Renderer[] renderers, Transform outfit, Renderer body,
            SkinnedMeshRenderer[] owned = null) =>
            renderers.Where(r => r != body && Shown(r) &&
                (outfit ? !r.transform.IsChildOf(outfit) : !owned.Contains(r))).ToArray();

        void BeginOriginalLayerScan()
        {
            StopOriginalLayerScan(null);
            mode = 0;
            RefreshFrame();
            if (!Shown(reportGarment))
            {
                layerStatus = "所选衣片当前不可见。请从报告重新打开穿着姿势。";
                return;
            }

            var layers = VisibleOriginalLayers(parts, reportOutfit, reportBody, reportOwned).Select(r =>
            {
                int index = Array.IndexOf(parts, r);
                return new OriginalLayer {
                    Renderer = r, Path = OriginalLayerPath(index), Pose = new AuthorSurfaceIntersectionWindow.PoseStamp(r)
                };
            }).ToArray();
            layerScan = new OriginalLayerScan {
                GarmentPose = new AuthorSurfaceIntersectionWindow.PoseStamp(reportGarment), Layers = layers
            };
            Repaint();
        }

        void StopOriginalLayerScan(string status)
        {
            if (layerScan != null)
            {
                layerScan.Cancel.Cancel();
                layerScan.Cancel.Dispose();
                layerScan = null;
            }
            originalLayers = Array.Empty<OriginalLayer>();
            layerStatus = status;
            layerChoice = 0;
            showLayerErrors = false;
            Repaint();
        }

        void UpdateOriginalLayers()
        {
            var scan = layerScan;
            if (scan == null || (scan.Pending != null && !scan.Pending.IsCompleted)) return;
            if (!scan.GarmentPose.Current() || (scan.Pending != null && !scan.Layers[scan.Index].Pose.Current()))
            {
                StopOriginalLayerScan("部件或姿势已改变。可重新检查当前穿搭。");
                return;
            }

            if (scan.Pending != null)
            {
                var layer = scan.Layers[scan.Index++];
                if (scan.Pending.IsFaulted) layer.Error = scan.Pending.Exception.GetBaseException().Message;
                else if (scan.Pending.IsCanceled)
                {
                    StopOriginalLayerScan("已取消原穿搭检查。");
                    return;
                }
                else layer.Crossings = scan.Pending.Result.CrossingPairs;
                scan.Pending = null;
            }

            if (scan.Index == scan.Layers.Length)
            {
                if (scan.Layers.Any(layer => !layer.Pose.Current()))
                {
                    StopOriginalLayerScan("部件或姿势已改变。可重新检查当前穿搭。");
                    return;
                }
                scan.Cancel.Dispose();
                layerScan = null;
                originalLayers = scan.Layers.OrderByDescending(layer => layer.Crossings)
                    .ThenBy(layer => layer.Path, StringComparer.Ordinal).ToArray();
                if (showLayerToggleChoices) RefreshLayerToggleChoices();
                int failed = originalLayers.Count(layer => layer.Error != null);
                int touching = originalLayers.Count(layer => layer.Crossings > 0);
                layerStatus = originalLayers.Length == 0 ? "当前穿搭没有其他可见网格。" :
                    $"已检查 {originalLayers.Length - failed}/{originalLayers.Length} 层，{touching} 层有交线。";
                Repaint();
                return;
            }

            var next = scan.Layers[scan.Index];
            if (!next.Pose.Current())
            {
                StopOriginalLayerScan("部件或姿势已改变。可重新检查当前穿搭。");
                return;
            }
            try { scan.Pending = AuthorSurfaceIntersection.CheckAsync(reportGarment, -1, next.Renderer, -1, scan.Cancel.Token); }
            catch (InvalidOperationException error)
            {
                next.Error = error.Message;
                scan.Index++;
            }
            Repaint();
        }

        void SelectReportOpponent(Renderer renderer)
        {
            int index = Array.IndexOf(parts, renderer);
            if (!renderer || index < 0) return;
            mode = 0;
            RefreshFrame();
            if (!Shown(renderer))
            {
                StopOriginalLayerScan("所选部件当前不可见。请重新检查当前穿搭。");
                return;
            }
            SetReportOpponent(renderer, index);
            FrameMotionSurface(reportGarment.bounds);
            OpenReportIntersection();
        }

        void SetReportOpponent(Renderer renderer, int index)
        {
            if (reportOpponent != renderer)
            {
                StopLocalPatch(null);
                StopLiningFit();
                ClearLayerToggle(null);
            }
            roles[Array.IndexOf(parts, reportOpponent)] = 0;
            reportOpponent = renderer;
            roles[index] = 1;
        }

        string OriginalLayerPath(int index)
        {
            string path = string.IsNullOrEmpty(paths[index]) ? parts[index].name : paths[index];
            return paths.Count(p => p == paths[index]) > 1 ? $"{path} [部件 {index + 1}]" : path;
        }

        void DrawOriginalLayers()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (layerScan == null)
                {
                    if (GUILayout.Button("检查本体原穿搭")) BeginOriginalLayerScan();
                }
                else
                {
                    EditorGUILayout.LabelField($"检查原穿搭 {layerScan.Index}/{layerScan.Layers.Length}", EditorStyles.miniLabel);
                    if (GUILayout.Button("取消检查", GUILayout.ExpandWidth(false))) StopOriginalLayerScan("已取消原穿搭检查。");
                }
                if (reportOpponent != reportBody && GUILayout.Button("回到身体对照", GUILayout.ExpandWidth(false)))
                    SelectReportOpponent(reportBody);
            }

            if (layerScan != null) return;
            if (layerStatus != null) EditorGUILayout.LabelField(layerStatus, EditorStyles.wordWrappedMiniLabel);
            var matches = originalLayers.Where(layer => layer.Crossings > 0).ToArray();
            if (matches.Length > 0)
            {
                var labels = matches.Select(layer => $"{layer.Crossings} 对 · {layer.Path}").ToArray();
                layerChoice = EditorGUILayout.Popup("有交线的原穿搭", layerChoice, labels);
                if (GUILayout.Button("定位所选层与衣片的交线")) SelectReportOpponent(matches[layerChoice].Renderer);
            }
            if (reportOpponent != reportBody)
                EditorGUILayout.LabelField("当前对照　" + OriginalLayerPath(Array.IndexOf(parts, reportOpponent)), EditorStyles.wordWrappedMiniLabel);
            DrawLayerToggle();
            if (!originalLayers.Any(layer => layer.Error != null)) return;
            showLayerErrors = EditorGUILayout.Foldout(showLayerErrors, "查看未测量的部件", true);
            if (showLayerErrors)
                foreach (var layer in originalLayers.Where(layer => layer.Error != null))
                    EditorGUILayout.LabelField(layer.Path + " · " + layer.Error, EditorStyles.wordWrappedMiniLabel);
        }
    }
}
