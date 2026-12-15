using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed class FootwearDifference
    {
        public int partIndex, changed;
        public string path;
    }

    internal sealed class FootwearComparison
    {
        public RectInt region;
        public int allHiddenChanged = -1, onlyWhenHiddenTogether;
        public int bodyChanged, garmentOverlap;
        public int nearSkin = -1;
        internal int separatedToes, toesOutside;
        internal byte shoeSides;
        internal Color32[] originalRegion;
        internal IReadOnlyList<bool> confirmedPixels;
        public readonly List<FootwearDifference> rows = new List<FootwearDifference>();
    }

    internal sealed partial class AuthorFootwearReview
    {
        Rect selectedRegion;
        Vector2 dragStart;
        int dragControl;
        bool dragging, compareRequested;
        int requestedOverlay = -1, shownOverlay = -1;
        Texture2D differenceOverlay;
        FootwearComparison comparison;
        string compareMessage;
        Vector2Int drawnPixels;
        Vector2 drawnViewport;
        Vector2 compareScroll;
        internal const int PixelThreshold = 8;
        const int AllLayersOverlay = -2;

        // IMGUI coordinates start at the top left. ReadPixels uses texture pixels from the bottom left.
        internal static RectInt ToReadback(Rect normalized, int width, int height)
        {
            if (width <= 0 || height <= 0 || !(normalized.width > 0 && normalized.height > 0)) return default;
            int x0 = Mathf.FloorToInt(Mathf.Clamp01(normalized.xMin) * width);
            int x1 = Mathf.CeilToInt(Mathf.Clamp01(normalized.xMax) * width);
            int top = Mathf.FloorToInt(Mathf.Clamp01(normalized.yMin) * height);
            int bottom = Mathf.CeilToInt(Mathf.Clamp01(normalized.yMax) * height);
            return new RectInt(x0, height-bottom, x1-x0, bottom-top);
        }

        internal static Rect FitImage(Rect viewport, int width, int height)
        {
            if (width <= 0 || height <= 0) return default;
            float scale = Mathf.Min(viewport.width / width, viewport.height / height);
            var size = new Vector2(width, height) * scale;
            return new Rect(viewport.center - size * .5f, size);
        }

        static Vector2 NormalizedPoint(Rect image, Vector2 point) => new Vector2(
            Mathf.Clamp01((point.x-image.x)/image.width), Mathf.Clamp01((point.y-image.y)/image.height));

        static Rect GuiRegion(Rect image, Rect normalized) => new Rect(
            image.x + image.width * normalized.x, image.y + image.height * normalized.y,
            image.width * normalized.width, image.height * normalized.height);

        static bool PixelsDiffer(Color32 a, Color32 b) =>
            Math.Abs(a.r-b.r) >= PixelThreshold || Math.Abs(a.g-b.g) >= PixelThreshold || Math.Abs(a.b-b.b) >= PixelThreshold;

        internal static int CountChanged(Color32[] before, Color32[] after, Color32[] overlay = null)
            => TallyChanges(before, after, overlay, null, false, out _);

        // Each individual mask contributes to the union. A group pixel can differ only after all layers disappear.
        internal static int TallyChanges(Color32[] before, Color32[] after, Color32[] overlay,
            bool[] individualUnion, bool comparingGroup, out int groupOnly)
        {
            if (before.Length != after.Length || (overlay != null && overlay.Length != before.Length))
                throw new ArgumentException("选区像素数量不同。");
            if ((individualUnion != null && individualUnion.Length != before.Length) || (comparingGroup && individualUnion == null))
                throw new ArgumentException("选区与逐层差异记录不一致。");
            groupOnly = 0;
            int count = 0;
            for (int i = 0; i < before.Length; i++)
            {
                bool changed = PixelsDiffer(before[i], after[i]);
                if (changed)
                {
                    count++;
                    if (comparingGroup) { if (!individualUnion[i]) groupOnly++; }
                    else if (individualUnion != null) individualUnion[i] = true;
                }
                if (overlay != null) overlay[i] = changed ? new Color32(255,76,31,210) : default;
            }
            return count;
        }

        string ComparisonUnavailable(Rect normalized, Rect viewport)
        {
            if (!copy || mode != 0) return "请切回完整穿搭后框选鞋面。";
            if (!string.IsNullOrEmpty(error)) return error;
            if (!preview.ReadyAt(viewport)) return "请等完整穿搭画面显示后再比较。";
            if (normalized.width <= 0 || normalized.height <= 0) return "请在画面中拖出要核对的鞋面区域。";
            if (!roles.Contains(1)) return "请将需要逐个隐藏的渲染器标为「脚／袜」。";
            if (!roles.Contains(2)) return "请标出「鞋靴」，以便核对当前穿搭是否显示鞋子。";
            if (!parts.Where((r,i) => roles[i] == 2).Any(Shown))
                return "当前没有显示所选鞋靴。请检查换装开关和部件选择。";
            if (!parts.Where((r,i) => roles[i] == 1).Any(Shown))
                return "所选脚／袜在当前菜单状态均未显示，无法做隐藏对照。";
            return null;
        }

        static bool Shown(Renderer r)
        {
            if (!r || !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy) return false;
            return AuthorSurfaceIntersection.MeshOf(r);
        }

        internal static Color32[] CropRows(Color32[] frame, int width, RectInt region)
        {
            var pixels = new Color32[region.width * region.height];
            for (int y = 0; y < region.height; y++)
                Array.Copy(frame, (region.y + y) * width + region.x, pixels, y * region.width, region.width);
            return pixels;
        }

        Color32[] ReadRegion(Rect viewport, RectInt pixels, Texture2D buffer, Vector2Int expected)
        {
            preview.Dirty = true;
            var frame = preview.Render(viewport) as RenderTexture;
            if (!frame || frame.width != expected.x || frame.height != expected.y)
                throw new InvalidOperationException("相机画面尺寸已变，请重新框选。");
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = frame;
                // A partial ReadPixels may address a mirrored source rectangle on D3D11.
                // A full read keeps the same row order as the on-screen capture on every backend.
                buffer.ReadPixels(new Rect(0,0,frame.width,frame.height),0,0,false);
                return CropRows(buffer.GetPixels32(),frame.width,pixels);
            }
            finally { RenderTexture.active = previous; }
        }

        internal FootwearComparison CompareRegion(Rect normalizedTopLeft, Rect viewport, int overlayPart = -1)
        {
            InvalidateComparison(false);
            selectedRegion = normalizedTopLeft;
            if (ReviewingReport) return CompareGarmentRegion(normalizedTopLeft, viewport);
            compareMessage = ComparisonUnavailable(normalizedTopLeft,viewport);
            if (compareMessage != null) return null;
            var dimensions = preview.PixelSize;
            var region = ToReadback(normalizedTopLeft, dimensions.x, dimensions.y);
            if (region.width <= 0 || region.height <= 0) { compareMessage = "选区未覆盖画面像素。"; return null; }
            if (overlayPart >= 0 && (overlayPart >= parts.Length || roles[overlayPart] != 1 || !Shown(parts[overlayPart])))
            { compareMessage = "请选择当前显示的脚或袜。"; return null; }

            var report = new FootwearComparison { region = region };
            Texture2D buffer = null;
            bool fullFrameRestored = false;
            try
            {
                buffer = new Texture2D(dimensions.x,dimensions.y,TextureFormat.RGB24,false) { hideFlags = HideFlags.HideAndDontSave };
                var original = ReadRegion(viewport,region,buffer,dimensions);
                var layers = parts.Where((renderer, i) => roles[i] == 1 && Shown(renderer)).ToArray();
                var individualUnion = layers.Length > 1 ? new bool[original.Length] : null;
                foreach (int i in Enumerable.Range(0,parts.Length).Where(index => roles[index] == 1))
                {
                    var part = parts[i];
                    var row = new FootwearDifference { partIndex = i, path = paths[i], changed = -1 };
                    report.rows.Add(row);
                    if (!Shown(part)) continue;
                    Color32[] hidden;
                    part.enabled = false;
                    try { hidden = ReadRegion(viewport,region,buffer,dimensions); }
                    finally { part.enabled = true; }
                    bool show = i == overlayPart || (overlayPart == -1 && shownOverlay < 0);
                    var mask = show ? new Color32[original.Length] : null;
                    row.changed = TallyChanges(original, hidden, mask, individualUnion, false, out _);
                    if (show && row.changed > 0) SetDifferenceOverlay(mask, region, i);
                }
                if (layers.Length > 1)
                {
                    Color32[] hidden;
                    try
                    {
                        foreach (var layer in layers) layer.enabled = false;
                        hidden = ReadRegion(viewport, region, buffer, dimensions);
                    }
                    finally { foreach (var layer in layers) if (layer) layer.enabled = true; }
                    bool show = overlayPart == AllLayersOverlay || (overlayPart == -1 && shownOverlay == -1);
                    var mask = show ? new Color32[original.Length] : null;
                    report.allHiddenChanged = TallyChanges(original, hidden, mask, individualUnion, true, out report.onlyWhenHiddenTogether);
                    if (show && report.allHiddenChanged > 0) SetDifferenceOverlay(mask, region, AllLayersOverlay);
                }
                var restored = ReadRegion(viewport,region,buffer,dimensions);
                fullFrameRestored = true;
                if (CountChanged(original,restored) != 0)
                    throw new InvalidOperationException("恢复完整穿搭后，选区自身仍在变化。本次无法可靠比较。");
                comparison = report;
                return report;
            }
            catch (Exception ex)
            {
                InvalidateComparison(false);
                compareMessage = ex.GetBaseException().Message;
                return null;
            }
            finally
            {
                if (buffer) DestroyImmediate(buffer);
                if (!fullFrameRestored) preview.Dirty = true;
                Repaint();
            }
        }

        void SetDifferenceOverlay(Color32[] mask, RectInt region, int layer)
        {
            differenceOverlay = new Texture2D(region.width, region.height, TextureFormat.RGBA32, false)
                { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            differenceOverlay.SetPixels32(mask);
            differenceOverlay.Apply(false, false);
            shownOverlay = layer;
        }

        void InvalidateComparison(bool clearRegion)
        {
            StopFramedLayerScan();
            StopLiningFit();
            comparison = null; compareMessage = null; compareRequested = false; requestedOverlay = -1; shownOverlay = -1;
            if (differenceOverlay) DestroyImmediate(differenceOverlay);
            differenceOverlay = null;
            if (clearRegion)
            {
                selectedRegion = default;
                if (dragging && GUIUtility.hotControl == dragControl) GUIUtility.hotControl = 0;
                dragging = false;
            }
        }

        void DrawComparisonFrame(Rect viewport)
        {
            var ev = Event.current;
            if (ev.type == EventType.Repaint && string.IsNullOrEmpty(error))
            {
                var frame = preview.Render(viewport);
                if (frame)
                {
                    var pixels = new Vector2Int(frame.width, frame.height);
                    if (pixels != drawnPixels || drawnViewport != viewport.size)
                    {
                        InvalidateComparison(true);
                        drawnPixels = pixels; drawnViewport = viewport.size;
                        // A resize invalidates panels below the preview. Rebuild their layout before drawing them.
                        Repaint();
                        GUIUtility.ExitGUI();
                    }
                    if (compareRequested)
                    {
                        CompareRegion(selectedRegion,viewport,requestedOverlay);
                        // The result adds rows to GUILayout. Start a new layout pass before showing them.
                        Repaint();
                        GUIUtility.ExitGUI();
                    }
                    GUI.DrawTexture(viewport, frame, ScaleMode.ScaleToFit);
                }
            }
            int control = GUIUtility.GetControlID(FocusType.Passive,viewport);
            if (preview.ShowingContactArea || (mode != 0 && !CanCompareGarment) || !string.IsNullOrEmpty(error) || drawnPixels.x <= 0) return;
            var image = FitImage(viewport,drawnPixels.x,drawnPixels.y);
            if (image.width <= 0 || image.height <= 0) return;
            if (ev.type == EventType.MouseDown && ev.button == 0 && image.Contains(ev.mousePosition))
            {
                InvalidateComparison(false); selectedRegion = default;
                dragStart = NormalizedPoint(image,ev.mousePosition); dragging = true; dragControl = control;
                GUIUtility.hotControl = control; ev.Use(); Repaint();
            }
            else if (dragging && GUIUtility.hotControl == control && (ev.type == EventType.MouseDrag || ev.type == EventType.MouseUp))
            {
                var end = NormalizedPoint(image,ev.mousePosition);
                selectedRegion = Rect.MinMaxRect(Mathf.Min(dragStart.x,end.x), Mathf.Min(dragStart.y,end.y),
                    Mathf.Max(dragStart.x,end.x), Mathf.Max(dragStart.y,end.y));
                if (ev.type == EventType.MouseUp) { dragging = false; GUIUtility.hotControl = 0; }
                ev.Use(); Repaint();
            }
            else if (dragging && ev.type == EventType.KeyDown && ev.keyCode == KeyCode.Escape)
            { InvalidateComparison(true); ev.Use(); Repaint(); }
            if (selectedRegion.width <= 0 || selectedRegion.height <= 0 || ev.type != EventType.Repaint) return;
            Rect box = GuiRegion(image, selectedRegion);
            if (comparison != null && differenceOverlay)
            {
                var roi = comparison.region;
                var exact = new Rect((float)roi.x/drawnPixels.x, (float)(drawnPixels.y-roi.yMax)/drawnPixels.y,
                    (float)roi.width/drawnPixels.x,(float)roi.height/drawnPixels.y);
                GUI.DrawTexture(GuiRegion(image,exact),differenceOverlay,ScaleMode.StretchToFill,true);
            }
            var line = new Color(.2f,.9f,1f);
            EditorGUI.DrawRect(new Rect(box.x,box.y,box.width,1),line);
            EditorGUI.DrawRect(new Rect(box.x,box.yMax-1,box.width,1),line);
            EditorGUI.DrawRect(new Rect(box.x,box.y,1,box.height),line);
            EditorGUI.DrawRect(new Rect(box.xMax-1,box.y,1,box.height),line);
        }

        void DrawComparisonPanel()
        {
            if (preview.ShowingContactArea) return;
            if (ReviewingReport) { DrawGarmentComparisonPanel(); return; }
            if (mode != 0) return;
            if (selectedRegion.width <= 0 || selectedRegion.height <= 0)
                EditorGUILayout.LabelField("在完整穿搭上拖框，圈出要核对的鞋面。",EditorStyles.miniLabel);
            if (GUILayout.Button("比较框选鞋面中的脚／袜"))
            {
                compareMessage = ComparisonUnavailable(selectedRegion,new Rect(Vector2.zero,drawnViewport));
                if (compareMessage == null) { requestedOverlay = -1; compareRequested = true; Repaint(); }
            }
            if (!string.IsNullOrEmpty(compareMessage)) EditorGUILayout.HelpBox(compareMessage, MessageType.Info);
            if (comparison == null) return;
            var region = comparison.region;
            EditorGUILayout.LabelField("选区 " + region.width + " × " + region.height + " 像素 · RGB 任一通道差值 ≥ " + PixelThreshold,
                EditorStyles.miniLabel);
            EditorGUILayout.LabelField("橙色标记隐藏部件后的画面变化。鞋口与镂空处的正常露肤也可能出现差异。",EditorStyles.wordWrappedMiniLabel);
            if (comparison.allHiddenChanged >= 0)
            {
                EditorGUILayout.LabelField($"同时隐藏脚和内层：{comparison.allHiddenChanged} 像素，其中 {comparison.onlyWhenHiddenTogether} 像素只在同时隐藏时改变。", EditorStyles.wordWrappedMiniLabel);
                using (new EditorGUI.DisabledScope(comparison.allHiddenChanged == 0 || shownOverlay == AllLayersOverlay))
                    if (GUILayout.Button(shownOverlay == AllLayersOverlay ? "正在显示多层差异" : "查看多层差异"))
                    { requestedOverlay = AllLayersOverlay; compareRequested = true; Repaint(); }
            }
            compareScroll = EditorGUILayout.BeginScrollView(compareScroll,GUILayout.Height(Mathf.Min(86,comparison.rows.Count*22+6)));
            foreach (var row in comparison.rows)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    string label = string.IsNullOrEmpty(row.path) ? copy.name : row.path;
                    EditorGUILayout.LabelField(label+" · "+(row.changed<0?"当前未显示":row.changed+" 像素"),EditorStyles.wordWrappedMiniLabel);
                    using (new EditorGUI.DisabledScope(row.changed<=0 || row.partIndex==shownOverlay))
                        if (GUILayout.Button(row.partIndex==shownOverlay?"正在显示":"查看差异",GUILayout.Width(67)))
                        { requestedOverlay = row.partIndex; compareRequested = true; Repaint(); }
                }
            }
            EditorGUILayout.EndScrollView();
        }
    }
}
