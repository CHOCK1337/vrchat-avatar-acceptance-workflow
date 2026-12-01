using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        AuthorGarmentFitBuild.PartReport reportPart;
        int reportPose;
        LocalPatchTrial localPatch;
        string localPatchMessage;

        void BeginLocalPatch()
        {
            if (!ReviewingReport || reportOpponent != reportBody || !fitReport.builtMenuVerified)
                throw new InvalidOperationException("请从验过穿脱的报告打开衣片与身体的复核。");
            StopLocalPatch(null);
            AuthorSurfaceIntersectionWindow.PreviewChanging(copy);
            localPatch = new LocalPatchTrial(reportCandidate, reportCandidateHash, fitReport, reportPart, reportPose);
            Repaint();
        }

        void UpdateLocalPatch()
        {
            if (localPatch == null || localPatch.Ready) return;
            try { localPatch.Advance(); }
            catch (Exception failure) { StopLocalPatch(failure.GetBaseException().Message); }
            Repaint();
        }

        void StopLocalPatch(string message)
        {
            localPatch?.Dispose();
            localPatch = null;
            localPatchMessage = message;
        }

        GameObject SaveLocalPatch()
        {
            if (localPatch?.Ready != true) throw new InvalidOperationException("请先完成局部修形试测。");
            return localPatch.Save();
        }

        void DrawLocalPatch()
        {
            if (localPatch == null)
            {
                if (reportOpponent == reportBody && fitReport.builtMenuVerified && reportPart.builtAfter[reportPose] > 0 &&
                    GUILayout.Button("试算这处穿模的局部修形"))
                {
                    try { BeginLocalPatch(); }
                    catch (InvalidOperationException e) { StopLocalPatch(e.Message); }
                }
                if (!string.IsNullOrEmpty(localPatchMessage))
                    EditorGUILayout.LabelField(localPatchMessage, EditorStyles.wordWrappedMiniLabel);
                return;
            }
            EditorGUILayout.LabelField(localPatch.Status, EditorStyles.wordWrappedLabel);
            if (localPatch.Ready)
            {
                try
                {
                    if (GUILayout.Button(localPatch.Saved ? "定位已另存的修形候选" : "另存局部修形候选"))
                        EditorGUIUtility.PingObject(SaveLocalPatch());
                }
                catch (Exception e) { StopLocalPatch(e.GetBaseException().Message); }
            }
            else if (GUILayout.Button("取消局部修形试算"))
                StopLocalPatch("已取消修形试算。当前穿搭保持原样。");
        }

        sealed class LocalPatchTrial : IDisposable
        {
            readonly GameObject source;
            readonly Hash128 hash;
            readonly AuthorGarmentFitBuild.FitReport report;
            readonly string garmentPath, partPath;
            readonly AuthorFootwearReview worker;
            readonly SkinnedMeshRenderer cloth;
            readonly Renderer[] layers;
            readonly float[] weights;
            readonly Mesh original;
            readonly Action<int> pose;
            readonly AuthorFitLocalPatch search;
            readonly int[] motionPoses;
            Mesh patched;
            Bounds bounds;
            AuthorSurfaceMotion replay;
            int motionIndex, motionFrame;
            internal bool Ready { get; private set; }
            internal GameObject Saved { get; private set; }
            internal long[] Before => search.Before.Select(row => row[0]).ToArray();
            internal long[] After => search.After?.Select(row => row[0]).ToArray();
            internal int ComparedFrames { get; private set; }
            internal string Status => Ready
                ? $"身体交面 {string.Join(" / ", Before)} → {string.Join(" / ", After)}。可另存后检查原材质覆盖。{(ComparedFrames > 0 ? $" 已复核 {ComparedFrames} 帧动骨。" : "")}"
                : search.Attempt < search.Total
                    ? $"正在试算局部修形 {search.Attempt} / {search.Total}"
                    : $"正在复测同一组动骨姿势 · {ComparedFrames} / {motionPoses.Length * AuthorSurfaceMotion.FrameCount} 帧";

            internal LocalPatchTrial(GameObject candidate, Hash128 expected, AuthorGarmentFitBuild.FitReport report,
                AuthorGarmentFitBuild.PartReport part, int anchor)
            {
                source = candidate;
                hash = expected;
                this.report = report;
                partPath = part.path;
                EnsureSource();
                var binding = AuthorGarmentFitReportReview.Resolve(source, report, part);
                garmentPath = AnimationUtility.CalculateTransformPath(binding.garment.transform, source.transform);
                worker = CreateInstance<AuthorFootwearReview>();
                try
                {
                    worker.Open(candidate, null, "局部修形试算");
                    if (!worker.copy) throw new InvalidOperationException(worker.error ?? "无法建立试修副本。");
                    var body = AuthorGarmentFitReportReview.At(worker.copy.transform, report.targetBody);
                    cloth = AuthorGarmentFitReportReview.At(worker.copy.transform, garmentPath);
                    if (!cloth || !body || !AuthorMeshFold.SameGeometry(AuthorMeshFold.Capture(binding.garment.sharedMesh), cloth.sharedMesh))
                        throw new InvalidOperationException("构建改变了衣片网格，无法把试修结果唯一对应回候选。");

                    int switchIndex = AuthorGarmentFitReportReview.MenuIndex(worker.toggleNames ?? Array.Empty<string>(), report.menuLabel);
                    worker.SampleToggle(switchIndex, 2);
                    if (!Shown(cloth) || !Shown(body)) throw new InvalidOperationException("当前穿衣菜单未显示所选衣片和身体。");
                    layers = new[] { (Renderer)body }.Concat(worker.parts.Where(r => r != cloth && r != body && Shown(r))).ToArray();
                    var builtRig = worker.copy.GetComponent<Animator>();
                    var authored = source.GetComponent<Animator>();
                    if (!builtRig || !authored || !builtRig.isHuman || !authored.isHuman)
                        throw new InvalidOperationException("试修需要原报告中的人形骨架。");

                    var rest = worker.copy.GetComponentsInChildren<Transform>(true).Select(t =>
                        (Bone: t, Position: t.localPosition, Rotation: t.localRotation)).ToArray();
                    var parents = new AuthorParentFollow(worker.copy.transform);
                    if (parents.HasUnsampledParentFor(body) || parents.HasUnsampledParentFor(cloth))
                        throw new InvalidOperationException("衣片或身体有暂时无法求解的父约束，请先核对绑定。");
                    pose = index =>
                    {
                        foreach (var joint in rest) joint.Bone.SetLocalPositionAndRotation(joint.Position, joint.Rotation);
                        AuthorFitBuiltReview.SetPose(builtRig, authored, index, parents);
                    };

                    original = cloth.sharedMesh;
                    weights = AuthorFitLimbClearance.ShapeWeights(cloth);
                    bounds = cloth.localBounds;
                    var physics = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
                    bool moving = physics != null && worker.copy.GetComponentsInChildren(physics).OfType<Behaviour>().Any(p => p.isActiveAndEnabled);
                    motionPoses = moving ? new[] { 1, anchor }.Distinct().ToArray() : Array.Empty<int>();
                    search = new AuthorFitLocalPatch(builtRig, cloth, layers, anchor, pose);
                }
                catch
                {
                    DestroyImmediate(worker);
                    throw;
                }
            }

            void EnsureSource()
            {
                if (!AuthorGarmentFitReportReview.Matches(source, report) ||
                    AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(source)) != hash)
                    throw new InvalidOperationException("候选或依赖已经改变，请从最新报告开始试测。");
            }

            void WithPatch(Action work)
            {
                cloth.sharedMesh = patched;
                AuthorFitLimbClearance.RestoreWeights(cloth, weights);
                try { work(); }
                finally
                {
                    cloth.sharedMesh = original;
                    AuthorFitLimbClearance.RestoreWeights(cloth, weights);
                }
            }

            internal void Advance()
            {
                if (search.Attempt < search.Total)
                {
                    search.Tick(5);
                    return;
                }
                if (!patched)
                {
                    if (search.Winner == null)
                        throw new InvalidOperationException("本次试算未找到各姿势与相邻衣层都通过的方案。原候选可继续编辑。");
                    patched = search.MakeMesh(original);
                    WithPatch(() =>
                    {
                        for (int i = 0; i < Before.Length; i++)
                        {
                            pose(i);
                            bounds.Encapsulate(AuthorSkinnedBounds.MeasurePose(cloth));
                        }
                    });
                }
                if (motionIndex == motionPoses.Length) { Ready = true; return; }
                if (replay == null)
                {
                    pose(motionPoses[motionIndex]);
                    replay = new AuthorSurfaceMotion(worker.copy, cloth, -1, layers[0], -1, null);
                }
                if (!replay.Complete) { replay.Tick(); return; }

                if (!replay.Show(motionFrame))
                    throw new InvalidOperationException("无法重放原动作，试修结果保留为未验证。");
                try
                {
                    var frame = new AuthorSurfaceIntersection.CountFrame(cloth, layers);
                    var baseline = AuthorFitLocalPatch.Read(frame.CaptureMoving(), layers.Length);
                    WithPatch(() =>
                    {
                        var comparison = AuthorFitLocalPatch.Read(frame.CaptureMoving(), layers.Length);
                        if (!AuthorFitLocalPatch.LayersPreserved(baseline, comparison))
                            throw new InvalidOperationException($"试修在第 {motionFrame + 1} 帧增加了穿插。原候选可继续编辑。");
                        bounds.Encapsulate(AuthorSkinnedBounds.MeasurePose(cloth));
                    });
                }
                // Leave the private preview at rest before returning control to the native constraints.
                finally { replay.RestoreReplay(); }
                ComparedFrames++;
                if (++motionFrame == AuthorSurfaceMotion.FrameCount)
                {
                    replay.Dispose(); replay = null;
                    motionFrame = 0; motionIndex++;
                }
            }

            internal GameObject Save()
            {
                EnsureSource();
                if (Saved) return Saved;
                string note = $"局部修形 · {partPath} · 身体交面 {string.Join(" / ", Before)} → {string.Join(" / ", After)}。" +
                    (ComparedFrames > 0 ? $"另测 {ComparedFrames} 帧，其他衣层均未增加交面。" : "当前穿搭无启用的动骨。") + "请核对原材质覆盖。";
                return Saved = AuthorFitVariant.SaveGeometry(source, report, "LocalPatchTrial", (clone, folder, next) =>
                {
                    var target = AuthorGarmentFitReportReview.At(clone.transform, garmentPath);
                    if (!target) throw new InvalidOperationException("另存时无法定位原衣片。");
                    var mesh = search.MakeMesh(target.sharedMesh);
                    var meshPath = folder + "/LocalPatch.asset";
                    try { AssetDatabase.CreateAsset(mesh, meshPath); }
                    catch { DestroyImmediate(mesh); throw; }
                    var shape = AuthorFitLimbClearance.ShapeWeights(target);
                    target.sharedMesh = mesh;
                    AuthorFitLimbClearance.RestoreWeights(target, shape);
                    target.localBounds = bounds;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(target);

                    var record = next.parts.Single(p => p.path == partPath);
                    record.meshAsset = meshPath;
                    record.candidateMeshId = AuthorAssets.ObjectId(mesh);
                    record.builtBefore = Before;
                    record.builtAfter = After;
                    record.builtCorrection = true;
                    record.summary += " " + note;
                    next.status = "NeedsReview";
                }, note);
            }

            public void Dispose()
            {
                replay?.Dispose();
                search.Dispose();
                if (patched) DestroyImmediate(patched);
                if (worker) DestroyImmediate(worker);
            }
        }
    }
}
