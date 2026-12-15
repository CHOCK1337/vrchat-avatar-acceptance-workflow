using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        AuthorFitLayerToggle layerToggle;
        string layerToggleMessage;
        bool showLayerToggleChoices;
        Renderer[] layerToggleChoices = Array.Empty<Renderer>();
        readonly HashSet<Renderer> selectedLayersForToggle = new HashSet<Renderer>();

        void BeginLayerToggle()
        {
            if (!reportOutfit)
                throw new InvalidOperationException("衣装在构建时已被分散，需要在对应的原候选里设置原穿搭联动。");
            if (layerScan != null || reportOpponent == reportBody ||
                !originalLayers.Any(layer => layer.Renderer == reportOpponent && layer.Crossings > 0))
                throw new InvalidOperationException("请从有交线的原穿搭列表选择要联动的一层。");

            StartLayerToggle(new[] { reportOpponent });
        }

        internal Renderer[] LayerToggleChoices()
        {
            if (!reportOutfit || !fitReport.builtMenuVerified) return Array.Empty<Renderer>();
            var contacts = fitReport.parts.SelectMany(part => part.originalLayerContacts ??
                Array.Empty<AuthorGarmentFitBuild.OriginalLayerContact>())
                .Where(layer => layer.crossings?.Any(count => count > 0) == true)
                .ToLookup(layer => layer.path, StringComparer.Ordinal);
            var checkedLayers = new HashSet<Renderer>(originalLayers.Where(layer => layer.Crossings > 0)
                .Select(layer => layer.Renderer));
            return VisibleOriginalLayers(parts, reportOutfit, reportBody, reportOwned).Where(renderer =>
            {
                var path = paths[Array.IndexOf(parts, renderer)];
                var mesh = AuthorSurfaceIntersection.MeshOf(renderer);
                if (Array.IndexOf(paths, path) != Array.LastIndexOf(paths, path) || !mesh || !EditorUtility.IsPersistent(mesh))
                    return false;
                if (checkedLayers.Contains(renderer)) return true;
                if (!contacts.Contains(path)) return false;
                var identity = AuthorAssets.ObjectId(mesh);
                return contacts[path].All(layer => layer.meshId == identity);
            }).OrderBy(layer => paths[Array.IndexOf(parts, layer)], StringComparer.Ordinal).ToArray();
        }

        internal void BeginBatchLayerToggle(Renderer[] selected)
        {
            var available = LayerToggleChoices();
            if (selected.Distinct().Count() < 2 || selected.Any(layer => !available.Contains(layer)) || layerScan != null)
                throw new InvalidOperationException("请从当前可见、已记录交线的原穿搭中选择至少两层。");
            StartLayerToggle(selected);
        }

        void StartLayerToggle(Renderer[] selected)
        {
            ClearLayerToggle(null);
            layerToggle = new AuthorFitLayerToggle(reportCandidate, fitReport, reportCandidateHash, copy, reportOutfit, selected);
            layerToggleMessage = "正在读取原候选的实际穿脱";
            Repaint();
        }

        void ForgetLayerToggleChoices()
        {
            showLayerToggleChoices = false;
            layerToggleChoices = Array.Empty<Renderer>();
            selectedLayersForToggle.Clear();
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
                if (layerToggle == null && reportOutfit && fitReport.builtMenuVerified) DrawLayerToggleChoices();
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

        void DrawLayerToggleChoices()
        {
            bool expanded = EditorGUILayout.Foldout(showLayerToggleChoices, "穿衣时同时收起多层", true);
            if (expanded && !showLayerToggleChoices) RefreshLayerToggleChoices();
            showLayerToggleChoices = expanded;
            if (!expanded) return;
            if (layerToggleChoices.Length < 2)
            {
                EditorGUILayout.LabelField("当前报告中少于两层可唯一绑定的原穿搭。", EditorStyles.wordWrappedMiniLabel);
                return;
            }
            foreach (var renderer in layerToggleChoices)
            {
                string label = paths[Array.IndexOf(parts, renderer)];
                if (EditorGUILayout.ToggleLeft(label, selectedLayersForToggle.Contains(renderer)))
                    selectedLayersForToggle.Add(renderer);
                else selectedLayersForToggle.Remove(renderer);
            }
            using (new EditorGUI.DisabledScope(selectedLayersForToggle.Count < 2))
                if (GUILayout.Button("用同一开关试测已选各层"))
                    try { BeginBatchLayerToggle(layerToggleChoices.Where(selectedLayersForToggle.Contains).ToArray()); }
                    catch (InvalidOperationException error) { ClearLayerToggle(error.Message); }
        }

        void RefreshLayerToggleChoices()
        {
            layerToggleChoices = LayerToggleChoices();
            selectedLayersForToggle.IntersectWith(layerToggleChoices);
        }

        internal AuthorFitLayerToggle.Readback ReadLayerMenu(string menu, string outfitPath, string bodyPath, string[] targetPaths,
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

            var targets = targetPaths.Select(TargetIndex).ToArray();
            int body = TargetIndex(bodyPath);
            var outfit = AuthorReviewLocations.Find(copy.transform, outfitPath, out var outfitMatch);
            if (outfitMatch != ReviewLocationMatch.Exact || targets.Any(index => parts[index].transform.IsChildOf(outfit[0])))
                throw new InvalidOperationException("构建后衣装与所选层的归属已改变。");
            if (original)
            {
                var controlled = targetPaths.FirstOrDefault(path => AuthorFitLayerToggle.ExistingVisibilityTrack(copy, path));
                if (controlled != null)
                    throw new InvalidOperationException($"「{controlled}」已有菜单或动画控制显示。请在候选中合并原有切换逻辑。");
            }

            var owned = parts.Select((r, i) => (renderer: r, index: i)).Where(p => p.renderer.transform.IsChildOf(outfit[0]))
                .Select(p => p.index).ToArray();
            int[] switches = { 0, 1, 2, 1, 2 };
            var states = new AuthorFitLayerToggle.Readback {
                Targets = targets, RenderPaths = paths.ToArray(), Visible = new bool[switches.Length][], Worn = new bool[switches.Length],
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
            if (original)
                foreach (int target in targets.Where(index => !states.Visible[2][index]))
                    throw new InvalidOperationException($"「{paths[target]}」已经在当前穿衣状态下隐藏。");
            return states;
        }
    }
}
