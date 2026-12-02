using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorFitFxReturn
    {
        internal const string ShapePrefix = "blendShape.";

        internal sealed class Track
        {
            internal EditorCurveBinding Binding;
            internal SkinnedMeshRenderer Renderer;
            internal float Rest;
        }

        internal sealed class Branch
        {
            internal Component Merge;
            internal AnimatorController Controller;
            internal int Layer, RestChild;
            internal string Parameter;
            internal float Rest, Held;
            internal Track[] Tracks;
        }

        internal sealed class Sample
        {
            internal float[] Initial, Held, Returned;
        }

        internal static void Repair(GameObject avatar, GameObject outfit, string folder,
            AuthorGarmentFitBuild.FitReport report, Action<string, float> progress)
        {
            if (!report.builtMenuVerified) return;
            var candidates = FindBranches(outfit).ToArray();
            if (candidates.Length == 0) return;
            progress?.Invoke("核对衣装 FX 形态回位", .99f);
            var before = Probe(avatar, report.menuLabel, candidates);
            var needed = before.Keys.Where(branch =>
            {
                var sample = before[branch];
                return Equal(sample.Initial, branch.Tracks.Select(track => track.Rest).ToArray()) &&
                    !Equal(sample.Initial, sample.Held) && !Equal(sample.Initial, sample.Returned);
            }).ToArray();
            if (needed.Length == 0) return;

            var created = new List<string>();
            bool keep = false;
            try
            {
                foreach (var group in needed.GroupBy(branch => branch.Merge))
                {
                    progress?.Invoke("在衣装副本补齐 FX 回位曲线", .99f);
                    var path = folder + "/Outfit-FX-" + (created.Count + 1).ToString("000") + ".controller";
                    var controller = group.First().Controller;
                    if (!AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(controller), path))
                        throw new IOException("无法为衣装保存独立 FX 控制器。");
                    created.Add(path);
                    var copy = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
                    foreach (var branch in group)
                    {
                        var tree = copy.layers[branch.Layer].stateMachine.defaultState.motion as BlendTree;
                        if (!tree || AssetDatabase.GetAssetPath(tree) != path)
                            throw new InvalidOperationException("复制后混合树仍引用原控制器，无法保存回位修正。");
                        var children = tree.children;
                        var neutral = (AnimationClip)children[branch.RestChild].motion;
                        var clip = WithReturnCurves(neutral, branch.Tracks);
                        clip.name = neutral.name + " - " + branch.Parameter;
                        AssetDatabase.AddObjectToAsset(clip, copy);
                        children[branch.RestChild].motion = clip;
                        tree.children = children;
                        EditorUtility.SetDirty(tree);
                    }
                    EditorUtility.SetDirty(copy);
                    AssetDatabase.SaveAssetIfDirty(copy);
                    SetController(group.Key, copy);
                }

                progress?.Invoke("复核构建后的 FX 开合", .99f);
                var after = Probe(avatar, report.menuLabel, candidates);
                foreach (var branch in before.Keys)
                {
                    if (!after.TryGetValue(branch, out var sample) ||
                        !Equal(sample.Initial, before[branch].Initial) || !Equal(sample.Held, before[branch].Held) ||
                        !(needed.Contains(branch) ? Equal(sample.Initial, sample.Returned)
                            : Equal(sample.Returned, before[branch].Returned)))
                        throw new InvalidOperationException("构建后无法复现原有驱动或回位：" + branch.Parameter);
                }
                foreach (var branch in needed)
                    report.notes.Add($"已修复 FX 回位 {branch.Parameter}。实际开合时 {branch.Tracks.Length} 个形态保留原动作并恢复原权重。");
                keep = true;
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is IOException)
            {
                report.status = "NeedsReview";
                report.notes.Add("衣装 FX 回位需要复核。" + ex.Message);
            }
            finally
            {
                if (!keep)
                {
                    foreach (var branch in needed) SetController(branch.Merge, branch.Controller);
                    foreach (var path in created)
                        if (!AssetDatabase.DeleteAsset(path)) Debug.LogError("无法释放本次 FX 试算资源 " + path);
                }
            }
        }

        static IEnumerable<Branch> FindBranches(GameObject outfit)
        {
            var type = AuthorBridge.Ma("ModularAvatarMergeAnimator");
            if (type == null) yield break;
            foreach (var component in outfit.GetComponentsInChildren(type, true))
            {
                object Read(string member) => WorkbenchGesturePreview.Member(component, member);
                var root = Read("relativePathRoot");
                if (Read("layerType")?.ToString() != "FX" || Read("pathMode")?.ToString() != "Relative" ||
                    !(Read("matchAvatarWriteDefaults") is bool match && match) ||
                    !string.IsNullOrEmpty(WorkbenchGesturePreview.Member(root, "referencePath") as string) ||
                    (WorkbenchGesturePreview.Member(root, "targetObject") as GameObject) ||
                    !(Read("animator") is AnimatorController controller) || !EditorUtility.IsPersistent(controller)) continue;
                var layers = controller.layers;
                for (int layer = 0; layer < layers.Length; layer++)
                {
                    var asset = layers[layer];
                    var machine = asset.stateMachine;
                    var state = machine?.defaultState;
                    if (!state || machine.states.Length != 1 || machine.stateMachines.Length != 0 ||
                        asset.syncedLayerIndex >= 0 || asset.avatarMask || asset.blendingMode != AnimatorLayerBlendingMode.Override ||
                        !state.writeDefaultValues || !(state.motion is BlendTree tree) || tree.blendType != BlendTreeType.Simple1D)
                        continue;
                    var parameter = controller.parameters.SingleOrDefault(p =>
                        p.name == tree.blendParameter && p.type == AnimatorControllerParameterType.Float);
                    if (parameter == null) continue;
                    var children = tree.children;
                    if (children.Any(child => !(child.motion is AnimationClip))) continue;
                    var neutral = Enumerable.Range(0, children.Length)
                        .Where(i => Mathf.Approximately(children[i].threshold, parameter.defaultFloat)).ToArray();
                    if (neutral.Length != 1 || children.Length < 2) continue;
                    var clips = children.Select(child => (AnimationClip)child.motion).ToArray();
                    if (AnimationUtility.GetCurveBindings(clips[neutral[0]]).Length != 0 ||
                        clips.Any(clip => AnimationUtility.GetObjectReferenceCurveBindings(clip).Length != 0)) continue;
                    var bindings = clips.SelectMany(AnimationUtility.GetCurveBindings).Distinct().ToArray();
                    if (bindings.Length == 0 || bindings.Any(binding => !IsShape(binding))) continue;
                    var tracks = bindings.Select(binding => FindTrack(component.transform, binding)).ToArray();
                    if (tracks.Any(track => track == null)) continue;
                    var held = children.OrderByDescending(child => Mathf.Abs(child.threshold - parameter.defaultFloat)).First().threshold;
                    yield return new Branch
                    {
                        Merge = component, Controller = controller, Layer = layer, RestChild = neutral[0],
                        Parameter = parameter.name, Rest = parameter.defaultFloat, Held = held, Tracks = tracks
                    };
                }
            }
        }

        static bool IsShape(EditorCurveBinding binding) =>
            binding.type == typeof(SkinnedMeshRenderer) && binding.propertyName.StartsWith(ShapePrefix, StringComparison.Ordinal);

        static Track FindTrack(Transform root, EditorCurveBinding binding)
        {
            var nodes = AuthorReviewLocations.Find(root, binding.path, out var match);
            if (match != ReviewLocationMatch.Exact) return null;
            var renderers = nodes[0].GetComponents<SkinnedMeshRenderer>();
            if (renderers.Length != 1 || !renderers[0].sharedMesh) return null;
            int index = renderers[0].sharedMesh.GetBlendShapeIndex(binding.propertyName.Substring(ShapePrefix.Length));
            return index < 0 ? null : new Track { Binding = binding, Renderer = renderers[0], Rest = renderers[0].GetBlendShapeWeight(index) };
        }

        static void SetController(Component merge, RuntimeAnimatorController controller)
        {
            using (var data = new SerializedObject(merge))
            {
                data.FindProperty("animator").objectReferenceValue = controller;
                data.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        internal static AnimationClip WithReturnCurves(AnimationClip original, IEnumerable<Track> tracks)
        {
            var clip = Object.Instantiate(original);
            foreach (var track in tracks)
                AnimationUtility.SetEditorCurve(clip, track.Binding, AnimationCurve.Constant(0f, original.length, track.Rest));
            return clip;
        }

        static bool Equal(float[] a, float[] b) =>
            a.Length == b.Length && a.Select((value, i) => Mathf.Abs(value - b[i]) <= .01f).All(match => match);

        static Dictionary<Branch, Sample> Probe(GameObject avatar, string menu, Branch[] branches)
        {
            var view = ScriptableObject.CreateInstance<AuthorFootwearReview>();
            try
            {
                view.Open(avatar, null, "衣装 FX 回位");
                return view.SampleFxReturn(avatar, menu, branches);
            }
            finally { Object.DestroyImmediate(view); }
        }

        internal static IEnumerable<AnimatorState> States(AnimatorStateMachine machine)
        {
            if (!machine) yield break;
            foreach (var item in machine.states) yield return item.state;
            foreach (var child in machine.stateMachines)
                foreach (var state in States(child.stateMachine)) yield return state;
        }

        internal static IEnumerable<EditorCurveBinding> Curves(Motion motion)
        {
            if (motion is AnimationClip clip)
                foreach (var binding in AnimationUtility.GetCurveBindings(clip)) yield return binding;
            else if (motion is BlendTree tree)
                foreach (var child in tree.children)
                    foreach (var binding in Curves(child.motion)) yield return binding;
        }
    }

    internal sealed partial class AuthorFootwearReview
    {
        internal Dictionary<AuthorFitFxReturn.Branch, AuthorFitFxReturn.Sample> SampleFxReturn(GameObject avatar,
            string menu, AuthorFitFxReturn.Branch[] branches)
        {
            var samples = new Dictionary<AuthorFitFxReturn.Branch, AuthorFitFxReturn.Sample>();
            if (!copy || !graph.IsValid() || toggleNames == null || toggleNames.Count(name => name == menu) != 1)
                return samples;
            int index = Array.IndexOf(toggleNames, menu);
            var descriptor = copy.GetComponents<Component>().First(c => c && c.GetType().Name == "VRCAvatarDescriptor");
            var layers = WorkbenchGesturePreview.Member(descriptor, "baseAnimationLayers") as IEnumerable;
            var fx = layers?.Cast<object>().FirstOrDefault(layer => WorkbenchGesturePreview.Member(layer, "type")?.ToString() == "FX");
            if (!(WorkbenchGesturePreview.Member(fx, "animatorController") is AnimatorController controllerAsset))
                return samples;
            var states = controllerAsset.layers.SelectMany(layer => AuthorFitFxReturn.States(layer.stateMachine))
                .Select(state => (state, bindings: new HashSet<EditorCurveBinding>(AuthorFitFxReturn.Curves(state.motion)))).ToArray();

            foreach (var branch in branches)
            {
                if (!parameters.TryGetValue(branch.Parameter, out var param) || param.type != AnimatorControllerParameterType.Float ||
                    !Mathf.Approximately(defaults[branch.Parameter], branch.Rest)) continue;
                var targets = new List<(SkinnedMeshRenderer renderer, int shape)>();
                var keys = new HashSet<EditorCurveBinding>();
                foreach (var track in branch.Tracks)
                {
                    var path = AnimationUtility.CalculateTransformPath(track.Renderer.transform, avatar.transform);
                    var nodes = AuthorReviewLocations.Find(copy.transform, path, out var match);
                    var renderers = match == ReviewLocationMatch.Exact ? nodes[0].GetComponents<SkinnedMeshRenderer>() : Array.Empty<SkinnedMeshRenderer>();
                    if (renderers.Length != 1 || !renderers[0].sharedMesh) break;
                    var shape = track.Binding.propertyName.Substring(AuthorFitFxReturn.ShapePrefix.Length);
                    int key = renderers[0].sharedMesh.GetBlendShapeIndex(shape);
                    if (key < 0) break;
                    targets.Add((renderers[0], key));
                    keys.Add(EditorCurveBinding.FloatCurve(path, typeof(SkinnedMeshRenderer), track.Binding.propertyName));
                }
                if (targets.Count != branch.Tracks.Length) continue;
                var owners = states.Where(state => state.bindings.Overlaps(keys)).ToArray();
                if (owners.Length != 1 || owners[0].state.writeDefaultValues || !keys.IsSubsetOf(owners[0].bindings) ||
                    !(owners[0].state.motion is BlendTree tree) || tree.blendParameter != branch.Parameter) continue;
                SampleToggle(index, 2);
                if (targets.Any(target => !target.renderer.enabled || !target.renderer.gameObject.activeInHierarchy ||
                    target.renderer.forceRenderingOff)) continue;
                float[] Take() => targets.Select(target => target.renderer.GetBlendShapeWeight(target.shape)).ToArray();
                var initial = Take();
                WriteParameter(branch.Parameter, branch.Held);
                for (int i = 0; i < 45; i++) graph.Evaluate(1f / 30f);
                var held = Take();
                WriteParameter(branch.Parameter, branch.Rest);
                for (int i = 0; i < 45; i++) graph.Evaluate(1f / 30f);
                samples.Add(branch, new AuthorFitFxReturn.Sample { Initial = initial, Held = held, Returned = Take() });
            }
            return samples;
        }
    }
}
