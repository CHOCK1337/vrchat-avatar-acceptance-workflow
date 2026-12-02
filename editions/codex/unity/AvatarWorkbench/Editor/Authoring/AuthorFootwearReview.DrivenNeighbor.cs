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

        void DrawDrivenNeighbor()
        {
            if (!fitReport.builtMenuVerified) return;
            var choices = fitReport.parts.Where(part => part != reportPart && part.builtAfter != null).ToArray();
            if (choices.Length == 0) return;
            showDrivenTool = EditorGUILayout.Foldout(showDrivenTool, "驱动档位与邻层穿插", true);
            if (!showDrivenTool) return;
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

        sealed class DrivenNeighborTrial : IDisposable
        {
            sealed class Axis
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

            sealed class Proposal
            {
                internal Vector3[] Points;
                internal long Score;
            }

            readonly GameObject source;
            readonly Hash128 hash;
            readonly AuthorGarmentFitBuild.FitReport report;
            readonly AuthorGarmentFitBuild.PartReport neighbor;
            readonly AuthorFootwearReview worker;
            readonly SkinnedMeshRenderer driver, moving;
            readonly Renderer[] fixedLayers, opponents;
            readonly Mesh original, mesh;
            readonly AuthorMeshFold.Snapshot basis;
            readonly float[] movingWeights;
            readonly Axis[] axes;
            readonly Action<int> pose;
            readonly Func<bool> unchangedOthers;
            readonly IEnumerator job;
            readonly List<State> states = new List<State>();
            readonly string[] poses = AuthorFitBuiltReview.PoseNames;
            AuthorSurfaceMotion motion;
            int checkedFrames, stateCount;
            long beforePeak, afterPeak;
            string worstLabel;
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
                    opponents = new Renderer[] { driver }.Concat(fixedLayers).ToArray();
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

            static Axis[] FindAxes(AuthorFootwearReview view, SkinnedMeshRenderer garment)
            {
                var descriptor = view.copy.GetComponents<Component>().First(c => c && c.GetType().Name == "VRCAvatarDescriptor");
                var layers = WorkbenchGesturePreview.Member(descriptor, "baseAnimationLayers") as IEnumerable;
                var fx = layers?.Cast<object>().FirstOrDefault(layer => WorkbenchGesturePreview.Member(layer, "type")?.ToString() == "FX");
                if (!(WorkbenchGesturePreview.Member(fx, "animatorController") is AnimatorController controller)) return Array.Empty<Axis>();
                var path = AnimationUtility.CalculateTransformPath(garment.transform, view.copy.transform);
                return controller.layers.SelectMany(layer => AuthorFitFxReturn.States(layer.stateMachine))
                    .Select(state => state.motion).OfType<BlendTree>().Where(tree => tree.blendType == BlendTreeType.Simple1D
                        && view.parameters.TryGetValue(tree.blendParameter, out var parameter) && parameter.type == AnimatorControllerParameterType.Float
                        && AuthorFitFxReturn.Curves(tree).Any(binding => binding.path == path &&
                            binding.type == typeof(SkinnedMeshRenderer) && binding.propertyName.StartsWith(AuthorFitFxReturn.ShapePrefix, StringComparison.Ordinal)))
                    .GroupBy(tree => tree.blendParameter).Select(trees =>
                    {
                        float initial = view.defaults[trees.Key];
                        var thresholds = trees.SelectMany(tree => tree.children.Select(child => child.threshold));
                        return new Axis { Name = trees.Key, Default = initial, Stops = DrivenShapeStops(thresholds, initial) };
                    }).ToArray();
            }

            static bool SameWeights(float[] first, float[] second) => first.Length == second.Length &&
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

            string Describe(State state) => string.Join(" / ", axes.Select((axis, i) => $"{axis.Name} {state.Input[i]:g3}"));

            long Pair() => AuthorSurfaceIntersection.Check(moving, -1, driver, -1).CrossingPairs;

            IEnumerable Run()
            {
                var neutral = axes.Select(axis => axis.Default).ToArray();
                var grid = axes.Length == 1 ? axes[0].Stops.Select(x => new[] { x })
                    : axes[0].Stops.SelectMany(x => axes[1].Stops.Select(y => new[] { x, y }));
                var indices = basis.Indices;
                var contacts = new HashSet<int>();
                int tested = 0;
                foreach (var input in new[] { neutral }.Concat(grid))
                {
                    Status = $"实际 FX 档位取样 · {++tested} 组。";
                    Activate(input);
                    if (!Shown(driver) || !unchangedOthers())
                        throw new InvalidOperationException("这些档位也改变了其他部件、骨骼或可见性。请在构建预览中逐档核对。");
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
                            Show(next, 1, original);
                            foreach (var hit in AuthorSurfaceIntersection.ContactCountsByFace(moving, driver).Keys)
                                for (int i = 0; i < 3; i++) contacts.Add(indices[hit.Slot][hit.Triangle * 3 + i]);
                        }
                        states.Add(next);
                    }
                    yield return null;
                }
                Activate(neutral);
                if (!unchangedOthers() || !SameWeights(states[0].Weights, AuthorFitLimbClearance.ShapeWeights(driver)))
                    throw new InvalidOperationException("驱动归零后未恢复原状态，请先核对 FX 回位。");
                if (contacts.Count == 0)
                {
                    Status = $"{states.Count} 组实际形态已采样。站立姿势未定位到可测的邻层接触区。";
                    yield break;
                }

                stateCount = states.Count;
                var worst = states.OrderByDescending(state => state.Peak).First();
                worstLabel = Describe(worst);
                beforePeak = worst.Peak;
                Show(states[0], 1, original);
                var heights = AuthorFitLocalPatch.PosedVertices(moving).Select(point => Vector3.Dot(point, worker.copy.transform.up)).ToArray();
                var inverses = AuthorFitClearance.SkinInverses(moving);
                float low = contacts.Min(i => heights[i]), high = contacts.Max(i => heights[i]), top = heights.Max();
                if (top - high <= .0001f)
                {
                    Status = $"最严重档位 {worstLabel} 有 {beforePeak} 对交面。固定上端也参与接触，请在预览中手动调整。";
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
                var up = worker.copy.transform.up;
                var forward = worker.copy.transform.forward;
                var scale = Mathf.Abs(worker.copy.transform.lossyScale.y);
                foreach (float metres in new[] { .003f, .006f, .009f, .012f, .016f })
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
                        long old = hot.Sum(state => state.Before[1]);
                        long score = 0;
                        bool valid = true;
                        foreach (var state in hot)
                        {
                            Show(state, 1, mesh);
                            long count = Pair();
                            score += count;
                            valid &= count <= state.Before[1];
                        }
                        if (valid && score < old) options.Add(new Proposal { Points = points, Score = score });
                    }
                    yield return null;
                }

                foreach (var option in options.OrderBy(entry => entry.Score))
                {
                    mesh.vertices = option.Points;
                    long maximum = 0;
                    bool valid = true;
                    foreach (var state in states)
                    {
                        Status = $"逐姿核对全部驱动组合 · {Describe(state)}。";
                        for (int mode = 0; mode < poses.Length; mode++)
                        {
                            Show(state, mode, mesh);
                            long count = Pair();
                            maximum = Math.Max(maximum, count);
                            if (count > state.Before[mode]) { valid = false; break; }
                        }
                        yield return null;
                        if (!valid) break;
                    }
                    if (!valid || maximum >= beforePeak) continue;

                    checkedFrames = 0;
                    var edited = AuthorSurfaceIntersection.EditedContactFrame.ChangedFaces(basis, option.Points);
                    var dynamics = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
                    if (dynamics != null && worker.copy.GetComponentsInChildren(dynamics, true).OfType<Behaviour>().Any(chain => chain.isActiveAndEnabled))
                    {
                        var motionStates = new List<State> { states[0], worst };
                        for (int i = 0; i < axes.Length; i++)
                        {
                            int axis = i;
                            var mixed = states.Where(state => state.Peak > 0 && state != worst &&
                                state.Input[axis] != axes[axis].Default).OrderByDescending(state => state.Peak)
                                .FirstOrDefault(state => !motionStates.Contains(state));
                            if (mixed != null) motionStates.Add(mixed);
                        }
                        foreach (var state in motionStates.Distinct())
                        {
                            int mode = state == states[0] ? 1 : 2;
                            Show(state, mode, original);
                            motion = new AuthorSurfaceMotion(worker.copy, moving, -1, driver, -1, null);
                            while (!motion.Complete)
                            {
                                Status = $"采集动骨 · {Describe(state)} · {motion.Frames.Count}/{AuthorSurfaceMotion.FrameCount}。";
                                motion.Tick();
                                yield return null;
                            }
                            for (int i = 0; i < motion.Frames.Count; i++)
                            {
                                Show(state, mode, original);
                                if (!motion.Show(i)) throw new InvalidOperationException("试算姿势改变，无法重放动骨。");
                                try
                                {
                                    var sample = new AuthorSurfaceIntersection.EditedLayerFrame(moving, edited);
                                    var self = new AuthorSurfaceIntersection.EditedContactFrame(moving, edited);
                                    Assign(mesh);
                                    valid = sample.Preserves(opponents) && self.Preserves(moving, edited);
                                }
                                finally { Assign(original); motion.RestoreReplay(); }
                                if (!valid) break;
                                checkedFrames++;
                                Status = $"复核动骨中的身体、邻层及网格内部 · {checkedFrames} 帧。";
                                yield return null;
                            }
                            motion.Dispose();
                            motion = null;
                            if (!valid) break;
                        }
                    }
                    if (!valid) continue;

                    Assign(original);
                    AuthorFitShading.Transport(mesh, basis.Positions, option.Points, triangles);
                    mesh.RecalculateBounds();
                    afterPeak = maximum;
                    Ready = true;
                    Status = $"{stateCount} 组实际形态各查四姿势。最多交面 {beforePeak} → {afterPeak}，动骨复核 {checkedFrames} 帧。可另存后查看原材质。";
                    yield break;
                }
                Status = $"最严重档位 {worstLabel} 有 {beforePeak} 对交面。试修未同时通过邻层和动作检查，可从原候选继续手动调整。";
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
                motion?.Dispose();
                (job as IDisposable)?.Dispose();
                if (worker) DestroyImmediate(worker);
                if (mesh) DestroyImmediate(mesh);
            }
        }
    }
}
