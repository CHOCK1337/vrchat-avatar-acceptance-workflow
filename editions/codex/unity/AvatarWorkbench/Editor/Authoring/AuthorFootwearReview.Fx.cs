using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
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
            controller = AnimatorControllerPlayable.Create(graph,fx);
            AnimationPlayableOutput.Create(graph,"FX",animator).SetSourcePlayable(controller);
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
