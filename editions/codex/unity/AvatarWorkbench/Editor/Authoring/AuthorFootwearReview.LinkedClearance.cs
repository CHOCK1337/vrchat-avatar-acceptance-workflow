using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        int linkedClearanceChoice;
        string linkedClearanceMessage;
        GameObject linkedClearanceCandidate;

        static string[] LinkedClearanceShapes(AuthorGarmentFitBuild.FitReport report, AuthorGarmentFitBuild.PartReport part)
            => report.sourceWearRules.Where(row => row.bindingStatus == "Rebound" && row.node == part.path)
                .Select(row => row.mappedShape).Where(key => !string.IsNullOrEmpty(key))
                .Distinct(StringComparer.Ordinal).ToArray();

        void DrawLinkedClearance()
        {
            if (!fitReport.builtMenuVerified || reportOpponent != reportBody) return;
            var shapes = LinkedClearanceShapes(fitReport, reportPart);
            if (shapes.Length == 0) return;
            int chosen = EditorGUILayout.Popup("身体联动形态", Mathf.Clamp(linkedClearanceChoice, 0, shapes.Length - 1), shapes);
            if (chosen != linkedClearanceChoice)
            {
                linkedClearanceChoice = chosen;
                linkedClearanceMessage = null;
                linkedClearanceCandidate = null;
            }
            if (GUILayout.Button("试修形态联动的穿模并另存"))
            {
                linkedClearanceCandidate = null;
                try
                {
                    if (AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(reportCandidate)) != reportCandidateHash)
                        throw new InvalidOperationException("候选已经变化，请重开报告后试修。");
                    linkedClearanceCandidate = SaveLinkedClearance(reportCandidate, fitReport, reportPart, shapes[chosen],
                        out linkedClearanceMessage, (step, fraction) =>
                        {
                            if (EditorUtility.DisplayCancelableProgressBar("试修形态联动的穿模", step, fraction))
                                throw new OperationCanceledException();
                        });
                }
                catch (OperationCanceledException) { linkedClearanceMessage = "已取消，可以继续编辑当前候选。"; }
                catch (Exception ex) { linkedClearanceMessage = ex.GetBaseException().Message; }
                finally { EditorUtility.ClearProgressBar(); }
            }
            if (!string.IsNullOrEmpty(linkedClearanceMessage))
                EditorGUILayout.HelpBox(linkedClearanceMessage, linkedClearanceCandidate ? MessageType.Info : MessageType.Warning);
            if (linkedClearanceCandidate && GUILayout.Button("打开另存的试修候选"))
            {
                var candidate = linkedClearanceCandidate;
                var report = AuthorGarmentFitReportReview.Load(candidate, out var message);
                if (report == null) { linkedClearanceMessage = message; return; }
                var part = report.parts.Single(row => row.path == reportPart.path);
                OpenFitReport(candidate, report, part, reportPose);
                GUIUtility.ExitGUI();
            }
        }

        internal static GameObject SaveLinkedClearance(GameObject source, AuthorGarmentFitBuild.FitReport report,
            AuthorGarmentFitBuild.PartReport part, string key, out string message, Action<string, float> progress)
        {
            message = null;
            if (!report.builtMenuVerified || !LinkedClearanceShapes(report, part).Contains(key))
                throw new InvalidOperationException("此报告缺少已核对的菜单或身体形态绑定。");
            var binding = AuthorGarmentFitReportReview.Resolve(source, report, part);
            var sourceHash = AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(source));
            var worker = CreateInstance<AuthorFootwearReview>();
            try
            {
                progress?.Invoke("构建独立试修预览", 0);
                worker.Open(source, null, "身体联动试修");
                if (!worker.copy) throw new InvalidOperationException(worker.error ?? "无法构建试修预览。");
                var built = AuthorGarmentFitReportReview.ResolveBuilt(source.transform, binding.outfit, binding.body, worker.copy.transform);
                int menu = AuthorGarmentFitReportReview.MenuIndex(worker.toggleNames ?? Array.Empty<string>(), report.menuLabel);
                worker.SampleToggle(menu, 1);
                if (built.owned.Any(Shown) || !Shown(built.body))
                    throw new InvalidOperationException("实际菜单没有正确收起衣装，请先核对换装。");
                worker.SampleToggle(menu, 2);

                var rig = worker.copy.GetComponent<Animator>();
                var authored = source.GetComponent<Animator>();
                if (!rig || !authored || !rig.isHuman || !authored.isHuman)
                    throw new InvalidOperationException("构建前后都需要可用于复核姿势的人形骨架。");
                int bodyKey = built.body.sharedMesh.GetBlendShapeIndex(key);
                if (bodyKey < 0 || !Shown(built.body) || !Mathf.Approximately(built.body.GetBlendShapeWeight(bodyKey), 0))
                    throw new InvalidOperationException("请先核对构建后的身体与形态。此试修要求穿衣默认档位为 0。");
                string issue = null;
                var links = worker.shapeLinks?.Resolve(built.body, bodyKey, out issue);
                if (links == null || !string.IsNullOrEmpty(issue) || links.Length == 0)
                    throw new InvalidOperationException(issue ?? "构建后无法唯一核对身体到衣片的形态联动。");
                var all = links.Select(link => (link, index: link.Target.sharedMesh.GetBlendShapeIndex(link.TargetKey))).ToArray();
                var selected = all.Where(item => built.owned.Contains(item.link.Target) && Shown(item.link.Target)).ToArray();
                var multipleKeys = selected.GroupBy(item => item.link.Target).FirstOrDefault(group => group.Count() > 1);
                if (multipleKeys != null)
                    throw new InvalidOperationException("同一身体形态驱动了这件衣片的多个键，请手动复核：" + multipleKeys.Key.name);
                var mapped = new Dictionary<AuthorFitLinkedClearance.Part, string>();
                foreach (var (link, index) in selected)
                {
                    var raw = built.parts.Where(pair => pair.Value == link.Target).Select(pair => pair.Key).ToArray();
                    if (raw.Length != 1 || raw[0].sharedMesh != link.Target.sharedMesh)
                        throw new InvalidOperationException("构建改变了衣片网格，无法安全把试修写回：" + link.TargetLabel);
                    string path = AnimationUtility.CalculateTransformPath(raw[0].transform, binding.outfit);
                    if (report.parts.Count(row => row.path == path &&
                        AuthorAssets.ObjectId(raw[0].sharedMesh) == row.candidateMeshId) != 1)
                        throw new InvalidOperationException("报告中的衣片身份已改变：" + path);
                    mapped.Add(new AuthorFitLinkedClearance.Part(link.Target, index), path);
                }
                if (!mapped.Values.Contains(part.path))
                    throw new InvalidOperationException("当前菜单没有显示所选联动衣片。");
                var parents = new AuthorParentFollow(rig.transform);
                if (parents.HasUnsampledParentFor(built.body) || mapped.Keys.Any(p => parents.HasUnsampledParentFor(p.Skin)))
                    throw new InvalidOperationException("所选部件受未求解的父约束影响，请在当前候选中手动复核。");

                var bodyMesh = built.body.sharedMesh;
                var stops = AuthorSurfaceMotion.SampleWeights(bodyMesh, bodyKey, 0).Where(weight => weight >= 0).ToArray();
                if (stops.Length < 2) throw new InvalidOperationException("身体缺少正向形态帧。");
                foreach (var item in all)
                {
                    var patch = mapped.Keys.SingleOrDefault(p => p.Skin == item.link.Target);
                    if (patch == null) continue;
                    if (!Mathf.Approximately(item.link.Map(0), 0) ||
                        stops.Select(item.link.Map).Any(weight => !(weight >= 0 && weight <= patch.End)))
                        throw new InvalidOperationException("衣片联动超出可试修的正向范围：" + item.link.TargetLabel);
                }

                void Sample(float weight, int pose)
                {
                    worker.SampleToggle(menu, 2);
                    AuthorFitBuiltReview.SetPose(rig, authored, pose, parents);
                    built.body.SetBlendShapeWeight(bodyKey, weight);
                    foreach (var item in all) item.link.Target.SetBlendShapeWeight(item.index, item.link.Map(weight));
                    if (!Shown(built.body) || mapped.Keys.Any(p => !Shown(p.Skin)))
                        throw new InvalidOperationException("复核期间身体或联动衣片被隐藏。");
                }

                using var solved = AuthorFitLinkedClearance.Solve(built.body, mapped.Keys.ToArray(), stops, Sample,
                    () => AuthorFitLayerClearance.VisibleLayers(worker.parts), progress);
                message = solved.Message;
                if (solved.Meshes.Count == 0) return null;
                progress?.Invoke("保存独立候选", .98f);
                if (AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(source)) != sourceHash)
                    throw new InvalidOperationException("试修期间源候选已改变，请重开并复核。");
                return AuthorFitVariant.SaveGeometry(source, report, "LinkedShapeClearance", (clone, folder, next) =>
                {
                    next.status = "NeedsReview";
                    var cloneOutfit = clone.transform.Find(report.outfitPath);
                    foreach (var item in solved.Meshes)
                    {
                        string path = mapped[item.Key];
                        var raw = AuthorGarmentFitReportReview.At(cloneOutfit, path);
                        if (!raw || raw.sharedMesh != item.Key.Original)
                            throw new InvalidOperationException("保存时衣片绑定已变化：" + path);
                        var row = next.parts.Single(value => value.path == path);
                        var asset = AssetDatabase.GenerateUniqueAssetPath(folder + "/LinkedShape.asset");
                        item.Value.name = raw.sharedMesh.name;
                        AssetDatabase.CreateAsset(item.Value, asset);
                        raw.sharedMesh = item.Value;
                        row.meshAsset = asset;
                        row.candidateMeshId = AuthorAssets.ObjectId(item.Value);
                        row.summary += " 已试修身体联动形态 " + key + "，请重开查看轮廓和动态。";
                        row.recheckPose = true;
                        row.needsReview = true;
                        row.builtBefore = row.builtAfter = null;
                    }
                }, $"身体联动形态「{key}」试修。{solved.Message}已保留身体、基础衣型和其它形态。请复核原材质与动作。");
            }
            finally { DestroyImmediate(worker); }
        }
    }
}
