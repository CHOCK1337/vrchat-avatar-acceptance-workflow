using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorFitGripReview
    {
        sealed class ShapeState
        {
            internal string Label;
            internal float[] Weights;
            internal int Sides;
        }

        sealed class Sample
        {
            internal int Grip;
            internal ShapeState Shape;
            internal Measurement Before;
        }

        sealed class Measurement
        {
            internal Dictionary<(int Slot, int Triangle), long>[] Contacts;
            internal long[] Layers, Regions;
            internal long Body => Layers[0];
        }

        internal sealed class Result
        {
            internal Mesh ProcessedMesh;
            internal long[] BodyCounts;
            internal AuthorGarmentFitBuild.HandCheck[] Checks;
            internal int RestoredVertices;
        }

        internal sealed class GripReview
        {
            internal AuthorGarmentFitBuild.HandCheck[] Checks;
            internal long[][] Counts;

            internal bool Protects(GripReview before)
            {
                return Counts.Length == before.Counts.Length && Checks.Select((check, i) =>
                    check.pose == before.Checks[i].pose && check.shape == before.Checks[i].shape &&
                    AuthorFitLocalPatch.LayersPreserved(before.Counts[i], Counts[i])).All(passed => passed);
            }

            internal AuthorGarmentFitBuild.HandCheck[] UpdateReport(AuthorGarmentFitBuild.HandCheck[] previous)
            {
                for (int i = 0; i < Checks.Length; i++)
                {
                    var check = Checks[i];
                    var old = previous.Single(p => p.pose == check.pose && p.shape == check.shape);
                    check.before = old.before;
                    check.leftBefore = old.leftBefore;
                    check.rightBefore = old.rightBefore;
                    foreach (var finger in check.fingers) finger.before = old.fingers.Single(f => f.bone == finger.bone).before;
                }
                return Checks;
            }
        }

        internal static GripReview CheckCurrent(Animator rig, SkinnedMeshRenderer garment, SkinnedMeshRenderer body,
            Renderer[] layers, Action<int> pose, Action follow, Action checkpoint)
        {
            pose(1);
            var hands = AuthorHandPoses.Capture(rig, garment);
            if (hands == null) { pose(0); return null; }
            var vertices = HandVertices(garment, rig.GetBoneTransform(HumanBodyBones.LeftHand),
                rig.GetBoneTransform(HumanBodyBones.RightHand));
            var shapes = Shapes(garment, vertices, hands.Sides);
            var samples = Samples(shapes, hands.Sides);
            var regions = AuthorHandContactRegions.Create(rig, garment, AuthorMeshFold.Capture(garment.sharedMesh).Indices, hands.Sides);
            var opponents = new Renderer[] { body }.Concat(layers).ToArray();
            var checks = new AuthorGarmentFitBuild.HandCheck[samples.Length];
            var counts = new long[samples.Length][];
            try
            {
                for (int i = 0; i < samples.Length; i++)
                {
                    var sample = samples[i];
                    pose(1);
                    hands.Apply(sample.Grip);
                    follow();
                    AuthorFitLimbClearance.RestoreWeights(garment, sample.Shape.Weights);
                    sample.Before = Measure(garment, opponents, regions, checkpoint);
                    checks[i] = Describe(sample, sample.Before, regions);
                    counts[i] = sample.Before.Layers.Concat(sample.Before.Regions).ToArray();
                }
                return new GripReview { Checks = checks, Counts = counts };
            }
            finally
            {
                AuthorFitLimbClearance.RestoreWeights(garment, shapes[0].Weights);
                pose(0);
            }
        }

        static Sample[] Samples(List<ShapeState> shapes, int both)
            => shapes.SelectMany(shape => Enumerable.Range(0, AuthorHandPoses.Both + 1)
                .Where(side => (side & both) == side)
                .Select(side => new Sample { Grip = side, Shape = shape })).ToArray();

        static Measurement Measure(SkinnedMeshRenderer garment, Renderer[] opponents, AuthorHandContactRegions regions, Action checkpoint)
        {
            checkpoint?.Invoke();
            var contacts = opponents.Select(other => AuthorSurfaceIntersection.ContactCountsByFace(garment, other)).ToArray();
            return new Measurement
            {
                Contacts = contacts,
                Layers = contacts.Select(layer => layer.Values.Sum()).ToArray(),
                Regions = regions.CountPairs(contacts[0])
            };
        }

        internal static Result Refine(Animator rig, Animator authored, SkinnedMeshRenderer garment, SkinnedMeshRenderer body,
            SkinnedMeshRenderer originalGarment, SkinnedMeshRenderer originalBody, Renderer[] layers,
            Action<int> pose, Action follow, Action checkpoint)
        {
            pose(1);
            var hands = AuthorHandPoses.Capture(rig, garment);
            if (hands == null) { pose(0); return null; }
            var left = rig.GetBoneTransform(HumanBodyBones.LeftHand);
            var right = rig.GetBoneTransform(HumanBodyBones.RightHand);
            var original = garment.sharedMesh;
            var raw = originalGarment.sharedMesh;
            var geometry = AuthorMeshFold.Capture(original);
            var regions = AuthorHandContactRegions.Create(rig, garment, geometry.Indices, hands.Sides);
            var opponents = new Renderer[] { body }.Concat(layers).ToArray();
            var handVertices = HandVertices(garment, left, right);
            var shapes = Shapes(garment, handVertices, hands.Sides);
            var rawWeights = AuthorFitLimbClearance.ShapeWeights(originalGarment);
            var weights = shapes[0].Weights;
            var samples = Samples(shapes, hands.Sides);
            var result = new Result();
            Mesh trial = null, rawTrial = null;

            void SampleHand(int sides, ShapeState shape)
            {
                pose(1);
                hands.Apply(sides);
                follow();
                AuthorFitLimbClearance.RestoreWeights(garment, shape.Weights);
            }

            Measurement ReadContacts() => Measure(garment, opponents, regions, checkpoint);

            Measurement Inspect(Sample sample)
            {
                SampleHand(sample.Grip, sample.Shape);
                return ReadContacts();
            }

            void RestorePose(int mode)
            {
                AuthorFitLimbClearance.RestoreWeights(garment, weights);
                pose(mode);
            }

            bool ProtectRegressions(Measurement before, Measurement after, AuthorFitContactRollback rollback)
            {
                bool passed = true;
                for (int layer = 0; layer < before.Layers.Length; layer++)
                {
                    if (after.Layers[layer] <= before.Layers[layer]) continue;
                    rollback.Protect(before.Contacts[layer], after.Contacts[layer]);
                    passed = false;
                }
                for (int region = 0; region < regions.Count; region++)
                {
                    if (after.Regions[region] <= before.Regions[region]) continue;
                    int scope = region;
                    rollback.Protect(before.Contacts[0], after.Contacts[0], face => regions.Includes(scope, face));
                    passed = false;
                }
                return passed;
            }

            try
            {
                var baselineBounds = garment.localBounds;
                foreach (var sample in samples) sample.Before = Inspect(sample);
                result.Checks = samples.Select(s => Describe(s, s.Before, regions)).ToArray();
                if (samples.All(s => s.Before.Body == 0) || !raw.isReadable || !original.isReadable) return result;
                var rawBaseline = raw == original ? geometry : AuthorMeshFold.Capture(raw);
                if (raw != original && (!AuthorMeshFold.SameGeometry(rawBaseline, original) || !AuthorFitLimbClearance.SameShapeFrames(raw, original)))
                    return result;

                // The most crowded sampled closure supplies the extra shape pose for the solve.
                // Every sampled posture and independent shape endpoint is still checked before accepting it.
                var strongest = samples.Where(s => s.Grip == hands.Sides).OrderByDescending(s => s.Before.Body).First();
                var reviewed = new Measurement[AuthorFitBuiltReview.PoseNames.Length];
                for (int i = 0; i < reviewed.Length; i++)
                {
                    RestorePose(i);
                    reviewed[i] = ReadContacts();
                }
                var rawPoses = AuthorFitClearance.PrepareAuthored(authored, originalGarment, originalBody);
                var initialRaw = rawPoses.Measure(checkpoint);
                void SearchPoses(Action scan)
                {
                    try
                    {
                        SampleHand(0, shapes[0]); scan();
                        SampleHand(hands.Sides, shapes[0]); scan();
                        if (strongest.Shape != shapes[0]) { SampleHand(hands.Sides, strongest.Shape); scan(); }
                    }
                    finally { SampleHand(0, shapes[0]); }
                }

                trial = Object.Instantiate(original);
                garment.sharedMesh = trial;
                AuthorFitLimbClearance.RestoreWeights(garment, weights);
                try
                {
                    var area = handVertices.Select(side => (side & hands.Sides) != 0).ToArray();
                    if (AuthorFitClearance.Repair(rig, garment, body, checkpoint, SearchPoses, area).Steps == 0) return result;
                }
                finally { garment.localBounds = baselineBounds; }
                var proposed = trial.vertices;
                var applied = proposed;
                var indices = rawBaseline.Indices.SelectMany(slot => slot).ToArray();
                var after = new Measurement[samples.Length];
                var bodyCounts = new long[reviewed.Length];
                var rollback = new AuthorFitContactRollback(rawBaseline.Positions, rawBaseline.Indices);
                int restored = 0;
                for (int attempt = 0; ; attempt++)
                {
                    if (!AuthorFitClearance.Safe(rawBaseline, trial, applied, indices)) return result;
                    bool passed = true;
                    for (int i = 0; i < samples.Length; i++)
                    {
                        var sample = samples[i];
                        after[i] = Inspect(sample);
                        passed &= ProtectRegressions(sample.Before, after[i], rollback);
                    }
                    for (int i = 0; i < reviewed.Length; i++)
                    {
                        RestorePose(i);
                        var measurement = ReadContacts();
                        passed &= ProtectRegressions(reviewed[i], measurement, rollback);
                        bodyCounts[i] = measurement.Body;
                    }
                    if (passed) break;
                    if (attempt == 3) return result;
                    applied = rollback.Restore(proposed, out int count);
                    if (count <= restored) return result;
                    restored = count;
                    trial.vertices = applied;
                }
                if (after.Sum(s => s.Body) >= samples.Sum(s => s.Before.Body)) return result;

                rawTrial = Object.Instantiate(raw);
                rawTrial.vertices = applied;
                originalGarment.sharedMesh = rawTrial;
                AuthorFitLimbClearance.RestoreWeights(originalGarment, rawWeights);
                if (!AuthorFitLocalPatch.LayersPreserved(initialRaw, rawPoses.Measure(checkpoint))) return result;
                AuthorFitShading.Transport(rawTrial, rawBaseline.Positions, applied, indices);
                rawTrial.RecalculateBounds();
                if (restored > 0)
                {
                    // Undo the shading changes from the rejected proposal before applying this version.
                    UnityEditor.EditorUtility.CopySerialized(original, trial);
                    trial.vertices = applied;
                    AuthorFitShading.Transport(trial, rawBaseline.Positions, applied, indices);
                    trial.RecalculateBounds();
                }
                UnityEditor.EditorUtility.CopySerialized(rawTrial, raw);
                result.ProcessedMesh = trial;
                result.BodyCounts = bodyCounts;
                result.Checks = samples.Select((s, i) => Describe(s, after[i], regions)).ToArray();
                result.RestoredVertices = restored;
                return result;
            }
            finally
            {
                originalGarment.sharedMesh = raw;
                AuthorFitLimbClearance.RestoreWeights(originalGarment, rawWeights);
                garment.sharedMesh = result.ProcessedMesh ? result.ProcessedMesh : original;
                AuthorFitLimbClearance.RestoreWeights(garment, weights);
                if (rawTrial) Object.DestroyImmediate(rawTrial);
                if (trial && trial != result.ProcessedMesh) Object.DestroyImmediate(trial);
                pose(0);
            }
        }

        static AuthorGarmentFitBuild.HandCheck Describe(Sample sample, Measurement final, AuthorHandContactRegions regions)
            => new AuthorGarmentFitBuild.HandCheck
            {
                pose = AuthorHandPoses.Label(sample.Grip), shape = sample.Shape.Label,
                before = sample.Before.Body, after = final.Body,
                leftBefore = sample.Before.Regions[AuthorHandContactRegions.Left], leftAfter = final.Regions[AuthorHandContactRegions.Left],
                rightBefore = sample.Before.Regions[AuthorHandContactRegions.Right], rightAfter = final.Regions[AuthorHandContactRegions.Right],
                fingers = Enumerable.Range(AuthorHandContactRegions.FirstFinger, regions.Count - AuthorHandContactRegions.FirstFinger)
                    .Where(regions.HasFaces)
                    .Select(i => new AuthorGarmentFitBuild.FingerCheck
                    {
                        bone = AuthorHandContactRegions.FingerBone(i).ToString(), label = AuthorHandContactRegions.FingerName(i),
                        before = sample.Before.Regions[i], after = final.Regions[i]
                    }).ToArray()
            };

        internal static int[] HandVertices(SkinnedMeshRenderer garment, Transform left, Transform right)
        {
            var mesh = garment.sharedMesh;
            var slots = garment.bones.Select(b => b && left && b.IsChildOf(left) ? AuthorHandPoses.Left :
                b && right && b.IsChildOf(right) ? AuthorHandPoses.Right : 0).ToArray();
            var vertices = mesh.GetBonesPerVertex();
            var weights = mesh.GetAllBoneWeights();
            var sides = new int[vertices.Length];
            int cursor = 0;
            for (int i = 0; i < vertices.Length; i++)
            {
                float l = 0f, r = 0f;
                for (int j = 0; j < vertices[i]; j++)
                {
                    var weight = weights[cursor++];
                    int side = slots[weight.boneIndex];
                    if (side == AuthorHandPoses.Left) l += weight.weight;
                    if (side == AuthorHandPoses.Right) r += weight.weight;
                }
                sides[i] = (l > .5f ? AuthorHandPoses.Left : 0) | (r > .5f ? AuthorHandPoses.Right : 0);
            }
            return sides;
        }

        static List<ShapeState> Shapes(SkinnedMeshRenderer garment, int[] sides, int mask)
        {
            var mesh = garment.sharedMesh;
            var baseline = AuthorFitLimbClearance.ShapeWeights(garment);
            var result = new List<ShapeState> { new ShapeState { Label = "当前形态", Weights = baseline } };
            if (baseline.Length == 0 || !mesh.isReadable) return result;
            var delta = new Vector3[sides.Length];
            for (int key = 0; key < baseline.Length; key++)
            {
                int affected = 0;
                float min = 0, max = 0;
                for (int frame = 0; frame < mesh.GetBlendShapeFrameCount(key); frame++)
                {
                    mesh.GetBlendShapeFrameVertices(key, frame, delta, null, null);
                    for (int i = 0; i < sides.Length; i++)
                        if (delta[i].sqrMagnitude > 0f) affected |= sides[i] & mask;
                    float weight = mesh.GetBlendShapeFrameWeight(key, frame);
                    min = Mathf.Min(min, weight); max = Mathf.Max(max, weight);
                }
                if (affected == 0) continue;
                foreach (float value in new[] { min, max }.Distinct())
                {
                    if (Mathf.Approximately(value, baseline[key])) continue;
                    var values = (float[])baseline.Clone();
                    values[key] = value;
                    result.Add(new ShapeState { Label = $"{mesh.GetBlendShapeName(key)} {value:0.##}", Weights = values, Sides = affected });
                }
            }
            if (result.Count == 3 && (result[1].Sides & result[2].Sides) == 0)
            {
                var both = result[1].Weights.Select((w, i) => w == baseline[i] ? result[2].Weights[i] : w).ToArray();
                result.Add(new ShapeState { Label = result[1].Label + " + " + result[2].Label, Weights = both, Sides = mask });
            }
            return result;
        }
    }
}
