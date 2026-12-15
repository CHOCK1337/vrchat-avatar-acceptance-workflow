
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    // A piece with one verified limb anchor can be moved coherently with all of its authored shape frames.
    internal static partial class AuthorFitLimbClearance
    {
        static readonly (HumanBodyBones start, HumanBodyBones end)[] LimbSegments =
        {
            (HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg),
            (HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot),
            (HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg),
            (HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot),
            (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm),
            (HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand),
            (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm),
            (HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand),
        };

        static readonly float[] RadialSteps = { 0f, .1f, .2f, .32f, .42f };

        internal sealed class Result
        {
            internal Mesh Mesh, ProcessedMesh;
            internal long[] Counts;
            internal int Segments, BlendedLimbs;
        }

        internal readonly struct Segment
        {
            internal readonly int Slot, EndSlot;
            internal readonly HumanBodyBones Role;
            internal readonly Vector3 Origin, Axis;
            internal readonly float Length;
            internal Segment(int slot, Vector3 origin, Vector3 axis, int endSlot = -1,
                HumanBodyBones role = HumanBodyBones.LastBone)
            {
                Slot = slot;
                EndSlot = endSlot;
                Role = role;
                Origin = origin;
                Axis = axis.normalized;
                Length = axis.magnitude;
            }
        }

        internal readonly struct Adjustment
        {
            internal readonly float Expansion;
            internal readonly Vector3 Shift;
            internal Adjustment(float expansion, Vector3 shift)
            {
                Expansion = expansion;
                Shift = shift;
            }

            internal bool Active => Expansion != 0f || Shift != Vector3.zero;
        }

        internal static Result Fit(Animator rig, SkinnedMeshRenderer raw, SkinnedMeshRenderer body,
            SkinnedMeshRenderer built, SkinnedMeshRenderer builtBody, Renderer[] layers, Action<int> pose, long[] baseline, Action checkpoint)
        {
            var source = raw.sharedMesh;
            var processed = built.sharedMesh;
            if (!source.isReadable || !processed.isReadable || !SameShapeFrames(source, processed))
                return null;
            var segments = FindSegments(rig, raw, source.bindposes);
            if (segments.Length == 0) return null;
            var vertices = source.vertices;
            var primary = PrimarySegments(source, segments);
            var faces = source.triangles;
            var owners = Owners(vertices, faces, primary);
            MixedLimbEnvelope mixed = null;
            if (!owners.Any(i => i >= 0))
            {
                if (!MixedLimbEnvelope.SameSurface(source, processed, vertices)) return null;
                mixed = MixedLimbEnvelope.Capture(source, segments, primary, owners);
                if (mixed == null) return null;
            }
            var hips = rig.GetBoneTransform(HumanBodyBones.Hips);
            var head = rig.GetBoneTransform(HumanBodyBones.Head);
            if (!hips || !head) return null;
            float shiftDistance = raw.transform.InverseTransformVector(head.position - hips.position).magnitude * .035f;
            if (!(shiftDistance > 0f) || !float.IsFinite(shiftDistance)) return null;

            var rawWeights = ShapeWeights(raw);
            var builtWeights = ShapeWeights(built);
            var snapshot = AuthorMeshFold.Capture(source);
            var opponents = new Renderer[] { builtBody }.Concat(layers).ToArray();
            var frames = new AuthorSurfaceIntersection.CountFrame[baseline.Length];
            var layerCounts = new long[baseline.Length, layers.Length];
            for (int i = 0; i < baseline.Length; i++)
            {
                checkpoint?.Invoke();
                pose(i);
                frames[i] = new AuthorSurfaceIntersection.CountFrame(built, opponents);
                if (layers.Length == 0) continue;
                var count = frames[i].CaptureMoving();
                for (int j = 0; j < layers.Length; j++) layerCounts[i, j] = count(j + 1, long.MaxValue);
            }
            var rawPoses = AuthorFitClearance.PrepareAuthored(rig, raw, body);
            var rawBaseline = rawPoses.Measure();
            var rawProbe = Object.Instantiate(source);
            var builtProbe = Object.Instantiate(processed);
            var adjustments = new Adjustment[segments.Length];
            var current = baseline;
            var capturedTrials = new Func<int, long, long>[baseline.Length];

            long[] MeasureBuilt(long[] floor, out bool crossedLayer)
            {
                crossedLayer = false;
                RestoreWeights(built, builtWeights);
                var counts = MeasureImprovement(floor, current.Sum(), (p, limit) =>
                {
                    pose(p);
                    capturedTrials[p] = frames[p].CaptureMoving();
                    return capturedTrials[p](0, limit);
                });
                if (counts == null) return null;
                for (int p = 0; p < counts.Length; p++)
                    for (int j = 0; j < layers.Length; j++)
                    {
                        long rejectAt = layerCounts[p, j] + 1;
                        if (capturedTrials[p](j + 1, rejectAt) < rejectAt) continue;
                        crossedLayer = true;
                        return null;
                    }
                return counts;
            }

            bool PreservesAuthored()
            {
                raw.sharedMesh = rawProbe;
                try
                {
                    RestoreWeights(raw, rawWeights);
                    return !rawPoses.Measure().Where((n, index) => n > rawBaseline[index]).Any();
                }
                finally
                {
                    raw.sharedMesh = source;
                    RestoreWeights(raw, rawWeights);
                }
            }

            try
            {
                built.sharedMesh = builtProbe;
                for (int i = 0; i < segments.Length && current.Any(n => n != 0); i++)
                {
                    if (!owners.Contains(i)) continue;
                    var floor = current;
                    var winner = default(Adjustment);
                    bool TryOption(Adjustment option)
                    {
                        checkpoint?.Invoke();
                        adjustments[i] = option;
                        Apply(processed, builtProbe, segments, owners, adjustments, false);
                        var counts = MeasureBuilt(floor, out bool crossedLayer);
                        if (counts == null) return crossedLayer;
                        Apply(source, rawProbe, segments, owners, adjustments, false);
                        var fold = AuthorMeshFold.Compare(snapshot, rawProbe);
                        if (fold.Collapsed + fold.Turned != 0 || !PreservesAuthored()) return false;
                        winner = option;
                        current = counts;
                        return false;
                    }
                    foreach (var option in Options(segments[i], shiftDistance))
                    {
                        if (TryOption(option))
                        {
                            var along = segments[i].Axis * shiftDistance;
                            TryOption(new Adjustment(option.Expansion, option.Shift + along));
                            TryOption(new Adjustment(option.Expansion, option.Shift - along));
                        }
                        if (current.All(n => n == 0)) break;
                    }
                    adjustments[i] = winner;
                }
                int changed = adjustments.Count(a => a.Active);
                if (changed == 0)
                {
                    if (mixed == null)
                    {
                        if (!MixedLimbEnvelope.SameSurface(source, processed, vertices)) return null;
                        mixed = MixedLimbEnvelope.Capture(source, segments, primary, owners);
                    }
                    if (mixed == null) return null;
                    Vector3[] winner = null;
                    var builtSnapshot = AuthorMeshFold.Capture(processed);
                    builtProbe.vertices = vertices;
                    var islandBaseline = new long[baseline.Length][];
                    for (int p = 0; p < islandBaseline.Length; p++)
                    {
                        checkpoint?.Invoke();
                        pose(p);
                        islandBaseline[p] = mixed.Contacts?.Measure(built);
                    }
                    var reserves = mixed.HasOpposingLimb ? new[] { 1f, .75f, .5f, 0f } : new[] { 0f };
                    foreach (float reserve in reserves)
                    foreach (var width in new[] { (.18f, .28f), (.25f, .42f), (.35f, .55f) })
                    {
                        checkpoint?.Invoke();
                        var trial = mixed.Propose(vertices, width.Item1, width.Item2, reserve);
                        builtProbe.vertices = trial;
                        var counts = MeasureBuilt(baseline, out _);
                        if (counts == null || !AuthorFitClearance.Safe(builtSnapshot, builtProbe, trial, faces)) continue;
                        bool keepsIslands = true;
                        if (mixed.Contacts != null)
                        {
                            for (int p = 0; p < islandBaseline.Length && keepsIslands; p++)
                            {
                                pose(p);
                                keepsIslands = mixed.Contacts.Preserves(built, islandBaseline[p]);
                            }
                        }
                        if (!keepsIslands) continue;
                        rawProbe.vertices = trial;
                        if (!AuthorFitClearance.Safe(snapshot, rawProbe, trial, faces) || !PreservesAuthored()) continue;
                        winner = trial;
                        current = counts;
                    }
                    if (winner == null) return null;
                    foreach (var probe in new[] { rawProbe, builtProbe })
                    {
                        probe.vertices = winner;
                        AuthorFitShading.Transport(probe, vertices, winner, faces);
                        probe.RecalculateBounds();
                    }
                }
                else
                {
                    Apply(source, rawProbe, segments, owners, adjustments, true);
                    Apply(processed, builtProbe, segments, owners, adjustments, true);
                }
                rawProbe.name = source.name;
                rawProbe.hideFlags = source.hideFlags;
                var result = new Result { Mesh = rawProbe, ProcessedMesh = builtProbe, Counts = current,
                    Segments = changed, BlendedLimbs = changed == 0 ? mixed.LimbCount : 0 };
                rawProbe = null;
                builtProbe = null;
                return result;
            }
            finally
            {
                built.sharedMesh = processed;
                RestoreWeights(built, builtWeights);
                pose(0);
                if (rawProbe) Object.DestroyImmediate(rawProbe);
                if (builtProbe) Object.DestroyImmediate(builtProbe);
            }
        }

        // Coarse alignment can expose a small contact patch that is cheaper and safer to move locally.
        // The approved coarse pair remains usable if any of the additional checks reject the fine trial.
        internal static bool Refine(Result coarse, AuthorMeshFold.Snapshot original,
            Animator authoredRig, SkinnedMeshRenderer raw, SkinnedMeshRenderer rawBody,
            Animator builtRig, SkinnedMeshRenderer built, SkinnedMeshRenderer body,
            Renderer[] neighbours, Action<int> pose, Action checkpoint)
        {
            if (coarse.Counts.All(n => n == 0)) return false;
            var coarseGeometry = AuthorMeshFold.Capture(coarse.Mesh);
            if (!AuthorMeshFold.SameGeometry(coarseGeometry, coarse.ProcessedMesh)) return false;

            var rawMesh = raw.sharedMesh;
            var builtMesh = built.sharedMesh;
            var rawWeights = ShapeWeights(raw);
            var builtWeights = ShapeWeights(built);
            var builtBounds = built.localBounds;
            var trial = Object.Instantiate(coarse.ProcessedMesh);
            Mesh rawTrial = null;
            long[] acceptedCounts = null;

            void EachPose(Action sample)
            {
                try
                {
                    for (int i = 0; i < coarse.Counts.Length; i++) { pose(i); sample(); }
                }
                finally { pose(0); }
            }

            try
            {
                built.sharedMesh = trial;
                RestoreWeights(built, builtWeights);
                var repair = AuthorFitClearance.Repair(builtRig, built, body, checkpoint, EachPose);
                if (repair.Steps == 0) return false;
                var points = trial.vertices;
                var faces = original.Indices.SelectMany(slot => slot).ToArray();
                if (!AuthorFitClearance.Safe(original, trial, points, faces)) return false;

                var counts = new long[coarse.Counts.Length];
                var opponents = new Renderer[] { body }.Concat(neighbours).ToArray();
                for (int i = 0; i < counts.Length; i++)
                {
                    checkpoint?.Invoke();
                    pose(i);
                    var frame = new AuthorSurfaceIntersection.CountFrame(built, opponents);
                    built.sharedMesh = coarse.ProcessedMesh;
                    RestoreWeights(built, builtWeights);
                    var before = frame.CaptureMoving();
                    built.sharedMesh = trial;
                    RestoreWeights(built, builtWeights);
                    var after = frame.CaptureMoving();
                    counts[i] = after(0, coarse.Counts[i] + 1);
                    if (counts[i] > coarse.Counts[i]) return false;
                    for (int j = 1; j < opponents.Length; j++)
                    {
                        long firstIncrease = before(j, long.MaxValue) + 1;
                        if (after(j, firstIncrease) >= firstIncrease) return false;
                    }
                }
                if (counts.Sum() >= coarse.Counts.Sum()) return false;

                raw.sharedMesh = coarse.Mesh;
                RestoreWeights(raw, rawWeights);
                var authored = AuthorFitClearance.PrepareAuthored(authoredRig, raw, rawBody);
                var authoredBefore = authored.Measure(checkpoint);
                rawTrial = Object.Instantiate(coarse.Mesh);
                rawTrial.vertices = points;
                if (!AuthorFitClearance.Safe(original, rawTrial, points, faces)) return false;
                raw.sharedMesh = rawTrial;
                RestoreWeights(raw, rawWeights);
                var authoredAfter = authored.Measure(checkpoint);
                if (authoredAfter.Where((n, i) => n > authoredBefore[i]).Any()) return false;

                AuthorFitShading.Transport(rawTrial, coarseGeometry.Positions, points, faces);
                rawTrial.RecalculateBounds();
                rawTrial.name = coarse.Mesh.name;
                rawTrial.hideFlags = coarse.Mesh.hideFlags;
                trial.name = coarse.ProcessedMesh.name;
                trial.hideFlags = coarse.ProcessedMesh.hideFlags;
                acceptedCounts = counts;
            }
            finally
            {
                raw.sharedMesh = rawMesh;
                RestoreWeights(raw, rawWeights);
                built.sharedMesh = builtMesh;
                built.localBounds = builtBounds;
                RestoreWeights(built, builtWeights);
                pose(0);
                if (acceptedCounts == null)
                {
                    if (rawTrial) Object.DestroyImmediate(rawTrial);
                    Object.DestroyImmediate(trial);
                }
            }

            Object.DestroyImmediate(coarse.Mesh);
            Object.DestroyImmediate(coarse.ProcessedMesh);
            coarse.Mesh = rawTrial;
            coarse.ProcessedMesh = trial;
            coarse.Counts = acceptedCounts;
            return true;
        }

        internal static long[] MeasureImprovement(long[] floor, long best, Func<int, long, long> measure)
        {
            var counts = new long[floor.Length];
            long total = 0;
            for (int i = 0; i < counts.Length; i++)
            {
                long rejectAt = Math.Min(floor[i], best - total - 1) + 1;
                long count = measure(i, rejectAt);
                if (count >= rejectAt) return null;
                total += count;
                counts[i] = count;
            }
            return counts;
        }

        static IEnumerable<Adjustment> Options(Segment segment, float shiftDistance)
        {
            var x = Vector3.ProjectOnPlane(Vector3.right, segment.Axis).normalized;
            if (x.sqrMagnitude < .1f) x = Vector3.ProjectOnPlane(Vector3.forward, segment.Axis).normalized;
            var y = Vector3.Cross(segment.Axis, x).normalized;
            yield return new Adjustment(0f, shiftDistance * segment.Axis);
            yield return new Adjustment(0f, -shiftDistance * segment.Axis);
            foreach (float expansion in RadialSteps)
            {
                if (expansion > 0f) yield return new Adjustment(expansion, Vector3.zero);
                for (int step = 0; step < 8; step++)
                {
                    float angle = step * Mathf.PI / 4f;
                    yield return new Adjustment(expansion, shiftDistance * (Mathf.Cos(angle) * x + Mathf.Sin(angle) * y));
                }
            }
        }

        static Segment[] FindSegments(Animator rig, SkinnedMeshRenderer raw, Matrix4x4[] bind)
        {
            var bones = raw.bones;
            if (bind.Length != bones.Length) return Array.Empty<Segment>();
            var segments = new List<Segment>();
            foreach (var (start, end) in LimbSegments)
            {
                var joint = rig.GetBoneTransform(start);
                var child = rig.GetBoneTransform(end);
                if (!joint || !child || !child.IsChildOf(joint)) continue;
                int slot = Array.IndexOf(bones, joint);
                if (slot < 0 || Array.LastIndexOf(bones, joint) != slot || Mathf.Abs(bind[slot].determinant) <= Mathf.Epsilon) continue;
                var toMesh = bind[slot].inverse;
                Vector3 axis = toMesh.MultiplyVector(joint.InverseTransformPoint(child.position));
                if (!(axis.sqrMagnitude > 1e-14f) || !float.IsFinite(axis.sqrMagnitude)) continue;
                segments.Add(new Segment(slot, toMesh.MultiplyPoint3x4(Vector3.zero), axis, Array.IndexOf(bones, child), start));
            }
            return segments.ToArray();
        }

        static int[] PrimarySegments(Mesh mesh, Segment[] segments)
        {
            var weights = mesh.GetAllBoneWeights();
            var counts = mesh.GetBonesPerVertex();
            var slotMap = segments.Select((segment, index) => (segment.Slot, index)).ToDictionary(m => m.Slot, m => m.index);
            var result = new int[mesh.vertexCount];
            int cursor = 0;
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = -1;
                float strongest = .75f;
                int end = cursor + counts[i];
                for (; cursor < end; cursor++)
                {
                    var w = weights[cursor];
                    if (w.weight < strongest || !slotMap.TryGetValue(w.boneIndex, out var anchor)) continue;
                    strongest = w.weight;
                    result[i] = anchor;
                }
            }
            return result;
        }

        internal static int[][] WeldedIslands(Vector3[] vertices, int[] faces)
        {
            var shared = new Dictionary<Vector3, int>();
            var parents = new int[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                if (!shared.TryGetValue(vertices[i], out int root)) shared.Add(vertices[i], root = i);
                parents[i] = root;
            }

            int Root(int i)
            {
                while (parents[i] != i)
                {
                    parents[i] = parents[parents[i]];
                    i = parents[i];
                }
                return i;
            }

            var used = new bool[vertices.Length];
            for (int i = 0; i < faces.Length; i += 3)
            {
                int a = faces[i], b = faces[i + 1], c = faces[i + 2];
                used[a] = used[b] = used[c] = true;
                int first = Root(a);
                parents[Root(b)] = first;
                parents[Root(c)] = first;
            }
            return Enumerable.Range(0, vertices.Length).Where(i => used[i]).GroupBy(Root)
                .Select(group => group.ToArray()).ToArray();
        }

        internal static int[] Owners(Vector3[] vertices, int[] faces, int[] primary)
        {
            var owners = Enumerable.Repeat(-1, vertices.Length).ToArray();
            foreach (var island in WeldedIslands(vertices, faces))
            {
                var leading = island.GroupBy(i => primary[i]).OrderByDescending(g => g.Count()).First();
                if (leading.Key < 0 || leading.Count() < island.Length * .95f) continue;
                foreach (int vertex in island) owners[vertex] = leading.Key;
            }
            return owners;
        }

        internal static void Apply(Mesh source, Mesh target, Segment[] segments, int[] owner, Adjustment[] pose, bool shading)
        {
            var points = source.vertices;
            var normals = shading ? source.normals : Array.Empty<Vector3>();
            var tangents = shading ? source.tangents : Array.Empty<Vector4>();
            var n = (Vector3[])normals.Clone();
            var t = (Vector4[])tangents.Clone();
            Vector3 Linear(int i, Vector3 v, bool normal)
            {
                int group = owner[i];
                float expansion = pose[group].Expansion;
                float factor = normal ? -expansion / (1f + expansion) : expansion;
                return v + factor * Vector3.ProjectOnPlane(v, segments[group].Axis);
            }

            bool Edits(int i) => owner[i] >= 0 && pose[owner[i]].Active;
            for (int i = 0; i < points.Length; i++)
            {
                if (!Edits(i)) continue;
                int group = owner[i];
                var radial = Vector3.ProjectOnPlane(points[i] - segments[group].Origin, segments[group].Axis);
                points[i] += pose[group].Expansion * radial + pose[group].Shift;
                if (n.Length != 0) n[i] = Linear(i, normals[i], true).normalized;
                if (t.Length != 0)
                {
                    var value = Linear(i, tangents[i], false).normalized;
                    t[i] = new Vector4(value.x, value.y, value.z, tangents[i].w);
                }
            }
            target.vertices = points;
            if (n.Length != 0) target.normals = n;
            if (t.Length != 0) target.tangents = t;
            target.RecalculateBounds();
            var bounds = target.bounds;
            var delta = new Vector3[points.Length];
            var deltaN = n.Length == 0 ? null : new Vector3[points.Length];
            var deltaT = t.Length == 0 ? null : new Vector3[points.Length];
            target.ClearBlendShapes();
            for (int key = 0; key < source.blendShapeCount; key++)
            for (int frame = 0; frame < source.GetBlendShapeFrameCount(key); frame++)
            {
                source.GetBlendShapeFrameVertices(key, frame, delta, deltaN, deltaT);
                for (int i = 0; i < points.Length; i++)
                {
                    // Every triangle in a connected piece uses one affine map. Apply its linear
                    // part to the positional delta so interpolation and compact hide frames stay coherent.
                    if (Edits(i))
                    {
                        delta[i] = Linear(i, delta[i], false);
                        if (deltaN != null) deltaN[i] = Linear(i, normals[i] + deltaN[i], true).normalized - n[i];
                        if (deltaT != null) deltaT[i] = Linear(i, (Vector3)tangents[i] + deltaT[i], false).normalized - (Vector3)t[i];
                    }
                    if (shading) bounds.Encapsulate(points[i] + delta[i]);
                }
                target.AddBlendShapeFrame(source.GetBlendShapeName(key), source.GetBlendShapeFrameWeight(key, frame), delta, deltaN, deltaT);
            }
            if (shading) target.bounds = bounds;
        }

        internal static bool SameShapeFrames(Mesh a, Mesh b)
        {
            if (a.vertexCount != b.vertexCount || a.blendShapeCount != b.blendShapeCount) return false;
            var left = new Vector3[a.vertexCount];
            var right = new Vector3[a.vertexCount];
            for (int key = 0; key < a.blendShapeCount; key++)
            {
                if (a.GetBlendShapeName(key) != b.GetBlendShapeName(key) ||
                    a.GetBlendShapeFrameCount(key) != b.GetBlendShapeFrameCount(key)) return false;
                for (int frame = 0; frame < a.GetBlendShapeFrameCount(key); frame++)
                {
                    if (a.GetBlendShapeFrameWeight(key, frame) != b.GetBlendShapeFrameWeight(key, frame)) return false;
                    a.GetBlendShapeFrameVertices(key, frame, left, null, null);
                    b.GetBlendShapeFrameVertices(key, frame, right, null, null);
                    if (!left.SequenceEqual(right)) return false;
                }
            }
            return true;
        }

        internal static float[] ShapeWeights(SkinnedMeshRenderer skin) =>
            Enumerable.Range(0, skin.sharedMesh.blendShapeCount).Select(skin.GetBlendShapeWeight).ToArray();

        internal static void RestoreWeights(SkinnedMeshRenderer skin, float[] weights)
        {
            for (int i = 0; i < weights.Length; i++) skin.SetBlendShapeWeight(i, weights[i]);
        }
    }
}
