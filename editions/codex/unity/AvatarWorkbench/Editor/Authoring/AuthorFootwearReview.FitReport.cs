
using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        SkinnedMeshRenderer reportGarment, reportBody;
        Renderer reportOpponent;
        Transform reportOutfit;
        SkinnedMeshRenderer[] reportOwned;
        GameObject reportCandidate;
        Hash128 reportCandidateHash;
        AuthorGarmentFitBuild.FitReport fitReport;
        string reportPoseLabel;
        AuthorSurfaceIntersectionWindow reportInspection;
        AuthorHandPoses reportHands;
        AuthorParentFollow reportHandParents;
        int reportGrip;
        bool ReviewingReport => reportGarment && reportBody;
        static readonly string[] ReportModes = { "完整穿搭", "隐藏身体", "只看衣片", "只看这两层" };
        static readonly string[] LayerModes = { "完整穿搭", "隐藏所选层", "只看衣片", "只看这两层" };
        static readonly string[] ReportViews = { "正面", "斜侧", "反向斜侧", "背面" };

        internal static AuthorFootwearReview OpenFitReport(GameObject candidate, AuthorGarmentFitBuild.FitReport report,
            AuthorGarmentFitBuild.PartReport part, int pose)
            => OpenFitReportWithLayer(candidate, report, part, pose, null);

        internal static AuthorFootwearReview OpenFitReportWithLayer(GameObject candidate, AuthorGarmentFitBuild.FitReport report,
            AuthorGarmentFitBuild.PartReport part, int pose, AuthorGarmentFitBuild.OriginalLayerContact contact)
        {
            if (pose < 0 || pose >= AuthorFitBuiltReview.PoseNames.Length) throw new ArgumentOutOfRangeException(nameof(pose));
            var binding = AuthorGarmentFitReportReview.Resolve(candidate, report, part);
            var window = GetWindow<AuthorFootwearReview>("衣片复核");
            window.Open(candidate, null, candidate.name + " › " + part.path);
            if (!window.copy) throw new InvalidOperationException(window.error ?? "无法建立构建预览。");
            try
            {
                var built = AuthorGarmentFitReportReview.ResolveBuilt(candidate.transform, binding.outfit, binding.body, window.copy.transform);
                built.parts.TryGetValue(binding.garment, out window.reportGarment);
                window.reportBody = built.body;
                if (!window.ReviewingReport)
                    throw new InvalidOperationException("构建改变了衣片或身体的路径。可打开当前构建预览手动指定部件。");

                string menu = "菜单默认";
                if (report.builtMenuVerified)
                {
                    int index = AuthorGarmentFitReportReview.MenuIndex(window.toggleNames ?? Array.Empty<string>(), report.menuLabel);
                    window.SampleToggle(index, 1);
                    if (built.owned.Any(Shown) || !Shown(window.reportBody))
                        throw new InvalidOperationException("当前开关未能收起整件衣装并保持所选身体可见。请手动核对开关。");
                    window.SampleToggle(index, 2);
                    menu = report.menuLabel + " 已开启";
                }
                if (!Shown(window.reportGarment) || !Shown(window.reportBody))
                    throw new InvalidOperationException("记录的菜单状态下有部件不可见。请从构建预览手动选择当前穿搭。");

                var rig = window.copy.GetComponent<Animator>();
                var authored = candidate.GetComponent<Animator>();
                if (!rig || !authored || !rig.isHuman || !authored.isHuman)
                    throw new InvalidOperationException("当前构建缺少报告姿势需要的人形骨架。可在候选中手动复核。");
                AuthorFitBuiltReview.SetPose(rig, authored, pose);
                // Older candidates can still have import-pose bounds. Correct the isolated view copy.
                foreach (var skin in built.owned.Where(Shown))
                    AuthorSkinnedBounds.ExpandPreviewPose(skin);
                AuthorSkinnedBounds.ExpandPreviewPose(window.reportBody);
                window.rest = window.feet.Select(f => f.rotation).ToArray();
                window.reportOutfit = built.outfit;
                window.reportOwned = built.owned;
                window.reportCandidate = candidate;
                window.reportCandidateHash = AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(candidate));
                window.fitReport = report;
                window.reportPart = part;
                window.reportPose = pose;
                window.reportOpponent = contact == null ? window.reportBody :
                    AuthorGarmentFitReportReview.ResolveOriginalLayer(window.copy.transform,
                        VisibleOriginalLayers(window.parts, built.outfit, built.body, built.owned), contact);
                if (window.reportOpponent is SkinnedMeshRenderer original && original != window.reportBody)
                    AuthorSkinnedBounds.ExpandPreviewPose(original);
                window.roles[Array.IndexOf(window.parts, window.reportOpponent)] = 1;
                window.roles[Array.IndexOf(window.parts, window.reportGarment)] = 2;
                var counts = contact?.crossings ?? part.builtAfter;
                var recordedLayer = contact == null ? "身体" : contact.path;
                string measure = counts?.Length == AuthorFitBuiltReview.PoseNames.Length
                    ? $"报告记录与 {recordedLayer} 有 {counts[pose]} 对交面" : "交面以当前候选的测量为准";
                window.reportPoseLabel = $"{AuthorFitBuiltReview.PoseNames[pose]} · {menu} · {measure}";
                window.reportHands = AuthorHandPoses.Capture(rig, window.reportGarment);
                if (window.reportHands != null) window.reportHandParents = new AuthorParentFollow(rig.transform);
                window.FrameMotionSurface(window.reportGarment.bounds);
                window.RefreshFrame();
                window.Show();
                window.OpenReportIntersection();
                return window;
            }
            catch { window.Clear(); throw; }
        }

        void OpenReportIntersection(bool centerOnFirstContact = true)
        {
            if (mode != 0 && mode != 3) { mode = 0; RefreshFrame(); }
            reportInspection = AuthorSurfaceIntersectionWindow.OpenPreview(copy, parts, FocusIntersection);
            reportInspection.ShapeLinks = shapeLinks;
            reportInspection.FrameMotionSurface = FrameMotionSurface;
            reportInspection.ShowContactArea = PreviewContactArea;
            if (!WornShapePreviewActive && reportGrip == 0 && reportOpponent == reportBody && reportCandidate && reportOutfit)
                reportInspection.BindFitCollider(reportCandidate, fitReport, reportOutfit, reportGarment, reportBody, reportCandidateHash);
            if (centerOnFirstContact) reportInspection.BeginFocused(reportGarment, reportOpponent);
            else reportInspection.Begin(reportGarment, -1, reportOpponent, -1);
        }

        void ForgetReport()
        {
            RestoreWornShapePreview(false);
            wornShapeChoice = -1;
            wornShapeVariant = null;
            wornShapeMessage = null;
            StopDrivenNeighbor();
            StopLocalPatch(null);
            StopOriginalLayerScan(null);
            ClearLayerToggle(null);
            ForgetLayerToggleChoices();
            if (reportInspection) reportInspection.ReleasePreview(copy);
            reportInspection = null;
            reportGarment = reportBody = null;
            reportOpponent = null;
            reportOutfit = null;
            reportOwned = null;
            reportCandidate = null;
            fitReport = null;
            reportPart = null;
            reportPoseLabel = null;
            linkedClearanceChoice = 0;
            linkedClearanceMessage = null;
            linkedClearanceCandidate = null;
            reportAxes = null;
            previewAxis = previewStop = 0;
            previewDriveLabel = null;
            reportHands = null;
            reportHandParents = null;
            reportGrip = 0;
        }

        void ChangeReportGrip(int grip)
        {
            RestoreWornShapePreview(false);
            StopDrivenNeighbor();
            StopLocalPatch(null);
            StopOriginalLayerScan(null);
            ClearLayerToggle(null);
            AuthorSurfaceIntersectionWindow.PreviewChanging(copy);
            reportGrip = grip;
            reportHands.Apply(grip);
            reportHandParents.Apply();
            foreach (var skin in reportOwned.Where(Shown))
                AuthorSkinnedBounds.ExpandPreviewPose(skin);
            AuthorSkinnedBounds.ExpandPreviewPose(reportBody);
            RefreshFrame();
            OpenReportIntersection();
        }

        void DrawReportControls()
        {
            EditorGUILayout.LabelField(previewDriveLabel ?? reportPoseLabel, EditorStyles.wordWrappedLabel);
            if (reportHands != null)
            {
                var options = Enumerable.Range(0, AuthorHandPoses.Both + 1).Where(side => (side & reportHands.Sides) == side).ToArray();
                int nextGrip = EditorGUILayout.Popup("手势", Array.IndexOf(options, reportGrip), options.Select(AuthorHandPoses.Label).ToArray());
                if (options[nextGrip] != reportGrip) ChangeReportGrip(options[nextGrip]);
            }
            DrawWornShape();
            if (!WornShapePreviewActive && reportGrip == 0)
            {
                DrawLinkedClearance();
                DrawDrivenNeighbor();
                if (drivenTrial == null) DrawLocalPatch();
            }
            if (!WornShapePreviewActive) DrawOriginalLayers();
            int next = GUILayout.Toolbar(mode, reportOpponent == reportBody ? ReportModes : LayerModes);
            if (next != mode)
            {
                var marker = surfaceMarker;
                mode = next;
                RefreshFrame();
                if (CanCompareGarment) surfaceMarker = marker;
            }
            if (GUILayout.Button("查看整块衣片"))
            {
                if (reportInspection && reportInspection.TryMeasuredBounds(copy, reportGarment, reportOpponent, out var bounds))
                    FrameMotionSurface(bounds);
                else FrameMotionSurface(reportGarment.bounds);
            }
        }
    }
}
