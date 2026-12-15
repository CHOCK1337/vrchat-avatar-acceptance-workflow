using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal sealed class AuthorSurfaceMotion : IDisposable
    {
        internal const int FrameCount = 36, WarmupSteps = 35;
        const float Delta = 1f / 30f;
        const BindingFlags SdkFlags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        internal sealed class Frame
        {
            internal AuthorSurfaceIntersection.Result Result;
            internal JointChange[] Changes;
            internal long WholeGarmentPairs;
            internal AuthorSurfaceIntersection.Result WithinGarment;
            internal long WithinGarmentPairs => WithinGarment?.CrossingPairs ?? 0;
            internal (long Self, long[] Neighbors)? Nearby;
            internal AuthorSurfaceIntersection.Result[] Shapes;

            internal AuthorSurfaceIntersection.Result At(int weightIndex) =>
                weightIndex < 0 ? Result : Shapes[weightIndex];
        }

        internal struct JointChange
        {
            internal int Index;
            internal Vector3 Position;
            internal Quaternion Rotation;
        }

        readonly List<Component> managers = new List<Component>();
        internal readonly List<Frame> Frames = new List<Frame>(FrameCount);
        readonly Renderer originalA, originalB;
        readonly Transform originalChain;
        readonly int slotA, slotB;
        readonly bool checkWholeGarment;
        readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        Scene simulation;
        GameObject clone;
        WorkbenchPhysicsPreview physics;
        AuthorParentFollow heldPreviewParents;
        Renderer a, b;
        Transform chain, group, withinGarment;
        Transform[] target, simulated, parents;
        Vector3[] originalPositions, originalScales;
        Quaternion[] originalRotations, expectedRestRotations;
        bool[] originalActive;
        Task<AuthorSurfaceIntersection.Result> pending, pendingWhole, pendingCloth;
        AuthorSurfaceIntersection.Result[] beforeMotion;
        int beforeMotionWeight;
        Renderer[] nearby;
        internal string[] NearbyLabels { get; private set; }
        Task<(long Self, long[] Neighbors)> pendingNearby;
        JointChange[] captured, replayed;
        int warmup, captureWeight;
        readonly int shapeIndex;
        readonly SkinnedMeshRenderer originalSkin, simulatedSkin;
        readonly Mesh shapeMesh;
        readonly string shapeName;
        float originalWeight, displayedWeight;
        bool shapeReplayed;

        sealed class Follower
        {
            internal SkinnedMeshRenderer Preview, Simulated;
            internal Mesh Mesh;
            internal string Key;
            internal int Index;
            internal float Initial, Displayed;
            internal float[] Values;
            internal bool Valid => Preview && Mesh && Preview.sharedMesh == Mesh && Mesh.GetBlendShapeIndex(Key) == Index;
        }
        readonly List<Follower> followers = new List<Follower>();
        internal string LinkedNames { get; private set; }
        AuthorSurfaceIntersection.Result[] shapeResults;
        internal float[] Weights { get; } = Array.Empty<float>();
        internal int OriginalWeightIndex { get; } = -1;
        internal string ShapeName => shapeName;
        internal bool ShapeOnSecondLayer { get; }
        internal int CompletedSamples => Frames.Count * Math.Max(1, Weights.Length) + (shapeResults == null ? 0 : captureWeight);

        internal static float[] SampleWeights(Mesh mesh, int key, float current)
        {
            if (!mesh || key < 0 || key >= mesh.blendShapeCount || float.IsNaN(current) || float.IsInfinity(current))
                throw new InvalidOperationException("所选形态或当前形态值无效。");
            int frames = mesh.GetBlendShapeFrameCount(key);
            if (frames == 0) throw new InvalidOperationException("所选形态没有可采样的形变帧。");
            float low = Mathf.Min(0f, mesh.GetBlendShapeFrameWeight(key, 0));
            float high = Mathf.Max(0f, mesh.GetBlendShapeFrameWeight(key, frames - 1));
            var values = new SortedSet<float> { low, high, 0f, current };
            for (int i = 1; i < 4; i++) values.Add(Mathf.Lerp(low, high, i * .25f));
            for (int i = 0; i < frames; i++) values.Add(mesh.GetBlendShapeFrameWeight(key, i));
            var sorted = new float[values.Count];
            values.CopyTo(sorted);
            return sorted;
        }
        internal MotionEvidence FirstEvidence { get; private set; }
        internal MotionEvidence SecondEvidence { get; private set; }
        internal int RegisteredChains { get; private set; }
        bool disposed;

        internal int Warmed => warmup;
        internal bool Complete => Frames.Count == FrameCount;
        internal bool CheckingBeforeMotion => beforeMotion != null && beforeMotionWeight < beforeMotion.Length;
        internal AuthorSurfaceIntersection.Result BeforeMotionAt(int weightIndex) =>
            beforeMotion?[weightIndex < 0 ? 0 : weightIndex];
        internal Transform ParentSource(Transform node) => heldPreviewParents?.SourceOf(node);
        internal int Displayed { get; private set; } = -1;
        internal int Worst { get; private set; } = -1;
        internal int FirstCrossing { get; private set; } = -1;

        internal AuthorSurfaceMotion(GameObject root, Renderer first, int firstSlot, Renderer second, int secondSlot, Transform firstChain,
            Transform accessoryRoot = null, int sampleShape = -1, AuthorShapeLinks shapeLinks = null, Action<GameObject> configure = null,
            bool checkWholeGarment = false, Transform garmentDriver = null)
            : this(root, first, firstSlot, second, secondSlot, firstChain, accessoryRoot, sampleShape, shapeLinks, configure,
                checkWholeGarment, garmentDriver, false) { }

        internal AuthorSurfaceMotion(GameObject root, Renderer first, int firstSlot, Renderer second, int secondSlot, Transform firstChain,
            Transform accessoryRoot, int sampleShape, AuthorShapeLinks shapeLinks, Action<GameObject> configure,
            bool checkWholeGarment, Transform garmentDriver, bool shapeOnSecondLayer)
        {
            originalA = first; originalB = second; originalChain = firstChain; slotA = firstSlot; slotB = secondSlot;
            this.checkWholeGarment = checkWholeGarment && firstChain && sampleShape < 0;
            try
            {
                if (!root || !first || !second || !EditorSceneManager.IsPreviewScene(root.scene) || root.transform.parent)
                    throw new InvalidOperationException("请从有效的构建预览选择两层网格。");
                if (!first.transform.IsChildOf(root.transform) || !second.transform.IsChildOf(root.transform) ||
                    (firstChain && !firstChain.IsChildOf(root.transform))) throw new InvalidOperationException("部件已离开当前预览。");
                if (!ReferenceEquals(accessoryRoot, null) && (!accessoryRoot || !firstChain || firstChain == accessoryRoot ||
                    !firstChain.IsChildOf(accessoryRoot) || !accessoryRoot.IsChildOf(root.transform) || first != second ||
                    (firstSlot >= 0 && secondSlot >= 0 && firstSlot != secondSlot)))
                    throw new InvalidOperationException("本次附件分组与当前骨链或材质槽不匹配。");
                shapeIndex = sampleShape;
                if (sampleShape != -1)
                {
                    ShapeOnSecondLayer = shapeOnSecondLayer && first != second;
                    originalSkin = (ShapeOnSecondLayer ? second : first) as SkinnedMeshRenderer;
                    if (!originalSkin) throw new InvalidOperationException("请选择一层带形态键的蒙皮网格。");
                    shapeMesh = originalSkin.sharedMesh;
                    if (!shapeMesh || sampleShape < 0 || sampleShape >= shapeMesh.blendShapeCount)
                        throw new InvalidOperationException("所选形态已失效，请重新选择衣片和形态。");
                    originalWeight = originalSkin.GetBlendShapeWeight(sampleShape);
                    shapeName = shapeMesh.GetBlendShapeName(sampleShape);
                    Weights = SampleWeights(shapeMesh, sampleShape, originalWeight);
                    OriginalWeightIndex = Array.IndexOf(Weights, originalWeight);
                }
                var contactType = RequireAvailable("VRC.Dynamics.ContactManager");
                var physicsType = RequireAvailable("VRC.Dynamics.PhysBoneManager");
                simulation = EditorSceneManager.NewPreviewScene();
                var holder = new GameObject("AWB Motion") { hideFlags = HideFlags.HideAndDontSave };
                SceneManager.MoveGameObjectToScene(holder, simulation);
                clone = Object.Instantiate(root, holder.transform, false);
                // SDK ReEstablishPhysBoneRoot uses transform.root when registering each chain.
                clone.transform.SetParent(null, true);
                Object.DestroyImmediate(holder);
                // The simulation clone retains the native solver. Hold the display clone so
                // Unity cannot rewrite a saved-frame pose between inspection and replay.
                heldPreviewParents = new AuthorParentFollow(root.transform);
                heldPreviewParents.SetNativeEnabled(false);
                // Match by sibling/component order, including duplicate names.
                target = root.GetComponentsInChildren<Transform>(true);
                simulated = clone.GetComponentsInChildren<Transform>(true);
                if (target.Length != simulated.Length) throw new InvalidOperationException("模拟副本的层级与预览不一致。");
                var ids = new Dictionary<Transform, int>(target.Length);
                originalPositions = new Vector3[target.Length]; originalRotations = new Quaternion[target.Length];
                originalScales = new Vector3[target.Length]; originalActive = new bool[target.Length]; parents = new Transform[target.Length];
                for (int i = 0; i < target.Length; i++)
                {
                    var src = target[i]; var dst = simulated[i];
                    if (i > 0 && (src.name != dst.name || !ids.TryGetValue(src.parent, out int parent) || simulated[parent] != dst.parent))
                        throw new InvalidOperationException("模拟副本的骨架与当前预览不一致。");
                    ids.Add(src, i);
                    originalPositions[i] = dst.localPosition = src.localPosition;
                    originalRotations[i] = dst.localRotation = src.localRotation;
                    originalScales[i] = src.localScale;
                    // MA's animated mesh cuts can give a bone a NaN scale. Instantiate preserves
                    // that state, while writing it through Transform.localScale is rejected by Unity.
                    if (!SameScale(dst.localScale, originalScales[i]))
                    {
                        var scale = originalScales[i];
                        if (float.IsNaN(scale.sqrMagnitude) || float.IsInfinity(scale.sqrMagnitude))
                            throw new InvalidOperationException("模拟副本没有保留当前隐藏骨骼的缩放：" + src.name);
                        dst.localScale = scale;
                    }
                    originalActive[i] = src.gameObject.activeSelf; parents[i] = src.parent;
                }
                expectedRestRotations = (Quaternion[])originalRotations.Clone();
                a = CopyOf(first, ids); b = CopyOf(second, ids);
                if (originalSkin) simulatedSkin = (SkinnedMeshRenderer)(ShapeOnSecondLayer ? b : a);
                if (sampleShape >= 0 && shapeLinks != null)
                {
                    var links = shapeLinks.Resolve(originalSkin, sampleShape, out string reason);
                    if (reason != null) throw new InvalidOperationException(reason);
                    var names = new List<string>();
                    foreach (var link in links)
                    {
                        var skin = link.Target;
                        var mesh = skin.sharedMesh;
                        int index = mesh.GetBlendShapeIndex(link.TargetKey);
                        float initial = skin.GetBlendShapeWeight(index);
                        var values = Array.ConvertAll(Weights, w => link.Map(w));
                        if (Array.Exists(values, v => float.IsNaN(v) || float.IsInfinity(v)) ||
                            !Mathf.Approximately(initial, values[OriginalWeightIndex]))
                            throw new InvalidOperationException(link.TargetLabel + " / " + link.TargetKey +
                                " 的当前值与 MA 绑定不符。请检查菜单或手动修改，也可以仅检查所选形态。");
                        values[OriginalWeightIndex] = initial;
                        followers.Add(new Follower { Preview = skin, Simulated = (SkinnedMeshRenderer)CopyOf(skin, ids),
                            Mesh = mesh, Key = link.TargetKey, Index = index, Initial = initial, Values = values });
                        names.Add(link.TargetLabel + " / " + link.TargetKey);
                    }
                    LinkedNames = string.Join("、", names);
                }
                chain = firstChain ? simulated[ids[firstChain]] : null;
                group = accessoryRoot ? simulated[ids[accessoryRoot]] : null;
                if (garmentDriver)
                {
                    var moving = simulated[ids[garmentDriver]];
                    AuthorSurfaceIntersection.MotionBones(a, -1, a, -1, moving, out var selected, out var other);
                    if (selected.Length > 0 && other.Length > 0) withinGarment = moving;
                }
                AuthorSurfaceIntersection.MotionBones(a, slotA, b, slotB, chain, out var left, out var right);
                FirstEvidence = new MotionEvidence(clone.transform, left, a);
                SecondEvidence = new MotionEvidence(clone.transform, right, b);
                configure?.Invoke(clone);
                AddManager(contactType);
                physics = new WorkbenchPhysicsPreview(clone, AddManager(physicsType));
                physics.SetRunning(true);
                if (!physics.Running) throw new InvalidOperationException(physics.Error);
            }
            catch { Dispose(); throw; }
        }

        Renderer CopyOf(Renderer source, Dictionary<Transform,int> ids)
        {
            int index = Array.IndexOf(source.GetComponents<Renderer>(), source);
            var options = simulated[ids[source.transform]].GetComponents<Renderer>();
            if (index < 0 || index >= options.Length || options[index].GetType() != source.GetType() ||
                AuthorSurfaceIntersection.MeshOf(source) != AuthorSurfaceIntersection.MeshOf(options[index]))
                throw new InvalidOperationException("模拟副本没有匹配的渲染器。");
            if (source is SkinnedMeshRenderer from && options[index] is SkinnedMeshRenderer to && from.sharedMesh)
                for (int i = 0; i < from.sharedMesh.blendShapeCount; i++) to.SetBlendShapeWeight(i, from.GetBlendShapeWeight(i));
            return options[index];
        }

        static Type RequireAvailable(string name)
        {
            var type = WorkbenchGesturePreview.FindType(name);
            var field = type?.GetField("Inst", SdkFlags);
            if (field == null) throw new InvalidOperationException("当前工程缺少受支持的 VRChat SDK 动骨管理器。");
            if (field.GetValue(null) is Object other && other)
                throw new InvalidOperationException("另一个预览正在使用动骨管理器。关闭该物理预览后可重试。");
            return type;
        }

        Component AddManager(Type type)
        {
            var go = new GameObject("AWB · " + type.Name) { hideFlags = HideFlags.HideAndDontSave };
            SceneManager.MoveGameObjectToScene(go, simulation);
            var value = go.AddComponent(type);
            managers.Add(value);
            var slot = type.GetField("Inst", SdkFlags);
            if (!ReferenceEquals(slot.GetValue(null), value)) type.GetMethod("Awake", SdkFlags)?.Invoke(value, null);
            if (!ReferenceEquals(slot.GetValue(null), value)) throw new InvalidOperationException("临时 SDK 管理器未就绪。");
            type.GetField("IsSDK", SdkFlags)?.SetValue(value, true);
            type.GetMethod("Init", SdkFlags, null, Type.EmptyTypes, null)?.Invoke(value, null);
            return value;
        }

        // The reference is the first sampled frame. Root-only translation/rotation must not
        // credit the selected garment with a response from some other simulated chain.
        internal sealed class MotionEvidence
        {
            readonly Transform root;
            Transform[] joints;
            Matrix4x4[] reference;
            bool[] moved;
            internal readonly bool StaticMesh;
            internal int JointCount { get; }
            internal int MovedJoints { get; private set; }
            internal int MovedFrames { get; private set; }

            internal MotionEvidence(Transform root, Transform[] weighted, Renderer part)
            {
                this.root = root;
                StaticMesh = part is MeshRenderer;
                JointCount = weighted.Length;
                joints = StaticMesh ? new[] { part.transform } : weighted;
                moved = new bool[joints.Length];
            }

            internal void Observe()
            {
                var toLocal = root.worldToLocalMatrix;
                bool first = reference == null, any = false;
                if (first) reference = new Matrix4x4[joints.Length];
                for (int i = 0; i < joints.Length; i++)
                {
                    var now = toLocal * joints[i].localToWorldMatrix;
                    if (first) { reference[i] = now; continue; }
                    for (int j = 0; j < 16; j++)
                    {
                        if (now[j].Equals(reference[i][j]) || Mathf.Abs(now[j] - reference[i][j]) <= .00001f) continue;
                        any = true;
                        if (!moved[i]) { moved[i] = true; MovedJoints++; }
                        break;
                    }
                }
                if (any) MovedFrames++;
            }

            internal string Description => StaticMesh ? "静态网格，挂点变化 " + MovedFrames + " 帧" :
                "实际运动 " + MovedJoints + " / " + JointCount + " 根加权骨，" + MovedFrames + " 帧";
        }

        internal static bool SameScale(Vector3 a, Vector3 b) =>
            a.x.Equals(b.x) && a.y.Equals(b.y) && a.z.Equals(b.z);

        // q and -q represent the very same rotation. Do not tolerate an actual manual edit.
        static bool SameRotation(Quaternion a, Quaternion b) => a.Equals(b) ||
            (a.x == -b.x && a.y == -b.y && a.z == -b.z && a.w == -b.w);

        // A Unity constraint can write the same rest transform back with float roundoff.
        internal static bool SamePosition(Vector3 a, Vector3 b) => a.Equals(b) || (a - b).sqrMagnitude <= 1e-14f;

        internal static bool SamePoseRotation(Quaternion a, Quaternion b)
        {
            float sign = Quaternion.Dot(a, b) < 0 ? -1f : 1f;
            var difference = new Vector4(a.x - sign * b.x, a.y - sign * b.y, a.z - sign * b.z, a.w - sign * b.w);
            return difference.sqrMagnitude <= 1e-12f;
        }

        internal static Vector3 Offset(int i) => new Vector3(.075f * Mathf.Sin(.33f * i), 0, .025f * Mathf.Sin(.27f * i));

        internal void CheckNearbyLayers()
        {
            nearby = clone.GetComponentsInChildren<Renderer>(true).Where(renderer =>
                renderer != a && renderer != b && renderer.enabled && renderer.gameObject.activeInHierarchy &&
                !renderer.forceRenderingOff && (renderer is SkinnedMeshRenderer || renderer is MeshRenderer) &&
                AuthorSurfaceIntersection.MeshOf(renderer)).ToArray();
            NearbyLabels = nearby.Select(renderer => UnityEditor.AnimationUtility.CalculateTransformPath(renderer.transform, clone.transform)).ToArray();
        }

        internal void CheckBeforeMotion()
        {
            if (disposed || warmup != 0) throw new InvalidOperationException("摆动前对照必须在动作开始前采样。");
            beforeMotion ??= new AuthorSurfaceIntersection.Result[Math.Max(1, Weights.Length)];
        }

        // At most one SDK step or one completed background result is consumed per editor update.
        internal void Tick()
        {
            if (disposed || Complete) return;
            if (CheckingBeforeMotion)
            {
                if (pending == null)
                    BeginSample(Weights.Length == 0 ? -1 : beforeMotionWeight, false);
                else if (pending.IsCompleted)
                {
                    beforeMotion[beforeMotionWeight++] = pending.GetAwaiter().GetResult();
                    pending = null;
                }
                return;
            }
            if (pending != null)
            {
                if (!pending.IsCompleted || (pendingWhole != null && !pendingWhole.IsCompleted) ||
                    (pendingCloth != null && !pendingCloth.IsCompleted) || (pendingNearby != null && !pendingNearby.IsCompleted)) return;
                int i = Frames.Count;
                var result = pending.GetAwaiter().GetResult();
                if (shapeResults != null)
                {
                    shapeResults[captureWeight++] = result;
                    if (captureWeight < Weights.Length)
                    {
                        BeginSample();
                        return;
                    }
                    result = shapeResults[OriginalWeightIndex];
                }
                long whole = pendingWhole == null ? result.CrossingPairs : pendingWhole.GetAwaiter().GetResult().CrossingPairs;
                var cloth = pendingCloth?.GetAwaiter().GetResult();
                Frames.Add(new Frame { Result = result, Changes = captured, Shapes = shapeResults,
                    WholeGarmentPairs = whole, WithinGarment = cloth, Nearby = pendingNearby?.GetAwaiter().GetResult() });
                pending = pendingWhole = pendingCloth = null; captured = null; shapeResults = null; captureWeight = 0;
                pendingNearby = null;
                if (result.CrossingPairs > 0 && FirstCrossing < 0) FirstCrossing = i;
                if (Worst < 0 || result.CrossingPairs > Frames[Worst].Result.CrossingPairs) Worst = i;
                if (Complete) EndSimulation();
                return;
            }
            if (warmup == WarmupSteps) clone.transform.position = originalPositions[0] + Offset(Frames.Count);
            if (!physics.Step(Delta))
                throw new InvalidOperationException(string.IsNullOrEmpty(physics.Error) ? "当前穿搭没有正在运行的动骨链。" : physics.Error);
            if (warmup < WarmupSteps)
            {
                if (++warmup == WarmupSteps)
                {
                    RegisteredChains = (int)physics.State()["physbone_chains"];
                }
                return;
            }
            FirstEvidence.Observe(); SecondEvidence.Observe();
            var delta = new List<JointChange>();
            for (int i = 0; i < simulated.Length; i++)
            {
                var t = simulated[i];
                if (!t.localPosition.Equals(originalPositions[i]) || !SameRotation(t.localRotation, originalRotations[i]))
                    delta.Add(new JointChange { Index = i, Position = t.localPosition, Rotation = t.localRotation });
            }
            captured = delta.ToArray();
            if (Weights.Length > 0) shapeResults = new AuthorSurfaceIntersection.Result[Weights.Length];
            BeginSample();
        }

        void BeginSample() => BeginSample(shapeResults == null ? -1 : captureWeight, true);

        void BeginSample(int weightIndex, bool includeFrameChecks)
        {
            var skin = weightIndex < 0 ? null : simulatedSkin;
            try
            {
                if (skin) skin.SetBlendShapeWeight(shapeIndex, Weights[weightIndex]);
                foreach (var follow in followers) follow.Simulated.SetBlendShapeWeight(follow.Index, follow.Values[weightIndex]);
                // Unity captures both surfaces synchronously before the intersection runs on a worker.
                pending = AuthorSurfaceIntersection.CheckMotionAsync(a, slotA, b, slotB, chain, cancellation.Token, group);
                if (includeFrameChecks)
                {
                    if (checkWholeGarment)
                        pendingWhole = AuthorSurfaceIntersection.CheckMotionAsync(a, slotA, b, slotB, null, cancellation.Token);
                    if (withinGarment)
                        pendingCloth = AuthorSurfaceIntersection.CheckMotionAsync(a, -1, a, -1, withinGarment, cancellation.Token);
                    if (nearby != null)
                        pendingNearby = AuthorSurfaceIntersection.CheckNearbyLayersAsync(a, nearby, cancellation.Token);
                }
            }
            finally
            {
                if (skin) skin.SetBlendShapeWeight(shapeIndex, originalWeight);
                foreach (var follow in followers) follow.Simulated.SetBlendShapeWeight(follow.Index, follow.Initial);
            }
        }

        bool SameShape() => originalSkin && shapeMesh && originalSkin.sharedMesh == shapeMesh &&
            shapeIndex < shapeMesh.blendShapeCount && shapeMesh.GetBlendShapeName(shapeIndex) == shapeName;

        internal bool Current()
        {
            if (disposed || target == null || !originalA || !originalB || (!ReferenceEquals(originalChain, null) && !originalChain)) return false;
            if (Weights.Length > 0 && (!SameShape() ||
                originalSkin.GetBlendShapeWeight(shapeIndex) != (shapeReplayed ? displayedWeight : originalWeight))) return false;
            foreach (var follow in followers)
                if (!follow.Valid || follow.Preview.GetBlendShapeWeight(follow.Index) != (shapeReplayed ? follow.Displayed : follow.Initial)) return false;
            int k = 0;
            for (int i = 0; i < target.Length; i++)
            {
                var t = target[i];
                if (!t || t.parent != parents[i] || t.gameObject.activeSelf != originalActive[i] || !SameScale(t.localScale, originalScales[i])) return false;
                bool changed = replayed != null && k < replayed.Length && replayed[k].Index == i;
                Vector3 p = changed ? replayed[k].Position : originalPositions[i];
                Quaternion q = changed ? replayed[k++].Rotation : expectedRestRotations[i];
                if (!SamePosition(t.localPosition, p) || !SamePoseRotation(t.localRotation, q)) return false;
            }
            return true;
        }

        // A completed capture can be parked while another pose is simulated. Its
        // parent constraints must be active when the next simulation clone is made.
        internal void HoldReplayParents(bool hold) => heldPreviewParents?.SetNativeEnabled(!hold);

        internal bool Show(int frame) => ShowAtWeight(frame, OriginalWeightIndex);

        bool CanReplayAt(int weightIndex) => Complete && Current() &&
            (Weights.Length == 0 ? weightIndex == -1 : weightIndex >= 0 && weightIndex < Weights.Length);

        internal bool ShowBeforeMotion(int weightIndex)
        {
            if (!CanReplayAt(weightIndex) || BeforeMotionAt(weightIndex) == null) return false;
            RestoreReplay();
            ReplayWeight(weightIndex);
            return true;
        }

        internal bool ShowAtWeight(int frame, int weightIndex)
        {
            if (frame < 0 || frame >= Frames.Count || !CanReplayAt(weightIndex)) return false;
            RestoreReplay();
            replayed = (JointChange[])Frames[frame].Changes.Clone();
            for (int i = 0; i < replayed.Length; i++)
            {
                var change = replayed[i]; var t = target[change.Index];
                t.SetLocalPositionAndRotation(change.Position, change.Rotation);
                // Store exactly what Unity retained after normalizing the quaternion.
                change.Position = t.localPosition; change.Rotation = t.localRotation;
                replayed[i] = change;
            }
            ReplayWeight(weightIndex);
            Displayed = frame;
            return true;
        }

        void ReplayWeight(int weightIndex)
        {
            if (weightIndex < 0) return;
            displayedWeight = Weights[weightIndex];
            originalSkin.SetBlendShapeWeight(shapeIndex, displayedWeight);
            foreach (var follow in followers)
            {
                follow.Displayed = follow.Values[weightIndex];
                follow.Preview.SetBlendShapeWeight(follow.Index, follow.Displayed);
            }
            shapeReplayed = true;
        }

        internal void RestoreReplay()
        {
            if (shapeReplayed && SameShape() && originalSkin.GetBlendShapeWeight(shapeIndex) == displayedWeight)
                originalSkin.SetBlendShapeWeight(shapeIndex, originalWeight);
            if (shapeReplayed)
                foreach (var follow in followers)
                    if (follow.Valid && follow.Preview.GetBlendShapeWeight(follow.Index) == follow.Displayed)
                        follow.Preview.SetBlendShapeWeight(follow.Index, follow.Initial);
            shapeReplayed = false;
            if (replayed != null)
                foreach (var c in replayed)
                {
                    var t = target[c.Index];
                    if (!t || t.parent != parents[c.Index]) continue;
                    var p = t.localPosition;
                    var rest = originalPositions[c.Index];
                    if (p.x == c.Position.x) p.x = rest.x;
                    if (p.y == c.Position.y) p.y = rest.y;
                    if (p.z == c.Position.z) p.z = rest.z;
                    t.localPosition = p;
                    if (SameRotation(t.localRotation, c.Rotation))
                    {
                        t.localRotation = originalRotations[c.Index];
                        // Unity may normalize an imported rotation on write. Compare future reads
                        // against this writeback, but always restore from the original rotation.
                        expectedRestRotations[c.Index] = t.localRotation;
                    }
                }
            replayed = null; Displayed = -1;
        }

        void EndSimulation()
        {
            physics?.Dispose(); physics = null;
            // Destroy our clone first so callbacks cannot register removals on the next manager.
            if (clone) Object.DestroyImmediate(clone);
            for (int i = managers.Count - 1; i >= 0; i--)
            {
                var m = managers[i];
                if (!m) continue;
                var type = m.GetType();
                var slot = type.GetField("Inst", SdkFlags);
                try
                {
                    if (ReferenceEquals(slot.GetValue(null), m)) type.GetMethod("Dispose", SdkFlags, null, Type.EmptyTypes, null)?.Invoke(m, null);
                }
                catch (Exception ex) { Debug.LogWarning("释放临时动骨管理器时：" + ex.GetBaseException().Message); }
                finally
                {
                    if (ReferenceEquals(slot.GetValue(null), m)) slot.SetValue(null, null);
                    Object.DestroyImmediate(m.gameObject);
                }
            }
            managers.Clear();
            if (simulation.IsValid()) EditorSceneManager.ClosePreviewScene(simulation);
            simulation = default; simulated = null;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            cancellation.Cancel();
            // A background scan has already copied its vertices and uses no Unity objects.
            if (pending != null) pending.ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            cancellation.Dispose();
            try { RestoreReplay(); }
            finally
            {
                heldPreviewParents?.SetNativeEnabled(true);
                heldPreviewParents = null;
                EndSimulation();
            }
        }
    }
}
