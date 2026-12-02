using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal sealed class AuthorLiningFit : IDisposable
    {
        static readonly float[] Spreads = { .085f, .135f, .185f };
        static readonly float[] Amounts = { .007f, .014f, .023f, .035f };
        const int Directions = 9;
        const int MaxMotionRestorations = 4;

        readonly SkinnedMeshRenderer lining;
        readonly Renderer[] layers;
        readonly GameObject actor;
        readonly Mesh source, trial;
        readonly float[] shapeWeights;
        readonly Vector3[] basis, points, centers;
        readonly Matrix4x4[] inverse;
        readonly AuthorMeshFold.Snapshot meshSnapshot;
        readonly AuthorSurfaceIntersection.CountFrame[] contacts;
        readonly AuthorSurfaceIntersection.EditedContactFrame[] self;
        readonly Action<int> pose;
        readonly Func<int> exposure;
        readonly Vector3 inward, right, up;
        readonly float reach;
        readonly int selectedPose;
        readonly long[][] baseline;
        readonly string shapeName;
        readonly int[] motionPoses;
        readonly AuthorSurfaceMotion[] replays;
        readonly List<int> motionOrder;
        readonly List<(int Visible, Vector3[] Delta)> options = new List<(int, Vector3[])>();
        Mesh motionMesh;
        Vector3[] motionDelta, motionPoints;
        bool[][] motionFaces;
        AuthorFitContactRollback rollback;
        int capturedPoses, option, checkedFrames, motionVisible, restorations;

        internal int Total => Directions * Amounts.Length * Spreads.Length;
        internal int Attempt { get; private set; }
        internal int Before { get; }
        internal int After { get; private set; }
        internal Vector3[] Winner { get; private set; }
        internal bool Finished { get; private set; }
        internal long[][] Baseline => baseline;
        internal int MotionFrames => motionPoses.Length * AuthorSurfaceMotion.FrameCount;
        internal int CheckedFrames => checkedFrames;
        internal int RejectedMotion => option;
        internal int RestoredVertices { get; private set; }
        internal string MotionFailure { get; private set; }
        internal string MotionProgress => capturedPoses < motionPoses.Length
            ? $"采集动骨姿势 {capturedPoses + 1}/{motionPoses.Length}"
            : $"复核第 {option + 1} 个方案的动骨 {CheckedFrames}/{MotionFrames} 帧" +
                (RestoredVertices == 0 ? "" : $" · 已保留 {RestoredVertices} 个原顶点");

        internal AuthorLiningFit(SkinnedMeshRenderer lining, Renderer[] layers, Animator rig, Action<int> pose,
            int selectedPose, Vector3[] visibleContacts, Vector3 eye, int visibleCount, Func<int> exposure, string shapeName)
        {
            this.lining = lining;
            this.layers = layers;
            this.pose = pose;
            this.selectedPose = selectedPose;
            this.exposure = exposure;
            this.shapeName = shapeName;
            actor = rig.gameObject;
            var physics = AuthorBridge.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            bool moving = physics != null && actor.GetComponentsInChildren(physics).OfType<Behaviour>().Any(p => p.isActiveAndEnabled);
            motionPoses = moving ? new[] { 1, 3, selectedPose }.Distinct().ToArray() : Array.Empty<int>();
            replays = new AuthorSurfaceMotion[motionPoses.Length];
            motionOrder = Enumerable.Range(0, MotionFrames).ToList();
            source = lining.sharedMesh;
            shapeWeights = AuthorFitLimbClearance.ShapeWeights(lining);
            basis = source.vertices;
            meshSnapshot = AuthorMeshFold.Capture(source);
            right = rig.transform.right;
            up = rig.transform.up;
            reach = Vector3.Distance(rig.GetBoneTransform(HumanBodyBones.Head).position,
                rig.GetBoneTransform(HumanBodyBones.Hips).position);
            if (!(reach > 0) || visibleContacts.Length == 0)
                throw new InvalidOperationException("当前框选缺少可试修的内层表面。");

            var center = Mean(visibleContacts);
            inward = (center - eye).normalized;
            centers = visibleContacts.GroupBy(point => Vector3.Dot(point - center, right) >= 0)
                .Select(Mean).ToArray();
            pose(selectedPose);
            points = AuthorFitLocalPatch.PosedVertices(lining);
            inverse = AuthorFitClearance.SkinInverses(lining);
            int count = AuthorFitBuiltReview.PoseNames.Length;
            contacts = new AuthorSurfaceIntersection.CountFrame[count];
            self = new AuthorSurfaceIntersection.EditedContactFrame[count];
            baseline = new long[count][];
            try
            {
                for (int index = 0; index < count; index++)
                {
                    pose(index);
                    contacts[index] = new AuthorSurfaceIntersection.CountFrame(lining, layers);
                    self[index] = new AuthorSurfaceIntersection.EditedContactFrame(lining);
                    baseline[index] = AuthorFitLocalPatch.Read(contacts[index].CaptureMoving(), layers.Length);
                }
            }
            finally { pose(selectedPose); }
            trial = Object.Instantiate(source);
            Before = After = visibleCount;
        }

        static Vector3 Mean(IEnumerable<Vector3> points)
        {
            var sum = Vector3.zero;
            int count = 0;
            foreach (var point in points) { sum += point; count++; }
            return sum / count;
        }

        Vector3[] Offset(int option)
        {
            float amount = Amounts[option % Amounts.Length] * reach;
            option /= Amounts.Length;
            float radius = Spreads[option % Spreads.Length] * reach;
            int direction = option / Spreads.Length;
            var towardFirst = centers.Length == 1 || Vector3.Dot(centers[1] - centers[0], right) < 0 ? right : -right;
            var first = Vectors(towardFirst)[direction].normalized;
            var second = Vectors(-towardFirst)[direction].normalized;
            var delta = new Vector3[points.Length];
            for (int i = 0; i < delta.Length; i++)
            {
                float distance = (points[i] - centers[0]).sqrMagnitude;
                bool useSecond = centers.Length > 1 && (points[i] - centers[1]).sqrMagnitude < distance;
                if (useSecond) distance = (points[i] - centers[1]).sqrMagnitude;
                float falloff = Mathf.Clamp01(1 - distance / (radius * radius));
                delta[i] = inverse[i].MultiplyVector((useSecond ? second : first) * (amount * falloff * falloff));
            }
            return delta;

            Vector3[] Vectors(Vector3 side) => new[] {
                inward, -up, up, side, -side, inward-up, inward+up, inward+side, inward-side
            };
        }

        internal void Advance()
        {
            if (Finished) return;
            if (Attempt < Total)
            {
                TryFixedPoses();
                if (Attempt < Total || Finished) return;
                options.Sort((a, b) => a.Visible.CompareTo(b.Visible));
                Finished = options.Count == 0;
                return;
            }
            if (capturedPoses < replays.Length)
            {
                CaptureMotion();
                return;
            }
            TryMotionFrame();
        }

        void SetMesh(Mesh mesh)
        {
            lining.sharedMesh = mesh;
            AuthorFitLimbClearance.RestoreWeights(lining, shapeWeights);
        }

        void TryFixedPoses()
        {
            var delta = Offset(Attempt++);
            var visible = FixedScore(delta, MotionFrames == 0 ? After : Before);
            if (!visible.HasValue) return;
            if (MotionFrames > 0)
            {
                options.Add((visible.Value, delta));
                return;
            }
            Winner = delta;
            After = visible.Value;
            Finished = After == 0;
        }

        int? FixedScore(Vector3[] delta, int previous)
        {
            var proposed = basis.Select((p, i) => p + delta[i]).ToArray();
            trial.vertices = proposed;
            trial.RecalculateBounds();
            SetMesh(trial);
            try
            {
                pose(selectedPose);
                int remaining = exposure();
                if (remaining >= previous ||
                    AuthorToeCoverageQuality.Check(source, delta, shapeWeights).NeedsReview) return null;
                var faces = AuthorSurfaceIntersection.EditedContactFrame.ChangedFaces(meshSnapshot, proposed);
                for (int sample = 0; sample < contacts.Length; sample++)
                {
                    pose(sample);
                    var counts = contacts[sample].CaptureMoving();
                    for (int layer = 0; layer < baseline[sample].Length; layer++)
                        if (counts(layer, baseline[sample][layer] + 1) > baseline[sample][layer]) return null;
                    if (!self[sample].Preserves(lining, faces)) return null;
                }
                return remaining;
            }
            finally
            {
                SetMesh(source);
                pose(selectedPose);
            }
        }

        void CaptureMotion()
        {
            if (replays[capturedPoses] == null)
            {
                pose(motionPoses[capturedPoses]);
                replays[capturedPoses] = new AuthorSurfaceMotion(actor, lining, -1, layers[0], -1, null);
            }
            var replay = replays[capturedPoses];
            replay.Tick();
            if (!replay.Complete) return;
            replay.HoldReplayParents(false);
            capturedPoses++;
        }

        void TryMotionFrame()
        {
            if (!motionMesh)
            {
                if (motionDelta == null)
                {
                    var candidate = options[option];
                    motionDelta = candidate.Delta;
                    motionVisible = candidate.Visible;
                }
                motionMesh = Object.Instantiate(source);
                motionMesh.AddBlendShapeFrame(shapeName, 100f, motionDelta, null, null);
                motionPoints = basis.Select((p, i) => p + motionDelta[i]).ToArray();
                motionFaces = AuthorSurfaceIntersection.EditedContactFrame.ChangedFaces(meshSnapshot, motionPoints);
            }
            int sample = motionOrder[checkedFrames];
            int index = sample / AuthorSurfaceMotion.FrameCount;
            int frame = sample % AuthorSurfaceMotion.FrameCount;
            var replay = replays[index];
            replay.HoldReplayParents(true);
            string regression;
            bool anchored;
            try
            {
                pose(motionPoses[index]);
                if (!replay.Show(frame))
                    throw new InvalidOperationException("动骨构建预览已变动，无法重放，请重新框选。");
                regression = FirstMotionRegression(out anchored);
            }
            finally
            {
                SetMesh(source);
                try { replay.RestoreReplay(); }
                finally { replay.HoldReplayParents(false); }
            }
            if (regression != null)
            {
                MotionFailure = $"{AuthorFitBuiltReview.PoseNames[motionPoses[index]]}第 {frame + 1} 帧，{regression}";
                if (checkedFrames > 0)
                {
                    // Resume with the failing frame and its following frames. After changing
                    // geometry every frame still needs to pass, including the earlier ones.
                    var passed = motionOrder.GetRange(0, checkedFrames);
                    motionOrder.RemoveRange(0, checkedFrames);
                    motionOrder.AddRange(passed);
                }
                Object.DestroyImmediate(motionMesh);
                motionMesh = null;
                checkedFrames = 0;
                if (anchored && RestoreMotionContacts()) return;
                motionDelta = null;
                rollback = null;
                RestoredVertices = restorations = 0;
                option++;
                Finished = option == options.Count;
            }
            else if (++checkedFrames == MotionFrames)
            {
                Winner = motionDelta;
                After = motionVisible;
                Finished = true;
            }
        }

        bool RestoreMotionContacts()
        {
            var positions = rollback.Restore(motionPoints, out int restored);
            if (restored == 0) return false;
            var delta = motionDelta.Select((d, i) => positions[i].Equals(basis[i]) ? Vector3.zero : d).ToArray();
            var remaining = FixedScore(delta, Before);
            if (!remaining.HasValue) return false;
            motionDelta = delta;
            motionVisible = remaining.Value;
            RestoredVertices += restored;
            restorations++;
            return true;
        }

        void SetMotionMesh()
        {
            SetMesh(motionMesh);
            lining.SetBlendShapeWeight(motionMesh.GetBlendShapeIndex(shapeName), 100f);
        }

        string FirstMotionRegression(out bool anchored)
        {
            anchored = false;
            var sameLayer = new AuthorSurfaceIntersection.EditedContactFrame(lining, motionFaces);
            var neighboring = new AuthorSurfaceIntersection.CountFrame(lining, layers);
            var before = neighboring.CaptureMoving();
            SetMotionMesh();
            if (!sameLayer.Preserves(lining, motionFaces))
            {
                if (restorations < MaxMotionRestorations)
                {
                    rollback ??= new AuthorFitContactRollback(basis, meshSnapshot.Indices);
                    var revised = new AuthorSurfaceIntersection.EditedContactFrame(lining, motionFaces);
                    anchored = rollback.Protect(sameLayer.ContactsByFace(motionFaces), revised.ContactsByFace(motionFaces));
                }
                return $"{lining.name} 自身交面增加";
            }
            var after = neighboring.CaptureMoving();
            for (int i = 0; i < layers.Length; i++)
            {
                long limit = before(i, long.MaxValue);
                if (after(i, limit + 1) <= limit) continue;
                if (restorations < MaxMotionRestorations)
                {
                    rollback ??= new AuthorFitContactRollback(basis, meshSnapshot.Indices);
                    var revised = AuthorSurfaceIntersection.ContactCountsByFace(lining, layers[i]);
                    SetMesh(source);
                    var initial = AuthorSurfaceIntersection.ContactCountsByFace(lining, layers[i]);
                    anchored = rollback.Protect(initial, revised, face => motionFaces[face.Slot][face.Triangle]);
                }
                return $"{layers[i].name} 与 {lining.name} 的交面增加";
            }
            return null;
        }

        public void Dispose()
        {
            foreach (var replay in replays) replay?.Dispose();
            if (motionMesh) Object.DestroyImmediate(motionMesh);
            if (trial) Object.DestroyImmediate(trial);
        }
    }
}
