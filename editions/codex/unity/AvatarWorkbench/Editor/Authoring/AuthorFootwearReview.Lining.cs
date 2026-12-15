using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        LiningTrial liningTrial;
        string liningMessage;

        bool CanFitLining => ReviewingReport && mode == 0 && reportGrip == 0 && fitReport.builtMenuVerified &&
            !WornShapePreviewActive && localPatch == null && comparison?.nearSkin > 0 &&
            reportOpponent is SkinnedMeshRenderer skin && skin != reportBody && !reportOwned.Contains(skin);

        void BeginLiningFit()
        {
            var viewport = new Rect(Vector2.zero, drawnViewport);
            if (!CanFitLining || !preview.ReadyAt(viewport))
                throw new InvalidOperationException("请在完整穿搭中框选并比较原穿搭层。");
            StopLiningFit();
            var view = new PatchView(viewport, comparison.region, preview, comparison.originalRegion,
                comparison.confirmedPixels, 0);
            liningTrial = new LiningTrial(this, view);
            Repaint();
        }

        void StopLiningFit(string message = null)
        {
            liningTrial?.Dispose();
            liningTrial = null;
            liningMessage = message;
        }

        void UpdateLiningFit()
        {
            if (liningTrial == null || liningTrial.Search.Finished) return;
            try { liningTrial.Search.Advance(); }
            catch (Exception error) { StopLiningFit(error.GetBaseException().Message); }
            Repaint();
        }

        GameObject SaveLiningFit()
        {
            if (liningTrial == null || !liningTrial.Search.Finished || liningTrial.Search.Winner == null)
                throw new InvalidOperationException("请先完成局部内层试修。");
            return liningTrial.Save();
        }

        void DrawLiningFit()
        {
            if (liningTrial == null)
            {
                if (CanFitLining && GUILayout.Button("试修框选的原穿搭层"))
                {
                    try { BeginLiningFit(); }
                    catch (Exception error) { StopLiningFit(error.GetBaseException().Message); }
                }
                if (liningMessage != null) EditorGUILayout.LabelField(liningMessage, EditorStyles.wordWrappedMiniLabel);
                return;
            }
            var search = liningTrial.Search;
            if (!search.Finished)
                EditorGUILayout.LabelField(search.Attempt < search.Total
                    ? $"试算内层局部形态 {search.Attempt}/{search.Total}" : search.MotionProgress);
            else if (search.Winner == null)
                EditorGUILayout.LabelField("当前选区未找到同时通过覆盖、固定姿势和适用动骨检查的方案。关闭试修后可继续编辑原候选。"
                    + (search.MotionFailure == null ? "" : "\n" + search.MotionFailure),
                    EditorStyles.wordWrappedMiniLabel);
            else
            {
                EditorGUILayout.LabelField($"选区内层遮挡 {search.Before} → {search.After} 像素。"
                    + (search.RestoredVertices == 0 ? "" : $"为避开动作交面保留了 {search.RestoredVertices} 个原顶点。")
                    + "另存时用实际菜单核对穿脱恢复。",
                    EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button("另存穿脱联动的内层修形候选"))
                {
                    try { EditorGUIUtility.PingObject(SaveLiningFit()); }
                    catch (Exception error) { StopLiningFit(error.GetBaseException().Message); }
                }
            }
            if (liningTrial != null && GUILayout.Button("关闭内层试修")) StopLiningFit();
        }

        sealed class LiningTrial : IDisposable
        {
            readonly GameObject source;
            readonly Hash128 sourceHash;
            readonly AuthorGarmentFitBuild.FitReport report;
            readonly string liningPath, outfitPath, garmentPath;
            readonly string shapeName;
            readonly Mesh selectedMesh;
            readonly int anchor;
            readonly PatchView view;
            readonly LiningPreview baseline;
            GameObject saved;
            internal AuthorLiningFit Search { get; }

            internal LiningTrial(AuthorFootwearReview owner, PatchView view)
            {
                source = owner.reportCandidate;
                sourceHash = owner.reportCandidateHash;
                report = owner.fitReport;
                anchor = owner.reportPose;
                this.view = view;
                var input = AuthorGarmentFitReportReview.Resolve(source, report, owner.reportPart);
                var described = AuthorGarmentFitReportReview.DescribeOriginalLayer(owner.copy.transform, owner.reportOpponent);
                var options = source.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                    .Where(r => r != input.body && !r.transform.IsChildOf(input.outfit)).Cast<Renderer>().ToArray();
                var raw = (SkinnedMeshRenderer)AuthorGarmentFitReportReview.ResolveOriginalLayer(source.transform, options, described);
                selectedMesh = raw.sharedMesh;
                shapeName = "AWB_OriginalLayerFit";
                for (int i = 2; selectedMesh.GetBlendShapeIndex(shapeName) >= 0; i++) shapeName = "AWB_OriginalLayerFit" + i;
                liningPath = AnimationUtility.CalculateTransformPath(raw.transform, source.transform);
                outfitPath = AnimationUtility.CalculateTransformPath(input.outfit, source.transform);
                garmentPath = AnimationUtility.CalculateTransformPath(input.garment.transform, source.transform);
                EnsureSource();
                baseline = Open(source);
                try
                {
                    baseline.MenuStates(null);
                    baseline.Pose(anchor);
                    var optical = baseline.ReadView();
                    if (!view.ConfirmedPixels.SequenceEqual(optical.ConfirmedPixels))
                        throw new InvalidOperationException("构建后的内层遮挡位置有变化，请回到当前姿势重新框选。");
                    if (baseline.Lining.sharedMesh.GetBlendShapeIndex(shapeName) >= 0)
                        throw new InvalidOperationException("构建后的内层已经占用候选形态名称，请在预览中检查原有形态。");
                    Search = new AuthorLiningFit(baseline.Lining, baseline.Layers, baseline.Rig, baseline.Pose, anchor,
                        optical.ConfirmedWorldPoints(), baseline.Worker.preview.ViewOrigin, optical.Initial,
                        () => baseline.ReadView().Initial, shapeName);
                }
                catch { baseline.Dispose(); throw; }
            }

            void EnsureSource()
            {
                if (!AuthorGarmentFitReportReview.Matches(source, report) ||
                    AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(source)) != sourceHash)
                    throw new InvalidOperationException("原候选或依赖已改变，请重开适配报告。");
            }

            LiningPreview Open(GameObject owner) => new LiningPreview(owner, report, outfitPath, garmentPath, liningPath, view);

            internal GameObject Save()
            {
                if (saved) return saved;
                EnsureSource();
                var beforeMenu = baseline.MenuStates(null);
                saved = AuthorFitVariant.SaveGeometry(source, report, "WornLiningFit", (clone, folder, record) =>
                {
                    var lining = AuthorGarmentFitReportReview.At(clone.transform, liningPath);
                    var garment = AuthorGarmentFitReportReview.At(clone.transform, garmentPath);
                    if (!lining || lining.sharedMesh != selectedMesh || !garment)
                        throw new InvalidOperationException("保存副本中的衣片或原穿搭绑定已改变。");
                    var edited = Instantiate(selectedMesh);
                    try
                    {
                        edited.AddBlendShapeFrame(shapeName, 100f, Search.Winner, null, null);
                        AssetDatabase.CreateAsset(edited, folder + "/Lining.asset");
                        var old = AuthorFitLimbClearance.ShapeWeights(lining);
                        lining.sharedMesh = edited;
                        for (int i = 0; i < old.Length; i++) lining.SetBlendShapeWeight(i, old[i]);
                        string node = GameObjectUtility.GetUniqueNameForSibling(garment.transform, "AW Worn Lining Fit");
                        AuthorWornShape.Attach(garment.transform, lining, clone, node, shapeName, 100f);
                        using (var built = Open(clone))
                        {
                            var afterMenu = built.MenuStates(shapeName);
                            if (!beforeMenu.SequenceEqual(afterMenu) || !baseline.LayerPaths.SequenceEqual(built.LayerPaths))
                                throw new InvalidOperationException("候选改变了其他穿搭状态或形态，请在预览中手动核对。");
                            built.Pose(anchor);
                            if (built.ReadView().Initial >= Search.Before)
                                throw new InvalidOperationException("重新构建后原材质遮挡未改善。");
                            for (int i = 0; i < Search.Baseline.Length; i++)
                            {
                                built.Pose(i);
                                var frame = new AuthorSurfaceIntersection.CountFrame(built.Lining, built.Layers);
                                var counts = AuthorFitLocalPatch.Read(frame.CaptureMoving(), built.Layers.Length);
                                if (!AuthorFitLocalPatch.LayersPreserved(Search.Baseline[i], counts))
                                    throw new InvalidOperationException(AuthorFitBuiltReview.PoseNames[i] + "的内层交面增加。");
                            }
                        }
                        record.status = "NeedsReview";
                    }
                    catch
                    {
                        if (edited && !EditorUtility.IsPersistent(edited)) DestroyImmediate(edited);
                        throw;
                    }
                }, $"穿着时用独立网格形态局部收整 {liningPath}，脱下后恢复。当前选区近处遮挡 {Search.Before} → {Search.After} 像素。"
                    + (Search.RestoredVertices == 0 ? "" : $"按动作交面保留了 {Search.RestoredVertices} 个原顶点。")
                    + (Search.CheckedFrames == 0 ? "" : $"同一组 {Search.CheckedFrames} 个动骨帧已对比试修前后。")
                    + "请复核原材质和动作。");
                return saved;
            }

            public void Dispose()
            {
                Search?.Dispose();
                baseline.Dispose();
            }
        }

        sealed class LiningPreview : IDisposable
        {
            internal readonly AuthorFootwearReview Worker;
            internal readonly SkinnedMeshRenderer Lining;
            internal readonly Animator Rig;
            internal readonly Renderer[] Layers;
            internal readonly string[] LayerPaths;
            readonly SkinnedMeshRenderer body, garment;
            readonly SkinnedMeshRenderer[] owned;
            readonly int toggle;
            readonly Action<int> setPose;
            readonly PatchView view;
            readonly Texture2D buffer;
            readonly Vector2Int size;

            internal LiningPreview(GameObject source, AuthorGarmentFitBuild.FitReport report, string outfitPath,
                string garmentPath, string liningPath, PatchView view)
            {
                this.view = view;
                var rawBody = AuthorGarmentFitReportReview.At(source.transform, report.targetBody);
                var rawGarment = AuthorGarmentFitReportReview.At(source.transform, garmentPath);
                var rawLining = AuthorGarmentFitReportReview.At(source.transform, liningPath);
                var rawOutfit = source.transform.Find(outfitPath);
                if (!rawBody || !rawGarment || !rawLining || !rawOutfit)
                    throw new InvalidOperationException("候选缺少已选衣片、原穿搭层或人形绑定。");
                Worker = CreateInstance<AuthorFootwearReview>();
                try
                {
                    Worker.Open(source, null, "原穿搭局部形态试穿");
                    if (!Worker.copy) throw new InvalidOperationException(Worker.error ?? "无法建立构建预览。");
                    var built = AuthorGarmentFitReportReview.ResolveBuilt(source.transform, rawOutfit, rawBody, Worker.copy.transform);
                    body = built.body;
                    owned = built.owned;
                    if (!built.parts.TryGetValue(rawGarment, out garment) || !garment)
                        throw new InvalidOperationException("构建后无法定位开关对应的衣片。");
                    toggle = AuthorGarmentFitReportReview.MenuIndex(Worker.toggleNames, report.menuLabel);
                    Worker.SampleToggle(toggle, 2);
                    var described = AuthorGarmentFitReportReview.DescribeOriginalLayer(source.transform, rawLining);
                    Lining = (SkinnedMeshRenderer)AuthorGarmentFitReportReview.ResolveOriginalLayer(Worker.copy.transform,
                        VisibleOriginalLayers(Worker.parts, built.outfit, body, owned), described);
                    Rig = Worker.copy.GetComponent<Animator>();
                    var authored = source.GetComponent<Animator>();
                    var parents = new AuthorParentFollow(Worker.copy.transform);
                    if (!Rig || !Rig.isHuman || !authored || !authored.isHuman ||
                        parents.HasUnsampledParentFor(Lining) || !Lining.sharedMesh.isReadable)
                        throw new InvalidOperationException("原穿搭层无法用当前骨架或网格取样。可继续手动调整。");
                    Layers = new Renderer[] { garment, body }.Concat(Worker.parts.Where(r =>
                        r != garment && r != body && r != Lining && Shown(r))).ToArray();
                    LayerPaths = Layers.Select(r => AnimationUtility.CalculateTransformPath(r.transform, Worker.copy.transform)).ToArray();
                    var rest = Worker.copy.GetComponentsInChildren<Transform>(true).Select(t =>
                        (Node: t, Position: t.localPosition, Rotation: t.localRotation, Scale: t.localScale)).ToArray();
                    setPose = index =>
                    {
                        foreach (var t in rest)
                        {
                            t.Node.SetLocalPositionAndRotation(t.Position, t.Rotation);
                            t.Node.localScale = t.Scale;
                        }
                        AuthorFitBuiltReview.SetPose(Rig, authored, index, parents);
                    };
                    view.SetCamera(Worker.preview);
                    Worker.preview.Render(view.Viewport);
                    size = Worker.preview.PixelSize;
                    buffer = new Texture2D(size.x, size.y, TextureFormat.RGB24, false) { hideFlags = HideFlags.HideAndDontSave };
                }
                catch { Dispose(); throw; }
            }

            internal void Pose(int index) => setPose(index);

            internal AuthorFitVisibleSkin ReadView()
            {
                var wearing = Worker.ReadRegion(view.Viewport, view.Region, buffer, size);
                var mask = new Color32[wearing.Length];
                Worker.ReadGarmentVisibility(view.Viewport, view.Region, buffer, size, Lining, garment, wearing, mask, true, out _);
                var restored = Worker.ReadRegion(view.Viewport, view.Region, buffer, size);
                if (CountChanged(wearing, restored) != 0)
                    throw new InvalidOperationException("内层恢复显示后画面仍在变化，请在当前姿势重新取样。");
                return new AuthorFitVisibleSkin(Worker.preview, size, view.Region, Lining, garment, mask, AuthorFitVisibleSkin.DepthLimit(Rig));
            }

            internal string[] MenuStates(string key)
            {
                int shape = key == null ? -1 : AuthorWornShape.ShapeIndex(Lining, key);
                var read = new float[4];
                var states = new string[4];
                for (int step = 0; step < states.Length; step++)
                {
                    bool on = step % 2 != 0;
                    Worker.SampleToggle(toggle, on ? 2 : 1);
                    if (!Shown(Lining) || !Shown(body) || (on ? !Shown(garment) : owned.Any(Shown)))
                        throw new InvalidOperationException("实际菜单未按预期显示原内层和衣装。请检查原穿搭与开关。");
                    if (shape >= 0) read[step] = Lining.GetBlendShapeWeight(shape);
                    var names = Worker.parts.Select((r, i) => Worker.paths[i] + "|" + Shown(r));
                    var weights = Enumerable.Range(0, Lining.sharedMesh.blendShapeCount).Where(i => i != shape)
                        .Select(i => Lining.sharedMesh.GetBlendShapeName(i) + "=" + Lining.GetBlendShapeWeight(i).ToString("R"));
                    states[step] = string.Join("\n", names.Concat(weights));
                }
                if (shape >= 0) AuthorWornShape.VerifyMenuWeights(read, 0f, 100f);
                view.SetCamera(Worker.preview);
                return states;
            }

            public void Dispose()
            {
                if (buffer) DestroyImmediate(buffer);
                if (Worker) DestroyImmediate(Worker);
            }
        }
    }
}
