using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        DrivenNeighborTrial drivenTrial;
        string drivenMessage;
        int drivenNeighbor;
        bool showDrivenTool;
        DrivenNeighborTrial.Axis[] reportAxes;
        int previewAxis, previewStop;
        string previewDriveLabel;

        void StartDrivenNeighbor(AuthorGarmentFitBuild.PartReport neighbor)
        {
            StopDrivenNeighbor();
            StopLocalPatch(null);
            StopOriginalLayerScan(null);
            ClearLayerToggle(null);
            drivenTrial = new DrivenNeighborTrial(reportCandidate, reportCandidateHash, fitReport, reportPart, neighbor);
            Repaint();
        }

        void UpdateDrivenNeighbor()
        {
            if (drivenTrial == null || drivenTrial.Finished) return;
            try { drivenTrial.Advance(); }
            catch (Exception ex)
            {
                StopDrivenNeighbor();
                drivenMessage = ex.GetBaseException().Message;
            }
            Repaint();
        }

        void StopDrivenNeighbor()
        {
            drivenTrial?.Dispose();
            drivenTrial = null;
            drivenMessage = null;
        }

        internal static float[] DrivenShapeStops(IEnumerable<float> thresholds, float initial)
        {
            var states = thresholds.Append(initial).Distinct().OrderBy(value => value).ToArray();
            return states.Concat(states.Zip(states.Skip(1), (a, b) => (a + b) * .5f))
                .Distinct().OrderBy(value => value).ToArray();
        }

        internal static float[] DrivenTimeThresholds(AnimationClip clip, string path)
        {
            if (!clip || clip.length <= 0) return Array.Empty<float>();
            var bindings = AnimationUtility.GetCurveBindings(clip);
            if (!bindings.Any(binding => ShapeBinding(binding, path))) return Array.Empty<float>();
            return bindings.Where(binding => ShapeBinding(binding, path) ||
                binding.type == typeof(GameObject) && binding.propertyName == "m_IsActive" ||
                typeof(Behaviour).IsAssignableFrom(binding.type) && binding.propertyName == "m_Enabled")
                .SelectMany(binding => AnimationUtility.GetEditorCurve(clip, binding).keys)
                .Select(key => Mathf.Clamp01(key.time / clip.length)).Append(0f).Append(1f).Distinct().ToArray();
        }

        static bool ShapeBinding(EditorCurveBinding binding, string path) => binding.path == path &&
            binding.type == typeof(SkinnedMeshRenderer) &&
            binding.propertyName.StartsWith(AuthorFitFxReturn.ShapePrefix, StringComparison.Ordinal);

        void DrawDrivenNeighbor()
        {
            if (!fitReport.builtMenuVerified) return;
            var choices = fitReport.parts.Where(part => part != reportPart && AuthorGarmentFitReportReview.CanOpen(fitReport, part)).ToArray();
            showDrivenTool = EditorGUILayout.Foldout(showDrivenTool, "驱动档位与邻层穿插", true);
            if (!showDrivenTool) return;
            if (drivenTrial == null) DrawDrivePreview();
            if (choices.Length == 0) return;
            if (drivenTrial == null)
            {
                drivenNeighbor = EditorGUILayout.Popup("上端固定的邻层", Mathf.Clamp(drivenNeighbor, 0, choices.Length - 1),
                    choices.Select(part => part.path).ToArray());
                if (GUILayout.Button("复核档位并试修邻层"))
                {
                    try { StartDrivenNeighbor(choices[drivenNeighbor]); }
                    catch (Exception ex) { drivenMessage = ex.GetBaseException().Message; }
                }
            }
            else
            {
                EditorGUILayout.LabelField(drivenTrial.Status, EditorStyles.wordWrappedLabel);
                if (drivenTrial.Ready && GUILayout.Button(drivenTrial.Saved ? "定位已另存的邻层候选" : "另存邻层修形候选"))
                {
                    try { EditorGUIUtility.PingObject(drivenTrial.Save()); }
                    catch (Exception ex) { drivenMessage = ex.GetBaseException().Message; }
                }
                if (GUILayout.Button(drivenTrial.Finished ? "结束本次邻层试算" : "取消邻层试算")) StopDrivenNeighbor();
            }
            if (!string.IsNullOrEmpty(drivenMessage))
                EditorGUILayout.LabelField(drivenMessage, EditorStyles.wordWrappedMiniLabel);
        }

        void DrawDrivePreview()
        {
            reportAxes ??= DrivenNeighborTrial.FindAxes(this, reportGarment);
            if (reportAxes.Length == 0) return;
            int next = EditorGUILayout.Popup("FX 参数", previewAxis, reportAxes.Select(axis => axis.Name).ToArray());
            if (next != previewAxis)
            {
                previewAxis = next;
                previewStop = 0;
            }
            var selected = reportAxes[previewAxis];
            previewStop = EditorGUILayout.Popup("档位", previewStop,
                selected.Stops.Select(value => value.ToString("g4")).ToArray());
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("预览实际档位"))
                    SampleReportDrive(selected.Name, selected.Stops[previewStop]);
                if (GUILayout.Button("恢复默认档位"))
                    SampleReportDrive(null, 0f);
            }
        }

        internal void SampleReportDrive(string parameter, float value)
        {
            int menu = AuthorGarmentFitReportReview.MenuIndex(toggleNames ?? Array.Empty<string>(), fitReport.menuLabel);
            StopDrivenNeighbor();
            StopLocalPatch(null);
            StopOriginalLayerScan(null);
            ClearLayerToggle(null);
            SampleToggle(menu, 2);
            if (parameter != null)
            {
                WriteParameter(parameter, value);
                for (int frame = 0; frame < 45; frame++) graph.Evaluate(1f / 30f);
            }
            var rig = copy.GetComponent<Animator>();
            AuthorFitBuiltReview.SetPose(rig, reportCandidate.GetComponent<Animator>(), reportPose);
            foreach (var skin in reportOwned.Where(Shown)) AuthorSkinnedBounds.ExpandPreviewPose(skin);
            AuthorSkinnedBounds.ExpandPreviewPose(reportBody);
            rest = feet.Select(foot => foot.rotation).ToArray();
            previewDriveLabel = parameter == null ? null : $"{AuthorFitBuiltReview.PoseNames[reportPose]} · 实际 FX 参数 {parameter} {value:g4}";
            RefreshFrame();
            OpenReportIntersection();
        }

        sealed class DrivenNeighborTrial : IDisposable
        {
            internal sealed class Axis
            {
                internal string Name;
                internal float Default;
                internal float[] Stops;
            }

            sealed class State
            {
                internal float[] Input, Weights;
                internal long[] Before;
                internal long Peak => Before.Max();
            }

            sealed class MotionSample
            {
                internal State State;
                internal int Pose;
                internal AuthorSurfaceMotion Replay;
            }

            sealed class Proposal
            {
                internal Vector3[] Points;
                internal long Score, MotionPeak, MotionTotal;
                internal MotionSample WorstMotion;
                internal int WorstFrame;
            }

            readonly GameObject source;
            readonly Hash128 hash;
            readonly AuthorGarmentFitBuild.FitReport report;
            readonly AuthorGarmentFitBuild.PartReport neighbor;
            readonly AuthorFootwearReview worker;
            readonly SkinnedMeshRenderer driver, moving;
            readonly Renderer[] fixedLayers;
            readonly Mesh original, mesh;
            readonly AuthorMeshFold.Snapshot basis;
            readonly float[] movingWeights;
            readonly Axis[] axes;
            readonly Action<int> pose;
            readonly Func<bool> unchangedOthers;
            readonly IEnumerator job;
            readonly List<State> states = new List<State>();
            readonly string[] poses = AuthorFitBuiltReview.PoseNames;
            int checkedFrames, stateCount;
            long beforePeak, afterPeak, motionBeforePeak, motionAfterPeak, motionBeforeTotal;
            string worstLabel, motionLocation;
            internal bool Finished { get; private set; }
            internal bool Ready { get; private set; }
            internal string Status { get; private set; }
            internal GameObject Saved { get; private set; }

            internal DrivenNeighborTrial(GameObject source, Hash128 hash, AuthorGarmentFitBuild.FitReport report,
                AuthorGarmentFitBuild.PartReport drivenPart, AuthorGarmentFitBuild.PartReport neighbor)
            {
                this.source = source;
                this.hash = hash;
                this.report = report;
                this.neighbor = neighbor;
                worker = CreateInstance<AuthorFootwearReview>();
                try
                {
                    CheckSource();
                    var selected = AuthorGarmentFitReportReview.Resolve(source, report, drivenPart);
                    var nearby = AuthorGarmentFitReportReview.Resolve(source, report, neighbor);
                    worker.Open(source, null, "驱动邻层试算");
                    if (!worker.copy) throw new InvalidOperationException(worker.error);
                    int menu = AuthorGarmentFitReportReview.MenuIndex(worker.toggleNames ?? Array.Empty<string>(), report.menuLabel);
                    worker.SampleToggle(menu, 2);
                    var built = AuthorGarmentFitReportReview.ResolveBuilt(source.transform, selected.outfit, selected.body, worker.copy.transform);
                    if (!built.parts.TryGetValue(selected.garment, out driver) || !built.parts.TryGetValue(nearby.garment, out moving) ||
                        !Shown(driver) || !Shown(moving) || !Shown(built.body))
                        throw new InvalidOperationException("当前穿衣状态下无法唯一对应驱动衣片、邻层或身体。");
                    original = moving.sharedMesh;
                    basis = AuthorMeshFold.Capture(original);
                    if (!AuthorMeshFold.SameGeometry(AuthorMeshFold.Capture(nearby.garment.sharedMesh), original) ||
                        !AuthorFitLimbClearance.SameShapeFrames(nearby.garment.sharedMesh, original))
                        throw new InvalidOperationException("构建改变了邻层网格，无法把试修安全接回原候选。");
                    movingWeights = AuthorFitLimbClearance.ShapeWeights(moving);
                    fixedLayers = new Renderer[] { built.body }.Concat(built.owned.Where(r => r != driver && r != moving && Shown(r))).ToArray();
                    axes = FindAxes(worker, driver);
                    if (axes.Length == 0 || axes.Length > 2)
                        throw new InvalidOperationException("此入口可对照一到两个一维 FX 形态驱动。可从动态复核逐个检查其他形态。");
                    var rig = worker.copy.GetComponent<Animator>();
                    var authored = source.GetComponent<Animator>();
                    var parents = new AuthorParentFollow(rig.transform);
                    var rest = worker.copy.GetComponentsInChildren<Transform>(true)
                        .Select(t => (node: t, position: t.localPosition, rotation: t.localRotation, scale: t.localScale)).ToArray();
                    var others = worker.parts.Where(r => r != driver)
                        .Select(r => (renderer: r, shown: Shown(r), weights: r is SkinnedMeshRenderer sk && sk.sharedMesh
                            ? AuthorFitLimbClearance.ShapeWeights(sk) : null)).ToArray();
                    pose = index =>
                    {
                        foreach (var t in rest) t.node.SetLocalPositionAndRotation(t.position, t.rotation);
                        AuthorFitBuiltReview.SetPose(rig, authored, index, parents);
                    };
                    pose(0);
                    var expected = rest.Select(t => (t.node, position: t.node.localPosition, rotation: t.node.localRotation)).ToArray();
                    unchangedOthers = () => expected.All(t => AuthorSurfaceMotion.SamePosition(t.node.localPosition, t.position) &&
                        AuthorSurfaceMotion.SamePoseRotation(t.node.localRotation, t.rotation)) &&
                        rest.All(t => AuthorSurfaceMotion.SameScale(t.node.localScale, t.scale)) &&
                        others.All(x => Shown(x.renderer) == x.shown && (x.weights == null ||
                            SameWeights(AuthorFitLimbClearance.ShapeWeights((SkinnedMeshRenderer)x.renderer), x.weights)));
                    mesh = Instantiate(original);
                    mesh.name = original.name;
                    job = Run().GetEnumerator();
                    Status = "读取构建后的驱动档位。";
                }
                catch
                {
                    if (mesh) DestroyImmediate(mesh);
                    DestroyImmediate(worker);
                    throw;
                }
            }

            internal static Axis[] FindAxes(AuthorFootwearReview view, SkinnedMeshRenderer garment)
            {
                if (!view.graph.IsValid()) return Array.Empty<Axis>();
                var descriptor = view.copy.GetComponents<Component>().First(c => c && c.GetType().Name == "VRCAvatarDescriptor");
                var layers = WorkbenchGesturePreview.Member(descriptor, "baseAnimationLayers") as IEnumerable;
                var fx = layers?.Cast<object>().FirstOrDefault(layer => WorkbenchGesturePreview.Member(layer, "type")?.ToString() == "FX");
                if (!(WorkbenchGesturePreview.Member(fx, "animatorController") is AnimatorController controller)) return Array.Empty<Axis>();
                var path = AnimationUtility.CalculateTransformPath(garment.transform, view.copy.transform);
                IEnumerable<(string Name, IEnumerable<float> Stops)> Axes(AnimatorState state)
                {
                    if (state.motion is BlendTree tree && tree.blendType == BlendTreeType.Simple1D &&
                        AuthorFitFxReturn.Curves(tree).Any(binding => ShapeBinding(binding, path)))
                        yield return (tree.blendParameter, tree.children.Select(child => child.threshold));
                    if (state.timeParameterActive && state.motion is AnimationClip clip)
                    {
                        var times = DrivenTimeThresholds(clip, path);
                        if (times.Length != 0) yield return (state.timeParameter, times);
                    }
                }
                return controller.layers.SelectMany(layer => AuthorFitFxReturn.States(layer.stateMachine))
                    .SelectMany(Axes).Where(axis => !string.IsNullOrEmpty(axis.Name) &&
                        view.parameters.TryGetValue(axis.Name, out var parameter) && parameter.type == AnimatorControllerParameterType.Float)
                    .GroupBy(axis => axis.Name).Select(axes =>
                    {
                        float initial = view.defaults[axes.Key];
                        return new Axis { Name = axes.Key, Default = initial, Stops = DrivenShapeStops(axes.SelectMany(axis => axis.Stops), initial) };
                    }).ToArray();
            }

            internal static bool SameWeights(float[] first, float[] second) => first.Length == second.Length &&
                first.Select((weight, index) => Mathf.Abs(weight - second[index]) <= .001f).All(equal => equal);

            void CheckSource()
            {
                if (!source || AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(source)) != hash)
                    throw new InvalidOperationException("原候选已更新，请从最新报告重新试算。");
            }

            void Activate(float[] input)
            {
                pose(0);
                for (int i = 0; i < axes.Length; i++) worker.WriteParameter(axes[i].Name, input[i]);
                for (int i = 0; i < 45; i++) worker.graph.Evaluate(1f / 30f);
            }

            void Show(State state, int mode, Mesh use)
            {
                pose(mode);
                AuthorFitLimbClearance.RestoreWeights(driver, state.Weights);
                Assign(use);
            }

            void Assign(Mesh use)
            {
                moving.sharedMesh = use;
                AuthorFitLimbClearance.RestoreWeights(moving, movingWeights);
            }

            string Describe(State state) => Describe(state.Input);
            string Describe(float[] input) => string.Join(" / ", axes.Select((axis, i) => $"{axis.Name} {input[i]:g3}"));

            long Pair() => AuthorSurfaceIntersection.Check(moving, -1, driver, -1).CrossingPairs;

            IEnumerable Run()
            {
                var neutral = axes.Select(axis => axis.Default).ToArray();
                var grid = axes.Length == 1 ? axes[0].Stops.Select(x => new[] { x })
                    : axes[0].Stops.SelectMany(x => axes[1].Stops.Select(y => new[] { x, y }));
                var contacts = new HashSet<int>();
                int tested = 0;
                foreach (var input in new[] { neutral }.Concat(grid))
                {
                    Status = $"实际 FX 档位取样 · {++tested} 组。";
                    Activate(input);
                    if (!Shown(driver) || !unchangedOthers())
                        throw new InvalidOperationException($"{Describe(input)} 同时改变了其他部件、骨骼或可见性。可用「预览实际档位」查看当前状态。");
                    var weights = AuthorFitLimbClearance.ShapeWeights(driver);
                    if (!states.Any(previous => SameWeights(previous.Weights, weights)))
                    {
                        var next = new State { Input = input, Weights = weights, Before = new long[poses.Length] };
                        for (int mode = 0; mode < poses.Length; mode++)
                        {
                            Show(next, mode, original);
                            next.Before[mode] = Pair();
                        }
                        if (next.Peak > 0)
                        {
                            Show(next, Array.IndexOf(next.Before, next.Peak), original);
                            CollectContacts(contacts);
                        }
                        states.Add(next);
                    }
                    yield return null;
                }
                Activate(neutral);
                if (!unchangedOthers() || !SameWeights(states[0].Weights, AuthorFitLimbClearance.ShapeWeights(driver)))
                    throw new InvalidOperationException("驱动归零后未恢复原状态，请先核对 FX 回位。");
                stateCount = states.Count;
                var worst = states.OrderByDescending(state => state.Peak).First();
                worstLabel = Describe(worst);
                beforePeak = worst.Peak;
                var replays = new List<MotionSample>();
                try
                {
                    foreach (var tick in CaptureMotion(worst, replays)) yield return tick;
                    if (contacts.Count == 0)
                    {
                        foreach (var sample in replays)
                        {
                            var replay = sample.Replay;
                            if (replay.Worst < 0 || replay.Frames[replay.Worst].Result.CrossingPairs == 0) continue;
                            WithinFrame(sample, replay.Worst, () => CollectContacts(contacts));
                        }
                    }
                    if (contacts.Count == 0)
                    {
                        Status = $"{stateCount} 组实际形态各查四姿势，已采 {replays.Sum(s => s.Replay.Frames.Count)} 帧动骨。未定位到可试修的邻层接触区。";
                        yield break;
                    }
                    foreach (var tick in TryOptions(contacts, replays)) yield return tick;
                }
                finally
                {
                    foreach (var sample in replays) sample.Replay.Dispose();
                }
            }

            void CollectContacts(HashSet<int> contacts)
            {
                foreach (var hit in AuthorSurfaceIntersection.ContactCountsByFace(moving, driver).Keys)
                    for (int i = 0; i < 3; i++) contacts.Add(basis.Indices[hit.Slot][hit.Triangle * 3 + i]);
            }

            IEnumerable CaptureMotion(State worst, List<MotionSample> replays)
            {
                var dynamics = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
                if (dynamics == null || !worker.copy.GetComponentsInChildren(dynamics, true).OfType<Behaviour>().Any(c => c.isActiveAndEnabled))
                    yield break;
                var extreme = states.OrderByDescending(state => state.Input.Select((value, axis) =>
                    Mathf.Abs(value - axes[axis].Default)).Sum()).First();
                var selected = new[] { states[0], worst, extreme }.Distinct().ToList();
                for (int axis = 0; axis < axes.Length && selected.Count < 4; axis++)
                {
                    int index = axis;
                    var other = states.Where(state => !selected.Contains(state) && state.Input[index] != axes[index].Default)
                        .OrderByDescending(state => state.Peak)
                        .ThenByDescending(state => state.Input.Where((value, i) => i != index && value == axes[i].Default).Count())
                        .ThenByDescending(state => Mathf.Abs(state.Input[index] - axes[index].Default)).FirstOrDefault();
                    if (other != null) selected.Add(other);
                }
                foreach (var state in selected)
                {
                    int mode = state == states[0] ? 1 : 2;
                    Show(state, mode, original);
                    var replay = new AuthorSurfaceMotion(worker.copy, moving, -1, driver, -1, null);
                    replays.Add(new MotionSample { State = state, Pose = mode, Replay = replay });
                    while (!replay.Complete)
                    {
                        Status = $"采集动骨 · {Describe(state)} · {replay.Frames.Count}/{AuthorSurfaceMotion.FrameCount}。";
                        replay.Tick();
                        yield return null;
                    }
                    replay.HoldReplayParents(false);
                }
            }

            void WithinFrame(MotionSample sample, int frame, Action inspect)
            {
                var replay = sample.Replay;
                replay.HoldReplayParents(true);
                try
                {
                    Show(sample.State, sample.Pose, original);
                    if (!replay.Show(frame)) throw new InvalidOperationException("试算姿势改变，无法重放动骨。");
                    inspect();
                }
                finally
                {
                    Assign(original);
                    replay.RestoreReplay();
                    replay.HoldReplayParents(false);
                }
            }

            IEnumerable RankMotion(List<Proposal> options, List<MotionSample> replays)
            {
                int frameCount = replays.Sum(sample => sample.Replay.Frames.Count), sampled = 0;
                MotionSample beforeWorst = null;
                int beforeFrame = 0;
                foreach (var sample in replays)
                {
                    for (int frame = 0; frame < sample.Replay.Frames.Count; frame++)
                    {
                        WithinFrame(sample, frame, () =>
                        {
                            var pair = new AuthorSurfaceIntersection.CountFrame(moving, driver);
                            long before = pair.CaptureMoving()(0, long.MaxValue);
                            motionBeforeTotal += before;
                            if (before > motionBeforePeak)
                            {
                                motionBeforePeak = before;
                                beforeWorst = sample;
                                beforeFrame = frame;
                            }
                            for (int i = options.Count - 1; i >= 0; i--)
                            {
                                var option = options[i];
                                mesh.vertices = option.Points;
                                Assign(mesh);
                                long after = pair.CaptureMoving()(0, before + 1);
                                if (after > before)
                                {
                                    options.RemoveAt(i);
                                    continue;
                                }
                                option.MotionTotal += after;
                                if (after > option.MotionPeak)
                                {
                                    option.MotionPeak = after;
                                    option.WorstMotion = sample;
                                    option.WorstFrame = frame;
                                }
                            }
                        });
                        Status = $"逐帧比较邻层试修 · {++sampled}/{frameCount}，待选 {options.Count} 组。";
                        yield return null;
                    }
                }
                if (beforeWorst != null) motionLocation = DescribeFrame(beforeWorst, beforeFrame);
            }

            string DescribeFrame(MotionSample sample, int frame) =>
                $"{Describe(sample.State)} · {poses[sample.Pose]} · 第 {frame + 1} 帧";

            IEnumerable TryOptions(HashSet<int> contacts, List<MotionSample> replays)
            {
                var indices = basis.Indices;
                Show(states[0], 1, original);
                var heights = AuthorFitLocalPatch.PosedVertices(moving).Select(point => Vector3.Dot(point, worker.copy.transform.up)).ToArray();
                var inverses = AuthorFitClearance.SkinInverses(moving);
                float low = contacts.Min(i => heights[i]), high = contacts.Max(i => heights[i]), top = heights.Max();
                if (top - high <= .0001f)
                {
                    Status = "固定上端也参与接触，请在预览中手动调整。";
                    yield break;
                }
                var weld = new Dictionary<Vector3, int>();
                var seams = basis.Positions.Select((point, i) =>
                {
                    if (!weld.TryGetValue(point, out int first)) weld.Add(point, first = i);
                    return first;
                }).ToArray();
                int[] triangles = indices.SelectMany(row => row).ToArray();
                var hot = new[] { states[0] }.Concat(states.OrderByDescending(state => state.Peak).Take(5)).Distinct().ToArray();
                var options = new List<Proposal>();
                long old = hot.Sum(state => state.Before[1]);
                var up = worker.copy.transform.up;
                var forward = worker.copy.transform.forward;
                var scale = Mathf.Abs(worker.copy.transform.lossyScale.y);
                foreach (float metres in new[] { .003f, .006f, .009f, .012f, .014f, .016f })
                foreach (float fade in new[] { .32f, .56f, .85f })
                foreach (float lift in new[] { .35f, 0f })
                {
                    Status = $"比较上端固定的试修 · {metres * 1000:g3} mm。";
                    float anchor = Mathf.Lerp(high, top, fade);
                    var points = seams.Select((first, i) => basis.Positions[i] + inverses[first].MultiplyVector(
                        (forward + up * lift) * (metres * scale * (1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(low, anchor, heights[first])))))).ToArray();
                    mesh.vertices = points;
                    if (AuthorFitClearance.Safe(basis, mesh, points, triangles) && CheckFixed(points))
                    {
                        long score = 0;
                        bool valid = true;
                        foreach (var state in hot)
                        {
                            Show(state, 1, mesh);
                            long count = Pair();
                            score += count;
                            valid &= count <= state.Before[1];
                        }
                        if (valid && (score < old || replays.Count > 0))
                            options.Add(new Proposal { Points = points, Score = score });
                    }
                    yield return null;
                }

                foreach (var tick in RankMotion(options, replays)) yield return tick;
                long staticTotal = states.Sum(state => state.Before.Sum());
                foreach (var option in options.OrderBy(entry => entry.Score).ThenBy(entry => entry.MotionPeak).ThenBy(entry => entry.MotionTotal))
                {
                    mesh.vertices = option.Points;
                    long maximum = 0, total = 0;
                    bool valid = true;
                    foreach (var state in states)
                    {
                        Status = $"逐姿核对全部驱动组合 · {Describe(state)}。";
                        for (int mode = 0; mode < poses.Length; mode++)
                        {
                            Show(state, mode, mesh);
                            long count = Pair();
                            maximum = Math.Max(maximum, count);
                            total += count;
                            if (count > state.Before[mode]) { valid = false; break; }
                        }
                        yield return null;
                        if (!valid) break;
                    }
                    if (!valid || (total == staticTotal && option.MotionTotal >= motionBeforeTotal)) continue;

                    checkedFrames = 0;
                    var edited = AuthorSurfaceIntersection.EditedContactFrame.ChangedFaces(basis, option.Points);
                    foreach (var sample in replays)
                    {
                        for (int i = 0; i < sample.Replay.Frames.Count; i++)
                        {
                            WithinFrame(sample, i, () =>
                            {
                                var layer = new AuthorSurfaceIntersection.EditedLayerFrame(moving, edited);
                                var self = new AuthorSurfaceIntersection.EditedContactFrame(moving, edited);
                                Assign(mesh);
                                valid = layer.Preserves(fixedLayers) && self.Preserves(moving, edited);
                            });
                            if (!valid) break;
                            Status = $"复核动骨中的身体、邻层及网格内部 · {++checkedFrames} 帧。";
                            yield return null;
                        }
                        if (!valid) break;
                    }
                    if (!valid) continue;

                    Assign(original);
                    AuthorFitShading.Transport(mesh, basis.Positions, option.Points, triangles);
                    mesh.RecalculateBounds();
                    afterPeak = maximum;
                    motionAfterPeak = option.MotionPeak;
                    if (option.WorstMotion != null) motionLocation = DescribeFrame(option.WorstMotion, option.WorstFrame);
                    Ready = true;
                    var motionSummary = checkedFrames == 0 ? "" : $"动骨 {checkedFrames} 帧峰值 {motionBeforePeak} → {motionAfterPeak}。";
                    var location = string.IsNullOrEmpty(motionLocation) ? "" :
                        $"{(motionAfterPeak > 0 ? "剩余" : "原")}最严重动作位置 {motionLocation}。";
                    Status = $"{stateCount} 组实际形态各查四姿势。静态峰值 {beforePeak} → {afterPeak}。{motionSummary}{location}可另存后查看原材质。";
                    yield break;
                }
                var worstMotion = string.IsNullOrEmpty(motionLocation) ? "" :
                    $"动骨峰值 {motionBeforePeak}，位置 {motionLocation}。";
                Status = $"静态峰值 {beforePeak}。{worstMotion}试修未同时通过邻层和动作检查，可从原候选继续手动调整。";
            }

            bool CheckFixed(Vector3[] trial)
            {
                var edited = AuthorSurfaceIntersection.EditedContactFrame.ChangedFaces(basis, trial);
                for (int mode = 0; mode < poses.Length; mode++)
                {
                    Show(states[0], mode, original);
                    var layer = new AuthorSurfaceIntersection.EditedLayerFrame(moving, edited);
                    var own = new AuthorSurfaceIntersection.EditedContactFrame(moving, edited);
                    Assign(mesh);
                    if (!layer.Preserves(fixedLayers) || !own.Preserves(moving, edited)) return false;
                }
                return true;
            }

            internal void Advance()
            {
                if (!Finished && !job.MoveNext()) Finished = true;
            }

            internal GameObject Save()
            {
                if (Saved) return Saved;
                if (!Ready) throw new InvalidOperationException("请先完成驱动邻层复核。");
                CheckSource();
                Saved = AuthorFitVariant.SaveGeometry(source, report, "DrivenNeighborTrial", (clone, folder, next) =>
                {
                    var authored = AuthorGarmentFitReportReview.Resolve(source, report, neighbor);
                    var path = AnimationUtility.CalculateTransformPath(authored.garment.transform, source.transform);
                    var nodes = AuthorReviewLocations.Find(clone.transform, path, out var match);
                    var part = match == ReviewLocationMatch.Exact ? nodes[0].GetComponents<SkinnedMeshRenderer>().SingleOrDefault() : null;
                    if (!part || part.sharedMesh != authored.garment.sharedMesh) throw new InvalidOperationException("另存副本中的邻层绑定已改变。");
                    var copy = Instantiate(mesh);
                    var assetPath = folder + "/DrivenNeighbor.asset";
                    AssetDatabase.CreateAsset(copy, assetPath);
                    if (AssetDatabase.LoadAssetAtPath<Mesh>(assetPath) != copy) throw new IOException("无法保存试修后的邻层网格。");
                    var weights = AuthorFitLimbClearance.ShapeWeights(part);
                    part.sharedMesh = copy;
                    AuthorFitLimbClearance.RestoreWeights(part, weights);
                    AuthorSkinnedBounds.ExpandToPose(part);
                    var row = next.parts.Single(entry => entry.path == neighbor.path);
                    row.meshAsset = assetPath;
                    row.candidateMeshId = AuthorAssets.ObjectId(copy);
                    row.needsReview = true;
                    next.status = "NeedsReview";
                    row.summary += " 已对照真实驱动档位试修相邻层，请重开复核原材质和菜单。";
                }, $"驱动档位 {worstLabel}。{Status}");
                return Saved;
            }

            public void Dispose()
            {
                (job as IDisposable)?.Dispose();
                if (worker) DestroyImmediate(worker);
                if (mesh) DestroyImmediate(mesh);
            }
        }
    }
}
