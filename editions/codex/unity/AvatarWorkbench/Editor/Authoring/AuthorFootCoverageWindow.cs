using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed class AuthorFootCoverageWindow : EditorWindow
    {
        GameObject body, outfit, saved;
        SkinnedMeshRenderer[] bodyParts = Array.Empty<SkinnedMeshRenderer>(), clothingParts = Array.Empty<SkinnedMeshRenderer>();
        string[] bodyLabels = { "请选择" }, clothingLabels = { "请选择" };
        int bodyIndex, liningIndex;
        float bodyCm, liningCm;
        string message;

        [MenuItem("Tools/Avatar Workbench/作者/制作封闭靴遮挡变体")]
        static void ShowTool() => GetWindow<AuthorFootCoverageWindow>("封闭靴遮挡").Show();

        internal static void Open(GameObject body, GameObject outfit)
        {
            var window = GetWindow<AuthorFootCoverageWindow>("封闭靴遮挡");
            window.SetInputs(body, outfit);
        }

        void SetInputs(GameObject nextBody, GameObject nextOutfit)
        {
            body = nextBody; outfit = nextOutfit; message = null; saved = null;
            bodyParts = Parts(body); clothingParts = Parts(outfit);
            bodyLabels = Labels(body, bodyParts); clothingLabels = Labels(outfit, clothingParts);
            bodyIndex = liningIndex = 0;
            var animator = body ? body.GetComponent<Animator>() : null;
            var ankle = animator && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.LeftFoot) : null;
            bodyCm = liningCm = ankle ? body.transform.InverseTransformPoint(ankle.position).y * 100 : 0;
        }

        static SkinnedMeshRenderer[] Parts(GameObject root) => root
            ? root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh).ToArray()
            : Array.Empty<SkinnedMeshRenderer>();
        static string[] Labels(GameObject root, SkinnedMeshRenderer[] parts) =>
            new[] { "不处理" }.Concat(parts.Select(r => r.transform == root.transform ? "（根对象）" :
                AnimationUtility.CalculateTransformPath(r.transform, root.transform))).ToArray();

        void OnGUI()
        {
            var nextBody = (GameObject)EditorGUILayout.ObjectField("目标本体", body, typeof(GameObject), false);
            var nextOutfit = (GameObject)EditorGUILayout.ObjectField("带工作台开关的衣装", outfit, typeof(GameObject), false);
            if (nextBody != body || nextOutfit != outfit) SetInputs(nextBody, nextOutfit);
            EditorGUILayout.HelpBox("选择封闭靴里需要遮住的网格。高度从本体原点沿本体向上量，穿靴时遮住低于该高度的部分。请留出鞋口和镂空处。", MessageType.Info);
            EditorGUI.BeginChangeCheck();
            bodyIndex = EditorGUILayout.Popup("本体脚所在网格", bodyIndex, bodyLabels);
            using (new EditorGUI.DisabledScope(bodyIndex == 0)) bodyCm = EditorGUILayout.FloatField("本体遮挡高度（厘米）", bodyCm);
            liningIndex = EditorGUILayout.Popup("衣装内层或袜子", liningIndex, clothingLabels);
            using (new EditorGUI.DisabledScope(liningIndex == 0)) liningCm = EditorGUILayout.FloatField("内层遮挡高度（厘米）", liningCm);
            if (EditorGUI.EndChangeCheck()) { saved = null; message = null; }
            using (new EditorGUI.DisabledScope(!body || !outfit || (bodyIndex == 0 && liningIndex == 0)))
            {
                if (GUILayout.Button("试穿并复核鞋尖")) Apply(null);
                if (GUILayout.Button("另存为衣装变体…"))
                {
                    var file = EditorUtility.SaveFilePanelInProject("另存封闭靴遮挡变体", outfit.name + "-BootCoverage", "prefab", "请选择新的衣装变体位置。");
                    if (!string.IsNullOrEmpty(file)) Apply(file);
                }
            }
            if (!string.IsNullOrEmpty(message)) EditorGUILayout.HelpBox(message, MessageType.Warning);
            if (saved)
            {
                EditorGUILayout.ObjectField("已保存变体", saved, typeof(GameObject), false);
                if (GUILayout.Button("复核已保存变体")) AuthorFootwearReview.OpenSaved(body, saved);
            }
        }

        void Apply(string path)
        {
            try
            {
                if ((bodyIndex != 0 && !bodyParts[bodyIndex-1]) || (liningIndex != 0 && !clothingParts[liningIndex-1]))
                {
                    SetInputs(body, outfit);
                    throw new InvalidOperationException("选中的部件已随资产更新。请重新选择需要遮住的部件。");
                }
                saved = AuthorFootCoverage.Build(body, outfit, bodyIndex == 0 ? null : bodyParts[bodyIndex-1], bodyCm/100f,
                    liningIndex == 0 ? null : clothingParts[liningIndex-1], liningCm/100f, path);
                message = null;
                if (saved) EditorGUIUtility.PingObject(saved);
            }
            catch (Exception e) { message = e.GetBaseException().Message; }
        }
    }
}
