using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        sealed class FramedLayer
        {
            internal Renderer Renderer;
            internal string Path, Group, Error;
            internal AuthorSurfaceIntersectionWindow.PoseStamp Pose;
            internal int Near;
        }

        sealed class FramedLayerScan
        {
            internal Rect Selection, Viewport;
            internal RectInt Region;
            internal Vector2Int Size;
            internal Vector3 Pivot, Camera;
            internal Texture2D Buffer;
            internal float[] ClothDepth;
            internal float Limit;
            internal AuthorSurfaceIntersectionWindow.PoseStamp Cloth;
            internal FramedLayer[] Layers;
            internal int Index;
            internal bool Done => Index == Layers.Length;

            internal void ReleasePixels()
            {
                if (Buffer) UnityEngine.Object.DestroyImmediate(Buffer);
                Buffer = null;
                ClothDepth = null;
            }
        }

        FramedLayerScan framedLayerScan;
        string framedLayerMessage;
        int framedLayerChoice;

        Vector3 FramedCamera() => new Vector3(preview.Yaw, preview.Pitch, preview.Distance);

        void BeginFramedLayerScan()
        {
            StopFramedLayerScan();
            var viewport = new Rect(Vector2.zero, drawnViewport);
            if (!ReviewingReport || mode != 0 || !Shown(reportGarment) || preview.ShowingContactArea || !preview.ReadyAt(viewport))
            {
                StopFramedLayerScan("请在完整穿搭画面中框选衣片，再检查遮挡层。");
                return;
            }
            var size = preview.PixelSize;
            var region = ToReadback(selectedRegion, size.x, size.y);
            if (region.width <= 0 || region.height <= 0) return;

            var layers = parts.Where(r => r != reportGarment && Shown(r)).Select(r => new FramedLayer {
                Renderer = r,
                Path = OriginalLayerPath(Array.IndexOf(parts, r)),
                Group = r == reportBody ? "身体" : reportOwned.Contains(r) ? "同套衣片" : "原穿搭",
                Pose = new AuthorSurfaceIntersectionWindow.PoseStamp(r)
            }).ToArray();
            if (layers.Length == 0)
            {
                StopFramedLayerScan("当前画面只有所选衣片。");
                return;
            }
            framedLayerScan = new FramedLayerScan {
                Selection = selectedRegion, Viewport = viewport, Region = region, Size = size,
                Pivot = preview.Pivot, Camera = FramedCamera(), Layers = layers,
                Cloth = new AuthorSurfaceIntersectionWindow.PoseStamp(reportGarment),
                Buffer = new Texture2D(size.x, size.y, TextureFormat.RGB24, false) { hideFlags = HideFlags.HideAndDontSave }
            };
            try
            {
                framedLayerScan.ClothDepth = AuthorFitVisibleSkin.RegionDepth(preview, size, region, reportGarment);
                framedLayerScan.Limit = AuthorFitVisibleSkin.DepthLimit(copy.GetComponent<Animator>());
            }
            catch (Exception error) { StopFramedLayerScan(error.GetBaseException().Message); }
            Repaint();
        }

        void StopFramedLayerScan(string message = null)
        {
            framedLayerScan?.ReleasePixels();
            framedLayerScan = null;
            framedLayerChoice = 0;
            framedLayerMessage = message;
        }

        bool CurrentFramedView(FramedLayerScan scan) => ReviewingReport && mode == 0 &&
            scan.Selection.Equals(selectedRegion) && scan.Viewport.size.Equals(drawnViewport) &&
            scan.Pivot.Equals(preview.Pivot) && scan.Camera.Equals(FramedCamera()) && scan.Cloth.Current();

        void UpdateFramedLayerScan()
        {
            var scan = framedLayerScan;
            if (scan == null || scan.Done) return;
            var layer = scan.Layers[scan.Index];
            if (!CurrentFramedView(scan) || !layer.Pose.Current())
            {
                StopFramedLayerScan("当前取景或姿势已改变，请重新检查这处选区。");
                Repaint();
                return;
            }
            try
            {
                // Material effects can animate between editor updates. Compare each hide/restore within one update.
                var wearing = ReadRegion(scan.Viewport, scan.Region, scan.Buffer, scan.Size);
                var mask = new Color32[wearing.Length];
                var score = ReadGarmentVisibility(scan.Viewport, scan.Region, scan.Buffer, scan.Size, layer.Renderer,
                    reportGarment, wearing, mask, true, out _);
                if (CountChanged(wearing, ReadRegion(scan.Viewport, scan.Region, scan.Buffer, scan.Size)) != 0)
                    layer.Error = "恢复显示后画面仍在变化。可停在要复核的姿势后重试。";
                else if (score.garmentOverlap > 0)
                {
                    var depth = AuthorFitVisibleSkin.RegionDepth(preview, scan.Size, scan.Region, layer.Renderer);
                    layer.Near = AuthorFitVisibleSkin.ConfirmNearSkin(depth, scan.ClothDepth, mask, scan.Limit).Count(pixel => pixel);
                }
            }
            catch (Exception error) { layer.Error = error.GetBaseException().Message; }
            scan.Index++;
            if (scan.Done)
            {
                if (!scan.Layers.All(item => item.Pose.Current()))
                    StopFramedLayerScan("当前取景或姿势已改变，请重新检查这处选区。");
                else scan.ReleasePixels();
            }
            Repaint();
        }

        bool FocusFramedLayer(FramedLayer layer)
        {
            var scan = framedLayerScan;
            if (scan == null || !scan.Done || !CurrentFramedView(scan) || !scan.Layers.All(item => item.Pose.Current()))
            {
                StopFramedLayerScan("当前取景或姿势已改变，请重新检查这处选区。");
                return false;
            }
            SetReportOpponent(layer.Renderer, Array.IndexOf(parts, layer.Renderer));
            OpenReportIntersection(false);
            preview.Render(scan.Viewport);
            return CompareGarmentRegion(scan.Selection, scan.Viewport) != null;
        }

        void DrawFramedLayerScan()
        {
            if (mode != 0) return;
            var scan = framedLayerScan;
            if (scan != null && !scan.Done)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField($"检查框内遮挡 {scan.Index}/{scan.Layers.Length}", EditorStyles.miniLabel);
                    if (GUILayout.Button("取消检查", GUILayout.ExpandWidth(false))) StopFramedLayerScan("已取消框内遮挡检查。");
                }
                return;
            }
            using (new EditorGUI.DisabledScope(selectedRegion.width <= 0 || selectedRegion.height <= 0))
                if (GUILayout.Button("检查框内的遮挡层")) BeginFramedLayerScan();
            if (framedLayerMessage != null)
                EditorGUILayout.LabelField(framedLayerMessage, EditorStyles.wordWrappedMiniLabel);
            if (scan == null || scan != framedLayerScan) return;
            var hits = scan.Layers.Where(layer => layer.Near > 0).OrderByDescending(layer => layer.Near)
                .ThenBy(layer => layer.Path, StringComparer.Ordinal).ToArray();
            if (hits.Length > 0)
            {
                var labels = hits.Select(layer => $"{layer.Near} 像素 · {layer.Group} · {layer.Path}").ToArray();
                framedLayerChoice = EditorGUILayout.Popup("框内近处遮挡", framedLayerChoice, labels);
                if (GUILayout.Button("显示这一层的遮挡范围"))
                {
                    FocusFramedLayer(hits[framedLayerChoice]);
                    Repaint();
                    GUIUtility.ExitGUI();
                }
            }
            else EditorGUILayout.LabelField("本次取样未找到挡在这片布料近处的可见层。", EditorStyles.wordWrappedMiniLabel);
            foreach (var layer in scan.Layers.Where(layer => layer.Error != null))
                EditorGUILayout.LabelField(layer.Path + " · " + layer.Error, EditorStyles.wordWrappedMiniLabel);
        }
    }
}
