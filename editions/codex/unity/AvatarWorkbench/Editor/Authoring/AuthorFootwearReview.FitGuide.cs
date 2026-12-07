using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        static readonly string[] FitRoles = { "不隔离", "对照层", "衣片" };
        static readonly string[] FitModes = { "完整穿搭", "隐藏对照层", "只看衣片" };
        bool fittingGuide, requestedFitGuide, showFitHints;
        int fittingPose;
        Animator fittingSourceRig;
        (Transform node, Vector3 position, Quaternion rotation, Vector3 scale)[] fittingPoseBasis;
        string fittedMenuCheck;
        bool fittedMenuVerified;

        internal static AuthorFootwearReview OpenFitting(GameObject body, GameObject outfit, string label)
        {
            var window = GetWindow<AuthorFootwearReview>("衣装复核");
            window.Open(body, outfit, label);
            window.EnableFittingGuide(body);
            return window;
        }

        internal static BuildJob RequestFitCandidate(AuthorProject project, AuthorTarget target, AuthorUpdateReport report)
        {
            var pending = RequestCandidate(project, target, report);
            requested.requestedFitGuide = true;
            requested.titleContent = new GUIContent("衣装复核");
            return pending;
        }

        void EnableFittingGuide(GameObject body)
        {
            if (!copy) return;
            titleContent = new GUIContent("衣装复核");
            fittingGuide = true;
            fittingSourceRig = body.GetComponent<Animator>();
            RememberFittingPose();
            var rig = copy.GetComponent<Animator>();
            if (rig && rig.isHuman)
            {
                var head = rig.GetBoneTransform(HumanBodyBones.Head);
                var foot = rig.GetBoneTransform(HumanBodyBones.LeftFoot);
                if (head && foot)
                {
                    var bounds = new Bounds(foot.position, Vector3.zero);
                    bounds.Encapsulate(head.position);
                    FrameMotionSurface(bounds);
                }
            }
            Repaint();
        }

        void ClearFittingGuide()
        {
            fittingGuide = requestedFitGuide = false;
            showFitHints = false;
            fittingPose = 0;
            fittingSourceRig = null;
            fittingPoseBasis = null;
            fittedMenuCheck = null;
        }

        void RememberFittingPose()
        {
            fittingPoseBasis = copy.GetComponentsInChildren<Transform>(true)
                .Select(node => (node, node.localPosition, node.localRotation, node.localScale)).ToArray();
        }

        void RestoreFittingPose()
        {
            foreach (var state in fittingPoseBasis)
            {
                state.node.SetLocalPositionAndRotation(state.position, state.rotation);
                if (!state.node.localScale.Equals(state.scale)) state.node.localScale = state.scale;
            }
            rest = feet.Select(foot => foot.rotation).ToArray();
        }

        internal void SetFittingPose(int pose)
        {
            fittedMenuCheck = null;
            RestoreFittingPose();
            fittingPose = pose;
            ApplyFittingPose();
        }

        void ApplyFittingPose()
        {
            if (fittingPose != 0)
            {
                AuthorFitBuiltReview.SetPose(copy.GetComponent<Animator>(), fittingSourceRig, fittingPose);
                rest = feet.Select(foot => foot.rotation).ToArray();
            }
            RefreshFrame();
        }

        void SampleFittingToggle(int index, int value)
        {
            fittedMenuCheck = null;
            RestoreFittingPose();
            SampleToggle(index, value);
            RememberFittingPose();
            ApplyFittingPose();
        }

        // The author designates the visible body and clothing in the built preview.
        // An authored item can have additional switches, so only report the selected renderers.
        internal (bool passed, int[] visible) CheckFittingMenu(int index, Renderer reference, Renderer[] clothes)
        {
            if (!fittingGuide || !parts.Contains(reference) || clothes.Length == 0 ||
                clothes.Any(renderer => !parts.Contains(renderer) || renderer == reference))
                throw new InvalidOperationException("请选一个对照层和要测试的衣片。");
            mode = 0;
            SampleFittingToggle(index, 2);
            var on = clothes.Select(Shown).ToArray();
            bool passed = on.Any(value => value) && Shown(reference);
            var visible = new List<int> { on.Count(value => value) };
            foreach (int value in new[] { 1, 2, 1, 2 })
            {
                SampleFittingToggle(index, value);
                var shown = clothes.Select(Shown).ToArray();
                visible.Add(shown.Count(state => state));
                passed &= Shown(reference) && (value == 1 ? !shown.Any(state => state) : on.SequenceEqual(shown));
            }
            fittedMenuVerified = passed;
            fittedMenuCheck = (passed ? "对照层保持显示，所选衣片两轮穿脱通过。" :
                "所选衣片或对照层的显示有异常，请核对实际开关和部件。") +
                " 可见衣片 " + string.Join(" → ", visible) + "。";
            return (passed, visible.ToArray());
        }

        void DrawFittingGuide()
        {
            var rig = copy.GetComponent<Animator>();
            if (fittingSourceRig && fittingSourceRig.isHuman && rig && rig.isHuman)
            {
                int nextPose = EditorGUILayout.Popup("对照姿势", fittingPose, AuthorFitBuiltReview.PoseNames);
                if (nextPose != fittingPose) SetFittingPose(nextPose);
            }
            var clothes = parts.Where((renderer, i) => roles[i] == 2).ToArray();
            var reference = parts.Where((renderer, i) => roles[i] == 1).ToArray();
            EditorGUILayout.LabelField("在部件列表标出衣片和身体或内搭。先用实际菜单穿脱，再对照姿势、形态和动骨。",
                EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(clothes.Length == 0))
                    if (GUILayout.Button("聚焦所选衣片"))
                    {
                        var bounds = clothes[0].bounds;
                        foreach (var renderer in clothes.Skip(1)) bounds.Encapsulate(renderer.bounds);
                        FrameMotionSurface(bounds);
                    }
                using (new EditorGUI.DisabledScope(toggles.Length == 0 || clothes.Length == 0 || reference.Length != 1))
                    if (GUILayout.Button("用所选菜单试穿脱两轮"))
                        CheckFittingMenu(selectedToggle, reference[0], clothes);
            }
            if (!string.IsNullOrEmpty(fittedMenuCheck))
                EditorGUILayout.HelpBox(fittedMenuCheck, fittedMenuVerified ? MessageType.Info : MessageType.Warning);
            showFitHints = EditorGUILayout.Foldout(showFitHints, "按出现问题的时机排查", true);
            if (showFitHints)
            {
                EditorGUILayout.LabelField("站姿就穿出。在同一角度分别隐藏身体和内搭，确认露出的是哪一层，再决定改哪片。",
                    EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.LabelField("举臂或屈膝才穿出。先看关节绑定和衣片权重，再比较原衣的袖口或裙边。",
                    EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.LabelField("调形态或摆动才穿出。在下方打开形态和动骨复核。看中间档、端点和最差帧，再重查所有相邻衣层。",
                    EditorStyles.wordWrappedMiniLabel);
            }
        }
    }
}
