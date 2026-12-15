using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorFitPairPatch
    {
        internal sealed class Part : IDisposable
        {
            internal readonly SkinnedMeshRenderer Raw, Built;
            internal readonly bool ChecksGrip;
            readonly Mesh raw, built, rawTrial, builtTrial;
            readonly float[] rawWeights, builtWeights;
            readonly AuthorMeshFold.Snapshot rawBaseline, builtBaseline, originalFit;
            readonly int[] faces, seams;
            bool retained;

            internal static bool Matches(SkinnedMeshRenderer raw, SkinnedMeshRenderer built)
            {
                return raw.sharedMesh && built.sharedMesh && raw.sharedMesh.isReadable && built.sharedMesh.isReadable &&
                    !EditorUtility.IsPersistent(raw.sharedMesh) &&
                    AuthorMeshFold.SameGeometry(AuthorMeshFold.Capture(raw.sharedMesh), built.sharedMesh) &&
                    AuthorFitLimbClearance.SameShapeFrames(raw.sharedMesh, built.sharedMesh);
            }

            internal Part(SkinnedMeshRenderer authored, SkinnedMeshRenderer preview, AuthorMeshFold.Snapshot originalFit,
                AuthorGarmentFitBuild.HandCheck[] previousGrips)
            {
                this.originalFit = originalFit;
                ChecksGrip = previousGrips != null && previousGrips.Length > 0;
                Raw = authored;
                Built = preview;
                raw = Raw.sharedMesh;
                built = Built.sharedMesh;
                rawWeights = AuthorFitLimbClearance.ShapeWeights(Raw);
                builtWeights = AuthorFitLimbClearance.ShapeWeights(Built);
                rawBaseline = AuthorMeshFold.Capture(raw);
                builtBaseline = AuthorMeshFold.Capture(built);
                faces = builtBaseline.Indices.SelectMany(slot => slot).ToArray();
                var positions = new Dictionary<Vector3, int>();
                seams = builtBaseline.Positions.Select((p, i) =>
                {
                    if (!positions.TryGetValue(p, out var first)) positions.Add(p, first = i);
                    return first;
                }).ToArray();
                rawTrial = Object.Instantiate(raw);
                builtTrial = Object.Instantiate(built);
                Raw.sharedMesh = rawTrial;
                Built.sharedMesh = builtTrial;
                AuthorFitLimbClearance.RestoreWeights(Raw, rawWeights);
                AuthorFitLimbClearance.RestoreWeights(Built, builtWeights);
            }

            internal Vector3[] Basis => builtBaseline.Positions;

            internal bool CheckBuilt(Vector3[] points)
            {
                builtTrial.vertices = points;
                return AuthorFitClearance.Safe(builtBaseline, builtTrial, points, faces);
            }

            internal bool CheckRaw(Vector3[] points)
            {
                rawTrial.vertices = points;
                return AuthorFitClearance.Safe(rawBaseline, rawTrial, points, faces) &&
                    AuthorFitClearance.Safe(originalFit, rawTrial, points, faces);
            }

            internal void SetBuilt(Vector3[] points) => builtTrial.vertices = points;

            internal void CaptureField(out Vector3[] points, out Matrix4x4[] inverse)
            {
                var world = AuthorFitLocalPatch.PosedVertices(Built);
                var skin = AuthorFitClearance.SkinInverses(Built);
                points = seams.Select(i => world[i]).ToArray();
                inverse = seams.Select(i => skin[i]).ToArray();
            }

            internal void Prepare(Vector3[] points)
            {
                rawTrial.vertices = builtTrial.vertices = points;
                AuthorFitShading.Transport(rawTrial, rawBaseline.Positions, points, faces);
                AuthorFitShading.Transport(builtTrial, builtBaseline.Positions, points, faces);
                rawTrial.name = raw.name;
                rawTrial.hideFlags = raw.hideFlags;
                rawTrial.RecalculateBounds();
                builtTrial.RecalculateBounds();
            }

            internal void Keep(List<Object> owned)
            {
                EditorUtility.CopySerialized(rawTrial, raw);
                retained = true;
                owned.Add(builtTrial);
            }

            public void Dispose()
            {
                Raw.sharedMesh = raw;
                Built.sharedMesh = retained ? builtTrial : built;
                AuthorFitLimbClearance.RestoreWeights(Raw, rawWeights);
                AuthorFitLimbClearance.RestoreWeights(Built, builtWeights);
                Object.DestroyImmediate(rawTrial);
                if (!retained) Object.DestroyImmediate(builtTrial);
            }
        }

        internal sealed class Frame
        {
            readonly AuthorSurfaceIntersection.CountFrame one, two;
            internal readonly long[] First, Second;
            internal readonly long Pair;

            internal Frame(Renderer first, Renderer second, Renderer[] fixedSurfaces, Action checkpoint = null)
            {
                (one, two) = AuthorSurfaceIntersection.CountFrame.ForPair(first, second, fixedSurfaces, checkpoint);
                var leading = one.CaptureSample();
                var neighbor = two.CaptureSample(one);
                First = leading.RecordFixedContacts(neighbor);
                Second = neighbor.RecordFixedContacts(leading);
                Pair = leading.AgainstMoving(neighbor, long.MaxValue);
            }

            internal sealed class Leading
            {
                internal readonly AuthorSurfaceIntersection.CountFrame.Sample Surface;
                internal readonly long Body;
                internal readonly bool Preserved;

                internal Leading(AuthorSurfaceIntersection.CountFrame.Sample surface, long[] baseline, bool improveBody)
                {
                    Surface = surface;
                    Preserved = Read(surface, baseline, out Body, improveBody);
                }
            }

            internal Leading CaptureFirst(bool improveBody = false) => new Leading(one.CaptureSample(), First, improveBody);

            internal bool Review(out long firstBody, out long secondBody, out long pair)
                => Review(CaptureFirst(), out firstBody, out secondBody, out pair);

            internal bool Review(Leading leading, out long firstBody, out long secondBody, out long pair)
            {
                firstBody = leading.Body;
                secondBody = pair = 0;
                if (!leading.Preserved) return false;
                var neighbor = two.CaptureSample(one);
                if (!Read(neighbor, Second, out secondBody)) return false;
                pair = leading.Surface.AgainstMoving(neighbor, Pair + 1);
                return pair <= Pair;
            }

            static bool Read(AuthorSurfaceIntersection.CountFrame.Sample sample, long[] baseline, out long skin, bool improveBody = false)
            {
                skin = sample.AgainstLayer(0, improveBody ? baseline[0] : baseline[0] + 1);
                if (improveBody ? skin >= baseline[0] : skin > baseline[0]) return false;
                for (int i = 1; i < baseline.Length; i++)
                    if (sample.AgainstLayer(i, baseline[i] + 1) > baseline[i]) return false;
                return true;
            }
        }

        internal sealed class Result
        {
            internal Vector3[] First, Second;
            internal long[] FirstCounts, SecondCounts, PairCounts;
            internal AuthorFitGripReview.GripReview FirstGrip, SecondGrip;
            internal long Score => FirstCounts.Sum() + SecondCounts.Sum();
        }

        internal static Result Search(Animator rig, Animator authored, Part first, Part second,
            SkinnedMeshRenderer body, SkinnedMeshRenderer authoredBody, Renderer[] layers, Renderer[] authoredLayers,
            Action<int> pose, Action follow, Action checkpoint)
        {
            Renderer[] Opponents(SkinnedMeshRenderer skin, Renderer[] source, Renderer a, Renderer b) =>
                new Renderer[] { skin }.Concat(source.Where(layer => layer != a && layer != b)).ToArray();

            var opponents = Opponents(body, layers, first.Built, second.Built);
            var rawOpponents = Opponents(authoredBody, authoredLayers, first.Raw, second.Raw);
            var frames = new Frame[AuthorFitBuiltReview.PoseNames.Length];
            for (int i = 0; i < frames.Length; i++)
            {
                checkpoint?.Invoke();
                pose(i);
                frames[i] = new Frame(first.Built, second.Built, opponents, checkpoint);
            }
            var rawPoses = AuthorFitClearance.AuthoredPoses(authored);
            var rawFrames = new List<Frame>();
            rawPoses(() =>
            {
                checkpoint?.Invoke();
                rawFrames.Add(new Frame(first.Raw, second.Raw, rawOpponents, checkpoint));
            });

            AuthorFitGripReview.GripReview InspectGrips(Part part) => part.ChecksGrip
                ? AuthorFitGripReview.CheckCurrent(rig, part.Built, body,
                    layers.Where(layer => layer != part.Built).ToArray(), pose, follow, checkpoint)
                : null;

            var firstGrip = InspectGrips(first);
            var secondGrip = InspectGrips(second);
            if ((first.ChecksGrip && firstGrip == null) || (second.ChecksGrip && secondGrip == null)) return null;
            var initialScore = frames.Sum(f => f.First[0] + f.Second[0]);
            Result best = null;
            try
            {
                // Generate proposals at the raised arm and at the most crowded sampled pose.
                // Acceptance still checks FX, standing, raised arm, bent knee, and authored poses.
                int crowded = Enumerable.Range(0, frames.Length).OrderByDescending(i => frames[i].First[0]).First();
                foreach (int anchor in new[] { 2, crowded }.Distinct())
                {
                    if (frames[anchor].First[0] == 0) continue;
                    first.SetBuilt(first.Basis);
                    second.SetBuilt(second.Basis);
                    pose(anchor);
                    first.CaptureField(out var aw, out var ai);
                    second.CaptureField(out var bw, out var bi);
                    var hips = rig.GetBoneTransform(HumanBodyBones.Hips).position;
                    float reach = Vector3.Distance(hips, rig.GetBoneTransform(HumanBodyBones.Head).position);
                    float clusterRadius = reach * .13f;
                    var centers = Centers(first.Built, body, bw, hips, rig.transform.up, clusterRadius);
                    var order = Enumerable.Range(0, frames.Length).OrderBy(i => i != anchor).ToArray();
                    foreach (var center in centers.Take(2))
                    {
                        foreach (var direction in center.Directions)
                        foreach (float radius in new[] { reach * .135f, reach * .195f, reach * .085f })
                        {
                            var ad = Field(aw, ai, center.Point, direction, radius);
                            var bd = Field(bw, bi, center.Point, direction, radius);
                            if (ad.All(d => d == Vector3.zero) || bd.All(d => d == Vector3.zero)) continue;
                            foreach (float strength in new[] { radius * .06f, radius * .13f, radius * .23f })
                            {
                                checkpoint?.Invoke();
                                var a = Offset(first.Basis, ad, strength);
                                first.SetBuilt(a);
                                pose(anchor);
                                var lead = frames[anchor].CaptureFirst(improveBody: true);
                                if (!lead.Preserved || !first.CheckBuilt(a)) continue;
                                var leading = new Frame.Leading[frames.Length];
                                leading[anchor] = lead;
                                long knownFirstBody = lead.Body;
                                bool firstCanWin = true;
                                foreach (float share in new[] { 1f, .65f, 1.35f })
                                {
                                    long target = best?.Score ?? initialScore;
                                    // Every neighbor contribution is nonnegative and ties keep the earlier candidate.
                                    if (knownFirstBody >= target) break;
                                    checkpoint?.Invoke();
                                    var b = Offset(second.Basis, bd, strength * share);
                                    if (!second.CheckBuilt(b)) continue;
                                    var step = new Result
                                    {
                                        First = a, Second = b,
                                        FirstCounts = new long[frames.Length], SecondCounts = new long[frames.Length],
                                        PairCounts = new long[frames.Length]
                                    };
                                    bool valid = true;
                                    foreach (int i in order)
                                    {
                                        checkpoint?.Invoke();
                                        pose(i);
                                        var trial = leading[i];
                                        if (trial == null)
                                        {
                                            trial = leading[i] = frames[i].CaptureFirst();
                                            knownFirstBody += trial.Body;
                                        }
                                        if (!trial.Preserved || knownFirstBody >= target)
                                        {
                                            firstCanWin = false;
                                            break;
                                        }
                                        if (frames[i].Review(trial, out step.FirstCounts[i], out step.SecondCounts[i], out step.PairCounts[i])) continue;
                                        valid = false;
                                        break;
                                    }
                                    if (!firstCanWin) break;
                                    if (!valid || step.Score >= target) continue;
                                    if (!first.CheckRaw(a)) break;
                                    if (!second.CheckRaw(b)) continue;
                                    int rawPose = 0;
                                    rawPoses(() => { valid &= rawFrames[rawPose++].Review(out _, out _, out _); });
                                    if (!valid) continue;
                                    step.FirstGrip = InspectGrips(first);
                                    if (firstGrip != null && (step.FirstGrip == null || !step.FirstGrip.Protects(firstGrip))) continue;
                                    step.SecondGrip = InspectGrips(second);
                                    if (secondGrip != null && (step.SecondGrip == null || !step.SecondGrip.Protects(secondGrip))) continue;
                                    best = step;
                                }
                            }
                        }
                        if (best != null) return best;
                    }
                }
                return null;
            }
            finally { pose(0); }
        }

        static Vector3[] Field(Vector3[] world, Matrix4x4[] inverse, Vector3 center, Vector3 direction, float radius)
        {
            float radius2 = radius * radius;
            var field = new Vector3[world.Length];
            for (int i = 0; i < field.Length; i++)
            {
                float strength = Mathf.Clamp01(1f - (world[i] - center).sqrMagnitude / radius2);
                field[i] = inverse[i].MultiplyVector(direction * (strength * strength));
            }
            return field;
        }

        static Vector3[] Offset(Vector3[] basis, Vector3[] field, float distance)
        {
            var result = new Vector3[basis.Length];
            for (int i = 0; i < result.Length; i++) result[i] = basis[i] + field[i] * distance;
            return result;
        }

        static IEnumerable<(Vector3 Point, IEnumerable<Vector3> Directions)> Centers(Renderer first,
            SkinnedMeshRenderer body, Vector3[] other, Vector3 hips, Vector3 up, float radius)
        {
            var samples = AuthorSurfaceIntersection.Check(first, -1, body, -1).Samples;
            var skin = AuthorFitLocalPatch.PosedVertices(body);
            var indices = Enumerable.Range(0, body.sharedMesh.subMeshCount).Select(slot => body.sharedMesh.GetTriangles(slot)).ToArray();
            float radius2 = radius * radius;
            var clusters = samples.Select(hit => samples.Where(x => (x.WorldPoint - hit.WorldPoint).sqrMagnitude <= radius2).ToArray())
                .OrderByDescending(group => group.Length);
            var selected = new List<Vector3>();
            foreach (var cluster in clusters)
            {
                var center = cluster.Aggregate(Vector3.zero, (a, b) => a + b.WorldPoint) / cluster.Length;
                if (selected.Any(p => (p - center).sqrMagnitude < radius2) ||
                    !other.Any(p => (p - center).sqrMagnitude <= radius2)) continue;
                selected.Add(center);
                var outward = Vector3.ProjectOnPlane(center - hips, up).normalized;
                Vector3 normal = Vector3.zero;
                foreach (var hit in cluster)
                {
                    var slot = indices[hit.SecondSlot];
                    int i = hit.SecondTriangle * 3;
                    var n = Vector3.Cross(skin[slot[i + 1]] - skin[slot[i]], skin[slot[i + 2]] - skin[slot[i]]).normalized;
                    normal += Vector3.Dot(n, outward) < 0f ? -n : n;
                }
                normal = normal.normalized;
                var directions = new[] { normal, outward, (normal + outward).normalized, (normal + up * .55f).normalized };
                yield return (center, directions.Where(dir => dir.sqrMagnitude > .01f).Distinct());
            }
        }
    }
}
