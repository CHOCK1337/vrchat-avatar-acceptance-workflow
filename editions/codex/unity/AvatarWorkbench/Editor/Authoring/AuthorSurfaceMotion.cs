using System;
using System.Collections.Generic;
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
        readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        Scene simulation;
        GameObject clone;
        WorkbenchPhysicsPreview physics;
        Renderer a, b;
        Transform chain, group;
        Transform[] target, simulated, parents;
        Vector3[] originalPositions, originalScales;
        Quaternion[] originalRotations, expectedRestRotations;
        bool[] originalActive;
        Task<AuthorSurfaceIntersection.Result> pending;
        JointChange[] captured, replayed;
        int warmup;
        internal MotionEvidence FirstEvidence { get; private set; }
        internal MotionEvidence SecondEvidence { get; private set; }
        internal int RegisteredChains { get; private set; }
        bool disposed;

        internal int Warmed => warmup;
        internal bool Complete => Frames.Count == FrameCount;
        internal int Displayed { get; private set; } = -1;
        internal int Worst { get; private set; } = -1;
        internal int FirstCrossing { get; private set; } = -1;

        internal AuthorSurfaceMotion(GameObject root, Renderer first, int firstSlot, Renderer second, int secondSlot, Transform firstChain, Transform accessoryRoot = null)
        {
            originalA = first; originalB = second; originalChain = firstChain; slotA = firstSlot; slotB = secondSlot;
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
                var contactType = RequireAvailable("VRC.Dynamics.ContactManager");
                var physicsType = RequireAvailable("VRC.Dynamics.PhysBoneManager");
                simulation = EditorSceneManager.NewPreviewScene();
                var holder = new GameObject("AWB Motion") { hideFlags = HideFlags.HideAndDontSave };
                SceneManager.MoveGameObjectToScene(holder, simulation);
                clone = Object.Instantiate(root, holder.transform, false);
                // SDK ReEstablishPhysBoneRoot uses transform.root when registering each chain.
                clone.transform.SetParent(null, true);
                Object.DestroyImmediate(holder);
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
                    originalScales[i] = dst.localScale = src.localScale;
                    originalActive[i] = src.gameObject.activeSelf; parents[i] = src.parent;
                }
                expectedRestRotations = (Quaternion[])originalRotations.Clone();
                a = CopyOf(first, ids); b = CopyOf(second, ids);
                chain = firstChain ? simulated[ids[firstChain]] : null;
                group = accessoryRoot ? simulated[ids[accessoryRoot]] : null;
                AuthorSurfaceIntersection.MotionBones(a, slotA, b, slotB, chain, out var left, out var right);
                FirstEvidence = new MotionEvidence(clone.transform, left, a);
                SecondEvidence = new MotionEvidence(clone.transform, right, b);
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
                        if (Mathf.Abs(now[j] - reference[i][j]) <= .00001f) continue;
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

        // q and -q represent the very same rotation. Do not tolerate an actual manual edit.
        static bool SameRotation(Quaternion a, Quaternion b) => a.Equals(b) ||
            (a.x == -b.x && a.y == -b.y && a.z == -b.z && a.w == -b.w);

        internal static Vector3 Offset(int i) => new Vector3(.075f * Mathf.Sin(.33f * i), 0, .025f * Mathf.Sin(.27f * i));

        // At most one SDK step or one completed background result is consumed per editor update.
        internal void Tick()
        {
            if (disposed || Complete) return;
            if (pending != null)
            {
                if (!pending.IsCompleted) return;
                int i = Frames.Count;
                var result = pending.GetAwaiter().GetResult();
                Frames.Add(new Frame { Result = result, Changes = captured });
                pending = null; captured = null;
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
            pending = AuthorSurfaceIntersection.CheckMotionAsync(a, slotA, b, slotB, chain, cancellation.Token, group);
        }

        internal bool Current()
        {
            if (disposed || target == null || !originalA || !originalB || (!ReferenceEquals(originalChain, null) && !originalChain)) return false;
            int k = 0;
            for (int i = 0; i < target.Length; i++)
            {
                var t = target[i];
                if (!t || t.parent != parents[i] || t.gameObject.activeSelf != originalActive[i] || !t.localScale.Equals(originalScales[i])) return false;
                bool changed = replayed != null && k < replayed.Length && replayed[k].Index == i;
                Vector3 p = changed ? replayed[k].Position : originalPositions[i];
                Quaternion q = changed ? replayed[k++].Rotation : expectedRestRotations[i];
                if (!t.localPosition.Equals(p) || !SameRotation(t.localRotation, q)) return false;
            }
            return true;
        }

        internal bool Show(int frame)
        {
            if (!Complete || frame < 0 || frame >= Frames.Count || !Current()) return false;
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
            Displayed = frame;
            return true;
        }

        internal void RestoreReplay()
        {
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
            RestoreReplay();
            EndSimulation();
        }
    }
}
