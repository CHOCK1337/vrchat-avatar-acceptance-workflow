using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        PlayableGraph graph;
        AnimatorControllerPlayable controller;
        Dictionary<string, AnimatorControllerParameter> parameters;
        Dictionary<string,float> defaults;
        WorkbenchMenuControl[] toggles = Array.Empty<WorkbenchMenuControl>();
        string[] toggleNames;
        int selectedToggle, selectedValue;
        bool showMenu;
        string fxInfo;

        void ConnectFx()
        {
            selectedToggle = selectedValue = 0; showMenu = true;
            var animator = copy.GetComponent<Animator>();
            var descriptor = copy.GetComponents<Component>().FirstOrDefault(c => c && c.GetType().Name == "VRCAvatarDescriptor");
            var layers = WorkbenchGesturePreview.Member(descriptor, "baseAnimationLayers") as IEnumerable;
            var layer = layers?.Cast<object>().FirstOrDefault(l => WorkbenchGesturePreview.Member(l, "type")?.ToString() == "FX");
            var fx = WorkbenchGesturePreview.Member(layer, "animatorController") as RuntimeAnimatorController;
            if (!animator || !fx) { fxInfo = "没有可播放的 FX 控制器，显示构建初始姿势"; return; }
            var privateMaterials = new Dictionary<Material,Material>();
            foreach (var r in parts)
                r.sharedMaterials = r.sharedMaterials.Select(m => {
                    if (!m || owned.Contains(m)) return m;
                    if (!privateMaterials.TryGetValue(m, out var local))
                    {
                        local = new Material(m) { hideFlags = HideFlags.HideAndDontSave };
                        privateMaterials.Add(m,local); owned.Add(local);
                    }
                    return local;
                }).ToArray();
            graph = PlayableGraph.Create("鞋尖复核 FX");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            controller = ConnectFxOutput(graph, animator, fx, WorkbenchGesturePreview.Member(layer, "mask") as AvatarMask, owned);
            parameters = Enumerable.Range(0,controller.GetParameterCount()).Select(i=>controller.GetParameter(i)).ToDictionary(v=>v.name);
            defaults = parameters.Values.ToDictionary(v=>v.name, v=>v.type == AnimatorControllerParameterType.Bool ?
                (v.defaultBool ? 1f : 0f) : v.type == AnimatorControllerParameterType.Int ? v.defaultInt : v.defaultFloat);
            var expressions = WorkbenchGesturePreview.Member(descriptor,"expressionParameters");
            if (WorkbenchGesturePreview.Member(expressions,"parameters") is IEnumerable items)
                foreach (var item in items)
                {
                    var name = WorkbenchGesturePreview.Member(item,"name") as string;
                    if (name != null && defaults.ContainsKey(name)) defaults[name] = Convert.ToSingle(WorkbenchGesturePreview.Member(item,"defaultValue"));
                }
            toggles = WorkbenchGesturePreview.ReadMenu(copy).Where(c=>c.Type=="Toggle" && !string.IsNullOrEmpty(c.Parameter) && parameters.ContainsKey(c.Parameter)).ToArray();
            toggleNames = toggles.Select(c=>string.Join(" › ",c.Route)).ToArray();
            graph.Play(); EvaluateFx();
            fxInfo = "构建后 FX · " + toggles.Length + " 个菜单开关";
        }

        internal static AnimatorControllerPlayable ConnectFxOutput(PlayableGraph graph, Animator animator,
            RuntimeAnimatorController fx, AvatarMask declaredMask, ICollection<UnityEngine.Object> owned)
        {
            var playable = AnimatorControllerPlayable.Create(graph, fx);
            var output = AnimationPlayableOutput.Create(graph, "FX", animator);
            if (!animator.isHuman)
            {
                output.SetSourcePlayable(playable);
                return playable;
            }

            // An FX-only Humanoid stream has no base body pose. Unity can move the hips
            // to the origin when evaluating even a controller made entirely of object effects.
            var pose = new HumanPose();
            using (var handler = new HumanPoseHandler(animator.avatar, animator.transform))
                handler.GetHumanPose(ref pose);
            var clip = new AnimationClip { name = "Workbench authored pose", hideFlags = HideFlags.HideAndDontSave };
            owned.Add(clip);
            void Constant(string property, float value) =>
                clip.SetCurve("", typeof(Animator), property, AnimationCurve.Constant(0, 1, value));
            Constant("RootT.x", pose.bodyPosition.x);
            Constant("RootT.y", pose.bodyPosition.y);
            Constant("RootT.z", pose.bodyPosition.z);
            Constant("RootQ.x", pose.bodyRotation.x);
            Constant("RootQ.y", pose.bodyRotation.y);
            Constant("RootQ.z", pose.bodyRotation.z);
            Constant("RootQ.w", pose.bodyRotation.w);
            for (int i = 0; i < pose.muscles.Length; i++)
                Constant(HumanTrait.MuscleName[i], pose.muscles[i]);
            var clipSettings = AnimationUtility.GetAnimationClipSettings(clip);
            clipSettings.keepOriginalPositionXZ = true;
            clipSettings.keepOriginalPositionY = true;
            clipSettings.keepOriginalOrientation = true;
            AnimationUtility.SetAnimationClipSettings(clip, clipSettings);

            var asset = (fx is AnimatorOverrideController overrides ? overrides.runtimeAnimatorController : fx) as AnimatorController;
            var mask = asset?.layers.FirstOrDefault()?.avatarMask;
            if (!mask) mask = declaredMask;
            if (!mask)
            {
                // Keep the preview's object transform curves available without replacing the base muscles.
                mask = new AvatarMask { hideFlags = HideFlags.HideAndDontSave };
                owned.Add(mask);
                for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++)
                    mask.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i, false);
                mask.AddTransformPath(animator.transform, true);
            }

            var baseline = AnimationClipPlayable.Create(graph, clip);
            baseline.SetApplyFootIK(false);
            baseline.SetApplyPlayableIK(false);
            var layers = AnimationLayerMixerPlayable.Create(graph, 2);
            graph.Connect(baseline, 0, layers, 0);
            layers.SetInputWeight(0, 1f);
            graph.Connect(playable, 0, layers, 1);
            layers.SetInputWeight(1, 1f);
            layers.SetLayerMaskFromAvatarMask(1, mask);
            output.SetSourcePlayable(layers);
            return playable;
        }

        void WriteParameter(string name,float value)
        {
            if (!parameters.TryGetValue(name,out var parameter)) return;
            switch (parameter.type)
            {
                case AnimatorControllerParameterType.Bool: controller.SetBool(name,value>.5f); break;
                case AnimatorControllerParameterType.Int: controller.SetInteger(name,Mathf.RoundToInt(value)); break;
                case AnimatorControllerParameterType.Float: controller.SetFloat(name,value); break;
            }
        }

        void EvaluateFx()
        {
            foreach (var item in defaults) WriteParameter(item.Key,item.Value);
            WriteParameter("IsLocal",1); WriteParameter("Grounded",1); WriteParameter("Upright",1); WriteParameter("TrackingType",6); WriteParameter("VRMode",1);
            if (selectedValue != 0)
            {
                var c = toggles[selectedToggle];
                foreach (var parent in c.Parents) WriteParameter(parent.Key,parent.Value);
                WriteParameter(c.Parameter,selectedValue==2 ? c.Value : Mathf.Approximately(c.Value,0f) ? 1f : 0f);
            }
            for (int i=0;i<45;i++) graph.Evaluate(1f/30f);
        }

        internal void SampleToggle(int index,int value)
        {
            if (!graph.IsValid() || index<0 || index>=toggles.Length || value<0 || value>2) throw new ArgumentOutOfRangeException(nameof(index));
            RestoreWornShapePreview(false);
            AuthorSurfaceIntersectionWindow.PreviewChanging(copy);
            for (int i=0;i<parts.Length;i++) parts[i].enabled = enabledAtBuild[i];
            for (int i=0;i<feet.Length;i++) feet[i].rotation = rest[i];
            selectedToggle=index; selectedValue=value;
            RestoreTrialBeforeFx();
            EvaluateFx();
            CaptureTrialAfterFx();
            enabledAtBuild=parts.Select(r=>r.enabled).ToArray();
            rest=feet.Select(f=>f.rotation).ToArray();
            RefreshFrame();
        }
    }
}
