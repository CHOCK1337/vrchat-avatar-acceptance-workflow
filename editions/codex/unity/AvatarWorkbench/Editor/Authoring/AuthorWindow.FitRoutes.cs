using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    public sealed partial class AuthorWindow
    {
        BuildJob launchOfficialFor;
        bool showFitProfiles;

        void DrawFitRoutes(AuthorTarget target, string validation)
        {
            bool native = target.body && target.body == project.sourceBody;
            EditorGUILayout.LabelField("衣装适配", EditorStyles.boldLabel);
            if (native)
                EditorGUILayout.LabelField("原生衣装 · 复用作者的 MA 和菜单", EditorStyles.wordWrappedLabel);
            else if (target.body)
                EditorGUILayout.LabelField(validation.Length == 0
                    ? target.sourceProfileName + " → Template → " + target.targetProfileName
                    : "跨本体 · 核对两端 Profile，或进入无转换器适配", EditorStyles.wordWrappedLabel);
            if (validation.Length != 0) EditorGUILayout.HelpBox(validation, MessageType.Warning);

            if (target.body && !native)
            {
                if (AuthorBridge.FitterType != null)
                {
                    showFitProfiles = EditorGUILayout.Foldout(showFitProfiles, "来源反向与目标正向 Profile", true);
                    if (showFitProfiles) DrawProfiles(target);
                }
                using (new EditorGUI.DisabledScope(!project.sourceOutfit))
                {
                    if (GUILayout.Button("用同一组素材打开无 MochiFitter 适配")) Act(() => OpenManualFit(target, false));
                }
            }

            using (new EditorGUI.DisabledScope(!project.sourceOutfit || !project.sourceBody))
            {
                if (GUILayout.Button("在来源本体查看原衣穿法"))
                    Act(() => AuthorFootwearReview.OpenFitting(project.sourceBody, project.sourceOutfit, "原衣参考"));
            }
        }

        internal void StartOfficialFit(AuthorTarget target)
        {
            if (!target.body || target.body == project.sourceBody || OfficialFitEntry() == null)
                throw new InvalidOperationException("请先选择不同的来源和目标本体，并安装 MochiFitter。");
            if (!string.IsNullOrEmpty(target.waitingJob))
                throw new InvalidOperationException("请继续当前作业，或停止等待后重新准备转换。");
            if (AuthorService.Validate(project, target).Length != 0) AuthorBridge.MatchProfiles(project, target);
            AuthorBridge.Validate(project, target);
            PrepareUpdate(target);
            launchOfficialFor = job;
        }

        void OpenOfficialWhenReady()
        {
            if (launchOfficialFor == null || launchOfficialFor.progress < 1) return;
            var launch = launchOfficialFor;
            launchOfficialFor = null;
            if (launch == job && launch.project == project && launch.target.id == targetId &&
                launch.state == BuildState.NeedsManualStep && launch.target.waitingJob == launch.id)
                Act(() => OpenOfficialFit(launch.target));
        }

        static MethodInfo OfficialFitEntry() => AuthorBridge.FitterType?.GetMethod("ShowWindow",
            BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);

        void OpenOfficialFit(AuthorTarget target)
        {
            AuthorBridge.Validate(project, target);
            var show = OfficialFitEntry();
            if (show == null) throw new InvalidOperationException("当前 MochiFitter 未提供可打开的官方窗口。");
            AuthorUpdateReview.ObserveOfficial(project, target);
            show.Invoke(null, null);
        }

        internal AuthorGarmentFitWindow OpenManualFit(AuthorTarget target, bool releaseWait)
        {
            if (!target.body || !project.sourceOutfit)
                throw new InvalidOperationException("先选目标本体和源衣装，再进入手动适配。");
            if (releaseWait)
            {
                StopConversionWait(target);
                launchOfficialFor = null;
            }
            return AuthorGarmentFitWindow.OpenWithInputs(project.sourceBody, target.body, project.sourceOutfit);
        }
    }
}
