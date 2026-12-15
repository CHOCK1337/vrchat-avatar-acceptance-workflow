using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed class AuthorGarmentFitWindow : EditorWindow
    {
        [SerializeField] GameObject sourceAvatar, targetAvatar, garment, saved;
        [SerializeField] SkinnedMeshRenderer sourceBody, targetBody;
        [SerializeField] DefaultAsset outputFolder;
        [SerializeField] string message;
        string reportMessage;
        GameObject sourceListOwner, targetListOwner;
        SkinnedMeshRenderer[] sourceParts, targetParts;
        AuthorGarmentFitBuild.FitReport report;
        Vector2 scroll;
        bool details;

        [MenuItem("Tools/Avatar Workbench/作者/跨本体衣装适配（无 MochiFitter）")]
        internal static void ShowWindow() => GetWindow<AuthorGarmentFitWindow>("跨本体衣装适配").Show();

        internal static AuthorGarmentFitWindow OpenWithInputs(GameObject source, GameObject target, GameObject outfit)
        {
            var window = GetWindow<AuthorGarmentFitWindow>("跨本体衣装适配");
            if (window.sourceAvatar != source) window.sourceBody = null;
            if (window.targetAvatar != target) window.targetBody = null;
            if (window.sourceAvatar != source || window.targetAvatar != target || window.garment != outfit)
            {
                window.saved = null;
                window.LoadReport();
            }
            window.sourceAvatar = source;
            window.targetAvatar = target;
            window.garment = outfit;
            window.message = null;
            window.Show();
            return window;
        }

        void OnEnable() => LoadReport();

        void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.HelpBox("选择衣装原本适配的本体和要穿上它的本体。每次生成都会新建可编辑的预览 Prefab 和衣片网格。", MessageType.Info);
            EditorGUI.BeginChangeCheck();
            sourceAvatar = (GameObject)EditorGUILayout.ObjectField("源本体", sourceAvatar, typeof(GameObject), false);
            sourceBody = BodyField("源身体网格", sourceAvatar, ref sourceListOwner, ref sourceParts, sourceBody);
            targetAvatar = (GameObject)EditorGUILayout.ObjectField("目标本体", targetAvatar, typeof(GameObject), false);
            targetBody = BodyField("目标身体网格", targetAvatar, ref targetListOwner, ref targetParts, targetBody);
            garment = (GameObject)EditorGUILayout.ObjectField("源衣装", garment, typeof(GameObject), false);
            outputFolder = (DefaultAsset)EditorGUILayout.ObjectField("输出目录（可选）", outputFolder, typeof(DefaultAsset), false);
            if (EditorGUI.EndChangeCheck()) message = null;
            if (!outputFolder) EditorGUILayout.LabelField("保存到", AuthorGarmentFitBuild.DefaultFolder);
            if (sourceAvatar && targetAvatar && (!sourceBody || !targetBody))
                EditorGUILayout.HelpBox("同时选中两侧身体网格可估计局部围度。仅选目标身体时，仍可检查衣片与该身体的穿插。", MessageType.Info);
            using (new EditorGUI.DisabledScope(!sourceAvatar || !targetAvatar || !garment))
                if (GUILayout.Button("生成适配候选")) Generate(false);
            if (!string.IsNullOrEmpty(message)) EditorGUILayout.HelpBox(message, MessageType.Warning);
            using (new EditorGUI.DisabledScope(!targetAvatar || !garment))
                if (GUILayout.Button("创建手动接手副本")) Generate(true);

            EditorGUILayout.Space();
            EditorGUI.BeginChangeCheck();
            saved = (GameObject)EditorGUILayout.ObjectField("查看已生成的预览", saved, typeof(GameObject), false);
            if (EditorGUI.EndChangeCheck()) LoadReport();
            if (saved)
            {
                if (report == null)
                {
                    EditorGUILayout.HelpBox(reportMessage ?? "这份预览没有可复用的衣片绑定。可直接打开 Prefab 手动定位。", MessageType.Warning);
                    if (GUILayout.Button("手动打开所选 Prefab")) PrefabStageUtility.OpenPrefab(AssetDatabase.GetAssetPath(saved));
                }
                else ShowReport();
            }
            EditorGUILayout.EndScrollView();
        }

        static SkinnedMeshRenderer BodyField(string label, GameObject root, ref GameObject cachedRoot,
            ref SkinnedMeshRenderer[] parts, SkinnedMeshRenderer selected)
        {
            if (parts == null || cachedRoot != root)
            {
                cachedRoot = root;
                parts = root ? root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh).ToArray() :
                    Array.Empty<SkinnedMeshRenderer>();
            }
            var names = new[] { "未指定" }.Concat(parts.Select(r => r ? (r.transform == root.transform ?
                "（根对象）" : AnimationUtility.CalculateTransformPath(r.transform, root.transform)) : "已失效")).ToArray();
            int index = EditorGUILayout.Popup(label, selected ? Array.IndexOf(parts, selected) + 1 : 0, names);
            return index > 0 ? parts[index - 1] : null;
        }

        void Generate(bool manual)
        {
            try
            {
                string folder = outputFolder ? AssetDatabase.GetAssetPath(outputFolder) : AuthorGarmentFitBuild.DefaultFolder;
                if (outputFolder && !AssetDatabase.IsValidFolder(folder)) throw new ArgumentException("请选择 Project 中的输出文件夹。");
                string path = manual ? AuthorGarmentFitBuild.BuildManualCopy(targetAvatar, garment, folder, message) :
                    AuthorGarmentFitBuild.BuildInteractive(sourceAvatar, targetAvatar, garment, folder, sourceBody, targetBody,
                        (step, fraction) => {
                            if (EditorUtility.DisplayCancelableProgressBar("适配 " + garment.name, step, fraction))
                                throw new OperationCanceledException();
                        });
                saved = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                message = null;
                LoadReport();
                details = report != null && report.status != "Preview";
                EditorGUIUtility.PingObject(saved);
            }
            catch (OperationCanceledException) { message = "已取消 " + garment.name + " 的自动适配。可点击“创建手动接手副本”，在目标本体上继续调整。"; }
            catch (Exception error) { message = error.Message; }
            finally { if (!manual) EditorUtility.ClearProgressBar(); }
        }

        void LoadReport() => report = AuthorGarmentFitReportReview.Load(saved, out reportMessage);

        internal AuthorFootwearReview OpenReportPose(int partIndex, int pose)
        {
            LoadReport();
            if (report == null || partIndex < 0 || partIndex >= report.parts.Count)
                throw new InvalidOperationException(reportMessage ?? "该候选缺少对应衣片记录。");
            return AuthorFootwearReview.OpenFitReport(saved, report, report.parts[partIndex], pose);
        }

        internal AuthorFootwearReview OpenReportOriginalLayer(int partIndex, int layerIndex)
        {
            LoadReport();
            if (report == null || partIndex < 0 || partIndex >= report.parts.Count)
                throw new InvalidOperationException(reportMessage ?? "该候选缺少对应衣片记录。");
            var part = report.parts[partIndex];
            var contacts = part.originalLayerContacts;
            if (contacts == null || layerIndex < 0 || layerIndex >= contacts.Length)
                throw new InvalidOperationException("没有这一条原有部件的记录，可打开当前穿搭重新检查。");
            var contact = contacts[layerIndex];
            if (contact?.crossings?.Length != AuthorFitBuiltReview.PoseNames.Length)
                throw new InvalidOperationException("原有部件的姿势记录不完整，可打开当前穿搭重新检查。");
            int pose = Array.IndexOf(contact.crossings, contact.crossings.Max());
            return AuthorFootwearReview.OpenFitReportWithLayer(saved, report, part, pose, contact);
        }

        void ShowReport()
        {
            bool ready = report.status == "Preview";
            string state = report.status == "Manual" ? "手动接手副本。请在目标本体上调整衣装和挂点。" :
                ready ? "候选已生成，可打开预览并核对实际穿着效果。" : "候选已生成，仍有部位需要复核。可直接打开 Prefab 继续调整。";
            EditorGUILayout.HelpBox(state, ready ? MessageType.Info : MessageType.Warning);
            if (GUILayout.Button("打开预览并手动调整")) PrefabStageUtility.OpenPrefab(AssetDatabase.GetAssetPath(saved));
            if (report.status != "Manual" && GUILayout.Button("打开构建后穿搭复核"))
                AuthorFootwearReview.OpenFitting(saved, null, "无 MochiFitter · " + saved.name);
            if (GUILayout.Button("调整闭合鞋头")) AuthorToeCoverageVariantWindow.Open(saved);
            if (!string.IsNullOrWhiteSpace(report.menuLabel)) EditorGUILayout.LabelField("整衣开关",
                report.menuLabel + (report.parts.Any(part => part.recheckPose) ? "（打开当前姿势时复核）" :
                    report.builtMenuVerified ? "（构建后已验证）" : "（待验证）"));
            int touchingOriginals = report.parts.Count(part => part.originalLayerContacts?.Length > 0);
            if (touchingOriginals > 0)
                EditorGUILayout.HelpBox($"{touchingOriginals} 个衣片与当前穿搭中的原有部件有交线。展开逐衣片结果可定位具体部件。", MessageType.Warning);
            int unresolvedSync = report.sourceWearRules?.Count(rule => rule?.bindingStatus == "NeedsReview") ?? 0;
            if (unresolvedSync > 0)
                EditorGUILayout.HelpBox($"{unresolvedSync} 条身体形态联动需要复核。展开装配说明查看衣片、原键和原因。", MessageType.Warning);
            if (!string.IsNullOrEmpty(reportMessage)) EditorGUILayout.HelpBox(reportMessage, MessageType.Warning);
            details = EditorGUILayout.Foldout(details, "查看逐衣片结果和装配说明", true);
            if (!details) return;
            for (int index = 0; index < report.parts.Count; index++)
            {
                var part = report.parts[index];
                EditorGUILayout.LabelField(string.IsNullOrEmpty(part.path) ? "（衣装根节点）" : part.path, EditorStyles.boldLabel);
                EditorGUILayout.LabelField(part.summary, EditorStyles.wordWrappedLabel);
                if (part.handChecks != null && part.handChecks.Length != 0)
                {
                    EditorGUILayout.LabelField($"手部复核 {part.handChecks.Length} 组 · 最多交面 " +
                        $"{part.handChecks.Max(frame => frame.before)} → {part.handChecks.Max(frame => frame.after)}。",
                        EditorStyles.wordWrappedLabel);
                    if (part.handRestoredVertices > 0)
                        EditorGUILayout.LabelField($"已撤回新增交面附近 {part.handRestoredVertices} 个手部顶点的改动。",
                            EditorStyles.wordWrappedLabel);
                    var worstFinger = part.handChecks.Where(check => check.fingers != null)
                        .SelectMany(check => check.fingers.Select(finger => (Check: check, Finger: finger)))
                        .OrderByDescending(row => row.Finger.after).FirstOrDefault();
                    if (worstFinger.Finger != null && worstFinger.Finger.after > 0)
                        EditorGUILayout.LabelField($"单指残留最多的是{worstFinger.Finger.label} · {worstFinger.Check.pose} · " +
                            $"{worstFinger.Check.shape} · {worstFinger.Finger.after} 对。", EditorStyles.wordWrappedLabel);
                }
                if (!AuthorGarmentFitReportReview.CanOpen(report, part)) continue;
                var contacts = part.originalLayerContacts;
                if (contacts != null)
                    for (int layer = 0; layer < contacts.Length; layer++)
                    {
                        var contact = contacts[layer];
                        if (contact?.crossings?.Length != AuthorFitBuiltReview.PoseNames.Length) continue;
                        long most = contact.crossings.Max();
                        string pose = AuthorFitBuiltReview.PoseNames[Array.IndexOf(contact.crossings, most)];
                        EditorGUILayout.LabelField($"与 {contact.path} 有交线 · {pose} 最多 {most} 对", EditorStyles.wordWrappedMiniLabel);
                        if (string.IsNullOrEmpty(contact.meshId))
                            EditorGUILayout.LabelField("构建网格需在预览中手动定位。", EditorStyles.wordWrappedMiniLabel);
                        else if (GUILayout.Button("打开这两层的交线"))
                        {
                            try { OpenReportOriginalLayer(index, layer); }
                            catch (InvalidOperationException ex) { reportMessage = ex.GetBaseException().Message; }
                            GUIUtility.ExitGUI();
                        }
                    }
                using (new EditorGUILayout.HorizontalScope())
                    for (int pose = 0; pose < AuthorFitBuiltReview.PoseNames.Length; pose++)
                        if (GUILayout.Button(AuthorFitBuiltReview.PoseNames[pose] + (AuthorGarmentFitReportReview.HasPoseCounts(part)
                            ? $" · {part.builtAfter[pose]}" : " · 重测")))
                        {
                            try { OpenReportPose(index, pose); }
                            catch (InvalidOperationException ex) { reportMessage = ex.GetBaseException().Message; }
                            GUIUtility.ExitGUI();
                        }
            }
            foreach (var note in report.notes) EditorGUILayout.LabelField(note, EditorStyles.wordWrappedLabel);
        }
    }
}
