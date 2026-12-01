using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        SkinnedMeshRenderer trialBody;
        Renderer trialShoe;
        int trialShape = -1;
        float trialBaseWeight, trialWornWeight;
        bool trialWorn;

        internal static void OpenExistingFootPose(GameObject avatar, SkinnedMeshRenderer body, Renderer shoe,
            SkinnedMeshRenderer[] socks, string shape, float worn)
        {
            if (!avatar || !body || !shoe || !float.IsFinite(worn))
                throw new ArgumentException("请指定完整的角色、身体和鞋面，以及要试穿的权重。");
            var window = GetWindow<AuthorFootwearReview>("原材质鞋型试穿");
            window.Open(avatar, null, "原材质鞋型试穿 · " + avatar.name);
            if (!window.copy) throw new InvalidOperationException(window.error ?? "无法构建角色预览。");
            try
            {
                int Part(Renderer r)
                {
                    if (!r || !r.transform.IsChildOf(avatar.transform))
                        throw new InvalidOperationException("所选部件已离开原角色。");
                    var path = AnimationUtility.CalculateTransformPath(r.transform, avatar.transform);
                    var hits = Enumerable.Range(0,window.parts.Length).Where(i =>
                        window.paths[i] == path && window.parts[i].GetType() == r.GetType()).ToArray();
                    if (hits.Length != 1) throw new InvalidOperationException("构建后无法唯一定位：" + path);
                    return hits[0];
                }
                int skinIndex=Part(body), shoeIndex=Part(shoe);
                var skin = (SkinnedMeshRenderer)window.parts[skinIndex];
                var key = skin.sharedMesh ? skin.sharedMesh.GetBlendShapeIndex(shape) : -1;
                if (key < 0) throw new InvalidOperationException("构建后身体缺少选中的脚型：" + shape);
                if (skinIndex == shoeIndex) throw new InvalidOperationException("请分别选择身体、鞋面。");
                AuthorNativeFootPose.CheckBuiltSideBinding(window.copy.GetComponent<Animator>(),skin,window.parts[shoeIndex],key,worn);
                window.roles[skinIndex] = 1;
                foreach (var sock in socks ?? Array.Empty<SkinnedMeshRenderer>())
                {
                    var index = Part(sock);
                    if (index == shoeIndex || index == skinIndex) throw new InvalidOperationException("袜子与鞋面、身体需要分别选择。");
                    window.roles[index] = 1;
                }
                window.roles[shoeIndex] = 2;
                window.trialBody = skin; window.trialShoe = window.parts[shoeIndex]; window.trialShape = key;
                window.trialBaseWeight = skin.GetBlendShapeWeight(key); window.trialWornWeight = worn;
                window.SetTrialState(false); window.Show();
            }
            catch { window.Clear(); throw; }
        }

        void ForgetTrial()
        {
            trialBody = null; trialShoe = null; trialShape = -1; trialWorn = false;
        }

        internal void SetTrialState(bool worn)
        {
            if (!trialBody || trialShape < 0) return;
            trialWorn = worn;
            trialBody.SetBlendShapeWeight(trialShape,worn && Shown(trialShoe) ? trialWornWeight : trialBaseWeight);
            RefreshFrame();
            Repaint();
        }

        // FX may set its own real default. Sample it with the temporary override removed before restoring the trial.
        void RestoreTrialBeforeFx()
        {
            if (trialBody) trialBody.SetBlendShapeWeight(trialShape,trialBaseWeight);
        }

        void CaptureTrialAfterFx()
        {
            if (!trialBody) return;
            trialBaseWeight = trialBody.GetBlendShapeWeight(trialShape);
            trialBody.SetBlendShapeWeight(trialShape,trialWorn && Shown(trialShoe) ? trialWornWeight : trialBaseWeight);
        }

        void DrawTrialState()
        {
            if (!trialBody) return;
            EditorGUILayout.LabelField(trialBody.sharedMesh.GetBlendShapeName(trialShape) +
                $"  ·  原权重 {trialBaseWeight:0.##}  /  试穿 {trialWornWeight:0.##}");
            if (!Shown(trialShoe)) EditorGUILayout.HelpBox("请在实际菜单中穿上所选鞋子，再比较脚型。", MessageType.Info);
            int state = GUILayout.Toolbar(trialWorn ? 1 : 0, new[] { "原脚型", "试穿脚型" });
            if ((state == 1) != trialWorn) SetTrialState(state == 1);
        }
    }
}
