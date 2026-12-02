
using System;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        bool CanCompareGarment => ReviewingReport && (mode == 0 || mode == 3);

        internal static bool[] VisibleBodyPixels(Color32[] wearing, Color32[] withoutBody, bool[] bodyFootprint)
        {
            var exposed = new bool[bodyFootprint.Length];
            for (int i = 0; i < exposed.Length; i++)
                exposed[i] = bodyFootprint[i] && PixelsDiffer(wearing[i], withoutBody[i]);
            return exposed;
        }

        internal static (int bodyChanged, int garmentOverlap) TallyGarmentOverlap(
            Color32[] original, Color32[] noBody, Color32[] neither, Color32[] mask)
            => (CountChanged(original, noBody), AddGarmentOverlap(original, noBody, noBody, neither, mask));

        internal static int AddGarmentOverlap(Color32[] worn, Color32[] withoutOpponent,
            Color32[] clothPass, Color32[] emptyPass, Color32[] mask)
        {
            if (worn.Length != withoutOpponent.Length || worn.Length != clothPass.Length ||
                worn.Length != emptyPass.Length || worn.Length != mask.Length)
                throw new ArgumentException("选区像素数量不同。");
            int added = 0;
            for (int i = 0; i < worn.Length; i++)
            {
                // The alternate backdrop confirms garment coverage only. The skin must change
                // the original render when hidden, and a cutout still has no garment signal.
                if (mask[i].a != 0 || !PixelsDiffer(worn[i], withoutOpponent[i]) ||
                    !PixelsDiffer(clothPass[i], emptyPass[i])) continue;
                mask[i] = new Color32(255, 76, 31, 210);
                added++;
            }
            return added;
        }

        (int bodyChanged, int garmentOverlap) ReadGarmentVisibility(Rect viewport, RectInt region,
            Texture2D buffer, Vector2Int size, Renderer opponent, Renderer garment, Color32[] worn,
            Color32[] mask, bool checkContrast, out Color32[] withoutOpponent)
        {
            (Color32[] Cloth, Color32[] Empty) ReadPair()
            {
                var cloth = ReadRegion(viewport, region, buffer, size);
                garment.enabled = false;
                try { return (cloth, ReadRegion(viewport, region, buffer, size)); }
                finally { garment.enabled = true; }
            }

            opponent.enabled = false;
            try
            {
                var normal = ReadPair();
                withoutOpponent = normal.Cloth;
                var counts = TallyGarmentOverlap(worn, normal.Cloth, normal.Empty, mask);
                if (checkContrast && counts.bodyChanged > counts.garmentOverlap)
                {
                    var contrast = preview.WithContrastBackdrop(ReadPair);
                    counts.garmentOverlap += AddGarmentOverlap(worn, normal.Cloth, contrast.Cloth, contrast.Empty, mask);
                }
                return counts;
            }
            finally { opponent.enabled = true; }
        }

        FootwearComparison CompareGarmentRegion(Rect normalized, Rect viewport)
        {
            if (!CanCompareGarment || !Shown(reportOpponent) || !Shown(reportGarment))
            {
                compareMessage = "切回完整穿搭或只看这两层，再比较遮挡。";
                return null;
            }
            if (!preview.ReadyAt(viewport))
            {
                compareMessage = "请等原材质画面显示后再比较。";
                return null;
            }
            var size = preview.PixelSize;
            var region = ToReadback(normalized, size.x, size.y);
            if (region.width <= 0 || region.height <= 0)
            {
                compareMessage = "先用鼠标框选要核对的区域。";
                return null;
            }
            var buffer = new Texture2D(size.x, size.y, TextureFormat.RGB24, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                bool compareDepth = AuthorSurfaceIntersection.MeshOf(reportOpponent);
                bool compareFoot = reportOpponent == reportBody;
                var original = ReadRegion(viewport, region, buffer, size);
                var mask = new Color32[original.Length];
                var counts = ReadGarmentVisibility(viewport, region, buffer, size, reportOpponent, reportGarment,
                    original, mask, compareDepth, out var withoutLayer);
                var restored = ReadRegion(viewport, region, buffer, size);
                if (CountChanged(original, restored) != 0)
                    throw new InvalidOperationException("恢复显示后画面仍在变化，请重新检查该姿势。");
                var compared = new FootwearComparison {
                    region = region, bodyChanged = counts.bodyChanged, garmentOverlap = counts.garmentOverlap
                };
                if (compareDepth)
                {
                    var rig = copy.GetComponent<Animator>();
                    float maxDepth = AuthorFitVisibleSkin.DepthLimit(rig);
                    var optical = new AuthorFitVisibleSkin(preview, size, region, reportOpponent, reportGarment, mask, maxDepth);
                    var overlay = optical.Overlay();
                    compared.nearSkin = optical.Initial;
                    compared.originalRegion = original;
                    compared.confirmedPixels = optical.ConfirmedPixels;
                    if (compareFoot && compared.bodyChanged > 0)
                    {
                        var exposed = new Color32[original.Length];
                        CountChanged(original, withoutLayer, exposed);
                        var toes = optical.CompareForefoot(rig, exposed, mask, overlay, maxDepth);
                        compared.shoeSides = toes.Sides;
                        compared.separatedToes = toes.Separated;
                        compared.toesOutside = toes.Outside;
                    }
                    if (compared.nearSkin + compared.separatedToes + compared.toesOutside > 0)
                        SetDifferenceOverlay(overlay, region, 0);
                }
                else if (counts.garmentOverlap > 0) SetDifferenceOverlay(mask, region, 0);
                return comparison = compared;
            }
            catch (Exception ex)
            {
                InvalidateComparison(false);
                compareMessage = ex.GetBaseException().Message;
                preview.Dirty = true;
                return null;
            }
            finally { DestroyImmediate(buffer); Repaint(); }
        }

        void DrawGarmentComparisonPanel()
        {
            if (!CanCompareGarment) return;
            bool body = reportOpponent == reportBody;
            string layer = body ? "身体" : reportOpponent.name;
            if (selectedRegion.width <= 0 || selectedRegion.height <= 0)
                EditorGUILayout.LabelField("拖框圈出衣片上需要复核的位置。", EditorStyles.wordWrappedMiniLabel);
            DrawFramedLayerScan();
            using (new EditorGUI.DisabledScope(selectedRegion.width <= 0 || selectedRegion.height <= 0))
                if (GUILayout.Button("比较被" + layer + "挡住的衣片"))
                {
                    compareRequested = true;
                    Repaint();
                }
            if (!string.IsNullOrEmpty(compareMessage)) EditorGUILayout.HelpBox(compareMessage, MessageType.Info);
            if (comparison == null) return;
            EditorGUILayout.LabelField($"选区 {comparison.region.width} × {comparison.region.height} 像素 · 隐藏{layer}后出现衣片 {comparison.garmentOverlap} 像素",
                EditorStyles.wordWrappedMiniLabel);
            if (comparison.nearSkin >= 0)
            {
                EditorGUILayout.LabelField($"橙色标出{layer}挡在邻近布料前的 {comparison.nearSkin} 个像素。确认这处需要覆盖后再试修。",
                    EditorStyles.wordWrappedMiniLabel);
                if (comparison.separatedToes + comparison.toesOutside > 0)
                    EditorGUILayout.LabelField($"蓝色标出选区中趾骨前的身体。{comparison.separatedToes} 个像素和衣片相隔较远，" +
                        $"{comparison.toesOutside} 个像素超出衣片轮廓。可换侧面与原版核对鞋头、鞋口及袜层。",
                        EditorStyles.wordWrappedMiniLabel);
                if (!WornShapePreviewActive && mode == 0 && reportGrip == 0 && fitReport.builtMenuVerified && comparison.nearSkin > 0 &&
                    reportOpponent is SkinnedMeshRenderer && localPatch == null && liningTrial == null &&
                    GUILayout.Button(body ? "试修框选露肤" : "试修框选的层间穿插"))
                {
                    try { BeginVisibleSkinPatch(); }
                    catch (Exception failure) { StopLocalPatch(failure.GetBaseException().Message); }
                }
                if (!WornShapePreviewActive && mode == 0 && reportGrip == 0 && fitReport.builtMenuVerified && comparison.shoeSides != 0 &&
                    localPatch == null && GUILayout.Button(new GUIContent("试修闭合鞋头", "将需要遮住的脚趾和鞋底一起框选。")))
                {
                    try { BeginForefootSkinPatch(); }
                    catch (Exception failure) { StopLocalPatch(failure.GetBaseException().Message); }
                }
            }
            else EditorGUILayout.LabelField("橙色标出隐藏" + layer + "后才看到的衣片。结合交线、侧面与原衣装外观判断。",
                EditorStyles.wordWrappedMiniLabel);
            DrawLiningFit();
        }
    }
}
