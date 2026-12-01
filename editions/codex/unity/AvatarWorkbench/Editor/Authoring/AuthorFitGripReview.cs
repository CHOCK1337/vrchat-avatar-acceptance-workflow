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
            internal long[] Before;
        }

        internal sealed class Result
        {
            internal Mesh ProcessedMesh;
            internal long[] BodyCounts;
            internal AuthorGarmentFitBuild.HandCheck[] Checks;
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
            var handVertices = HandVertices(garment, left, right);
            var shapes = Shapes(garment, handVertices, hands.Sides);
            var rawWeights = AuthorFitLimbClearance.ShapeWeights(originalGarment);
            var weights = shapes[0].Weights;
            var samples = shapes.SelectMany(shape => Enumerable.Range(0, AuthorHandPoses.Both + 1)
                .Where(side => (side & hands.Sides) == side)
                .Select(side => new Sample { Grip = side, Shape = shape })).ToArray();
            var result = new Result();
            Mesh trial = null, rawTrial = null;

            void SampleHand(int sides, ShapeState shape)
            {
                pose(1);
                hands.Apply(sides);
                follow();
                AuthorFitLimbClearance.RestoreWeights(garment, shape.Weights);
            }

            long[] Measure(Renderer[] opponents)
            {
                checkpoint?.Invoke();
                var counts = new long[opponents.Length + 1];
                counts[0] = AuthorSurfaceIntersection.Check(garment, -1, body, -1).CrossingPairs;
                for (int i = 0; i < opponents.Length; i++)
                    counts[i + 1] = AuthorSurfaceIntersection.Check(garment, -1, opponents[i], -1).CrossingPairs;
                return counts;
            }

            long HandCount(Transform hand, int side) => (hands.Sides & side) == 0 ? 0 :
                AuthorSurfaceIntersection.CheckMotionAsync(garment, -1, body, -1, hand, System.Threading.CancellationToken.None)
                    .GetAwaiter().GetResult().CrossingPairs;

            long[] Inspect(Sample sample)
            {
                SampleHand(sample.Grip, sample.Shape);
                var counts = Measure(layers);
                return counts.Concat(new[] { HandCount(left, AuthorHandPoses.Left), HandCount(right, AuthorHandPoses.Right) }).ToArray();
            }

            try
            {
                var baselineBounds = garment.localBounds;
                foreach (var sample in samples) sample.Before = Inspect(sample);
                result.Checks = samples.Select(s => Describe(s, s.Before)).ToArray();
                if (samples.All(s => s.Before[0] == 0) || !raw.isReadable || !original.isReadable) return result;
                var rawBaseline = AuthorMeshFold.Capture(raw);
                if (!AuthorMeshFold.SameGeometry(rawBaseline, original) || !AuthorFitLimbClearance.SameShapeFrames(raw, original))
                    return result;

                // The most crowded sampled closure supplies the extra shape pose for the solve.
                // Every sampled posture and independent shape endpoint is still checked before accepting it.
                var strongest = samples.Where(s => s.Grip == hands.Sides).OrderByDescending(s => s.Before[0]).First();
                var reviewed = new long[AuthorFitBuiltReview.PoseNames.Length][];
                for (int i = 0; i < reviewed.Length; i++)
                {
                    AuthorFitLimbClearance.RestoreWeights(garment, weights);
                    pose(i);
                    reviewed[i] = Measure(layers);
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
                var applied = trial.vertices;
                var indices = rawBaseline.Indices.SelectMany(slot => slot).ToArray();
                if (!AuthorFitClearance.Safe(rawBaseline, trial, applied, indices)) return result;
                var after = new long[samples.Length][];
                for (int i = 0; i < samples.Length; i++)
                {
                    after[i] = Inspect(samples[i]);
                    if (!AuthorFitLocalPatch.LayersPreserved(samples[i].Before, after[i])) return result;
                }
                if (after.Sum(s => s[0]) >= samples.Sum(s => s.Before[0])) return result;

                var bodyCounts = new long[reviewed.Length];
                AuthorFitLimbClearance.RestoreWeights(garment, weights);
                for (int i = 0; i < reviewed.Length; i++)
                {
                    pose(i);
                    var counts = Measure(layers);
                    if (!AuthorFitLocalPatch.LayersPreserved(reviewed[i], counts)) return result;
                    bodyCounts[i] = counts[0];
                }

                rawTrial = Object.Instantiate(raw);
                rawTrial.vertices = applied;
                originalGarment.sharedMesh = rawTrial;
                AuthorFitLimbClearance.RestoreWeights(originalGarment, rawWeights);
                if (!AuthorFitLocalPatch.LayersPreserved(initialRaw, rawPoses.Measure(checkpoint))) return result;
                AuthorFitShading.Transport(rawTrial, rawBaseline.Positions, applied, indices);
                rawTrial.RecalculateBounds();
                UnityEditor.EditorUtility.CopySerialized(rawTrial, raw);
                result.ProcessedMesh = trial;
                result.BodyCounts = bodyCounts;
                result.Checks = samples.Select((s, i) => Describe(s, after[i])).ToArray();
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

        static AuthorGarmentFitBuild.HandCheck Describe(Sample sample, long[] final)
            => new AuthorGarmentFitBuild.HandCheck
            {
                pose = AuthorHandPoses.Label(sample.Grip), shape = sample.Shape.Label,
                before = sample.Before[0], after = final[0],
                leftBefore = sample.Before[sample.Before.Length - 2], leftAfter = final[final.Length - 2],
                rightBefore = sample.Before[sample.Before.Length - 1], rightAfter = final[final.Length - 1]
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
