using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        AuthorFitLayerToggle layerToggle;
        string layerToggleMessage;

        void BeginLayerToggle()
        {
            if (!reportOutfit)
                throw new InvalidOperationException("衣装在构建时已被分散，需要在对应的原候选里设置原穿搭联动。");
            if (layerScan != null || reportOpponent == reportBody ||
                !originalLayers.Any(layer => layer.Renderer == reportOpponent && layer.Crossings > 0))
                throw new InvalidOperationException("请从有交线的原穿搭列表选择要联动的一层。");

            ClearLayerToggle(null);
            layerToggle = new AuthorFitLayerToggle(reportCandidate, fitReport, reportCandidateHash, copy, reportOutfit, reportOpponent);
            layerToggleMessage = "正在读取原候选的实际穿脱";
            Repaint();
        }

        void UpdateLayerToggle()
        {
            if (layerToggle == null || layerToggle.Verified) return;
            try
            {
                layerToggle.Advance();
                layerToggleMessage = layerToggle.Verified
                    ? "已验证两轮穿脱。穿衣时仅收起所选层，脱下时恢复其原状态。"
                    : "正在构建联动副本并重放穿脱";
                Repaint();
            }
            catch (Exception error) { ClearLayerToggle(error.GetBaseException().Message); }
        }

        void ClearLayerToggle(string message)
        {
            layerToggle = null;
            layerToggleMessage = message;
            if (message != null) Repaint();
        }

        GameObject SaveLayerToggle()
        {
            if (layerToggle == null || !layerToggle.Verified)
                throw new InvalidOperationException("请先通过实际穿脱验证。");
            return layerToggle.SaveVariant();
        }

        void DrawLayerToggle()
        {
            if (layerToggle == null)
            {
                if (reportOutfit && layerScan == null && originalLayers.Any(layer => layer.Renderer == reportOpponent && layer.Crossings > 0) &&
                    GUILayout.Button("试测穿衣时收起所选层"))
                    try { BeginLayerToggle(); }
                    catch (InvalidOperationException error) { ClearLayerToggle(error.Message); }
            }
            else if (!layerToggle.Verified && GUILayout.Button("取消穿脱试测"))
                ClearLayerToggle("已取消穿脱试测。");
            else if (layerToggle.Verified)
            {
                try
                {
                    if (layerToggle.Saved)
                    {
                        if (GUILayout.Button("定位已保存的联动候选")) EditorGUIUtility.PingObject(layerToggle.Saved);
                    }
                    else if (GUILayout.Button("另存穿脱联动候选"))
                        EditorGUIUtility.PingObject(SaveLayerToggle());
                }
                catch (Exception error) { ClearLayerToggle(error.GetBaseException().Message); }
            }

            if (!string.IsNullOrEmpty(layerToggleMessage))
                EditorGUILayout.LabelField(layerToggleMessage, EditorStyles.wordWrappedMiniLabel);
        }

        internal AuthorFitLayerToggle.Readback ReadLayerMenu(string menu, string outfitPath, string bodyPath, string targetPath,
            bool original)
        {
            if (!copy) throw new InvalidOperationException(error ?? "无法构建穿脱试测。");
            int menuIndex = AuthorGarmentFitReportReview.MenuIndex(toggleNames ?? Array.Empty<string>(), menu);
            int TargetIndex(string path)
            {
                var nodes = AuthorReviewLocations.Find(copy.transform, path, out var match);
                int index = Array.IndexOf(paths, path);
                if (match != ReviewLocationMatch.Exact || index < 0 || Array.LastIndexOf(paths, path) != index ||
                    parts[index].transform != nodes[0])
                    throw new InvalidOperationException("构建后无法唯一定位 " + path + "。");
                return index;
            }

            int target = TargetIndex(targetPath);
            int body = TargetIndex(bodyPath);
            var outfit = AuthorReviewLocations.Find(copy.transform, outfitPath, out var outfitMatch);
            if (outfitMatch != ReviewLocationMatch.Exact || parts[target].transform.IsChildOf(outfit[0]))
                throw new InvalidOperationException("构建后衣装与所选层的归属已改变。");
            if (original && AuthorFitLayerToggle.ExistingVisibilityTrack(copy, targetPath))
                throw new InvalidOperationException("所选层已由原菜单或动画控制显示。请在候选中合并原有切换逻辑。");

            var owned = parts.Select((r, i) => (renderer: r, index: i)).Where(p => p.renderer.transform.IsChildOf(outfit[0]))
                .Select(p => p.index).ToArray();
            int[] switches = { 0, 1, 2, 1, 2 };
            var states = new AuthorFitLayerToggle.Readback {
                Target = target, RenderPaths = paths.ToArray(), Visible = new bool[switches.Length][], Worn = new bool[switches.Length],
                Menus = WorkbenchGesturePreview.ReadMenu(copy).Select(c => c.Path + "|" + c.Type + "|" + c.Parameter + "|" + c.Value).ToArray()
            };
            for (int frame = 0; frame < switches.Length; frame++)
            {
                int value = switches[frame];
                SampleToggle(menuIndex, value);
                var shown = states.Visible[frame] = parts.Select(Shown).ToArray();
                bool worn = states.Worn[frame] = owned.Any(i => shown[i]);
                if (!shown[body] || (value != 0 && worn != (value == 2)))
                    throw new InvalidOperationException("实际开关无法反复穿脱整衣并保持身体可见。");
            }
            if (original && !states.Visible[2][target])
                throw new InvalidOperationException("所选层在当前换装菜单的穿衣状态下已经隐藏。");
            return states;
        }
    }
}
