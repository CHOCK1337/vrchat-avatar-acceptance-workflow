using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorFitClearance
    {
        internal sealed class Result
        {
            internal long Before, After;
            internal int Turned, Collapsed, Steps;
            internal bool NeedsReview;
            internal string Summary, LayerSummary;
            internal Renderer[] LayerConflicts;
        }

        internal static Result Repair(Animator target, SkinnedMeshRenderer garmentPart, SkinnedMeshRenderer targetBody,
            Action checkpoint = null, Action<Action> sampledPoses = null, bool[] adjustable = null,
            Renderer[] layers = null)
        {
            if (!target || !garmentPart || !targetBody || garmentPart == targetBody)
                throw new ArgumentException("请指定目标角色、独立衣片和身体表面。");
            var mesh = garmentPart.sharedMesh;
            if (!mesh || EditorUtility.IsPersistent(mesh) || EditorUtility.IsPersistent(target))
                throw new InvalidOperationException("局部避让只能在新生成的衣装网格和角色副本上运行。");
            if (!garmentPart.enabled || !garmentPart.gameObject.activeInHierarchy || !targetBody.enabled ||
                !targetBody.gameObject.activeInHierarchy || garmentPart.forceRenderingOff || targetBody.forceRenderingOff)
                return new Result { NeedsReview = true, Summary = "衣片或所选身体当前未显示。请在预览打开对应穿搭后检查。" };

            var authoredPoses = sampledPoses == null ? new Poses(target) : null;
            Action<Action> poses = sampledPoses ?? authoredPoses.Each;
            if (authoredPoses != null && (authoredPoses.Parents.HasUnsampledParentFor(garmentPart) ||
                authoredPoses.Parents.HasUnsampledParentFor(targetBody)))
            {
                long provisional = Measure(poses, garmentPart, targetBody, checkpoint);
                return new Result { Before = provisional, After = provisional, NeedsReview = true,
                    Summary = "衣片或身体受未求解的 Unity 父约束影响，交面暂供定位。请在候选中核对约束和动作。" };
            }

            var report = new Result();
            var before = AuthorMeshFold.Capture(mesh);
            var skin = AuthorMeshFold.Capture(targetBody.sharedMesh);
            var current = before.Positions;
            Vector3[] firstImprovement = null;
            bool guardLayers = layers != null && layers.Length > 0;
            var faces = before.Indices.SelectMany(slot => slot).ToArray();
            var chart = new Neighbours(current, faces, mesh, adjustable);
            var reach = Vector3.Distance(target.GetBoneTransform(HumanBodyBones.Hips).position,
                target.GetBoneTransform(HumanBodyBones.Head).position);
            if (reach <= Mathf.Epsilon) throw new InvalidOperationException("目标胸腰高度为零，无法计算避让距离。");

            try
            {
                var fixedPoses = new PosedCounts(poses, garmentPart, targetBody, checkpoint);
                report.Before = report.After = fixedPoses.Measure(checkpoint).Sum();
                for (var pass = 0; pass < 5 && report.After > 0; pass++)
                {
                    var directions = new Vector3[current.Length];
                    var depths = new float[current.Length];
                    poses(() => { checkpoint?.Invoke(); Collect(garmentPart, targetBody, before.Indices, skin.Indices, reach, directions, depths, adjustable); });
                    var field = chart.Spread(directions, depths);
                    var accepted = false;
                    for (var step = 1f; step >= .125f; step *= .5f)
                    {
                        checkpoint?.Invoke();
                        var trial = chart.Propose(current, field, step, before.Positions, faces);
                        mesh.vertices = trial;
                        if (!Safe(before, mesh, trial, faces)) continue;
                        var hits = fixedPoses.Measure(checkpoint).Sum();
                        if (hits >= report.After) continue;
                        report.After = hits;
                        report.Steps++;
                        current = trial;
                        if (guardLayers && firstImprovement == null) firstImprovement = trial;
                        accepted = true;
                        break;
                    }
                    if (!accepted) { mesh.vertices = current; break; }
                }
                if (report.Steps > 0 && guardLayers)
                {
                    Vector3[] StabilizeRollback(Vector3[] points) => chart.StabilizeRollback(before, mesh, faces, points, checkpoint);

                    var opponents = new Renderer[] { targetBody }.Concat(layers).ToArray();
                    var review = AuthorFitLayerClearance.KeepImprovement(garmentPart, mesh, opponents, poses,
                        before, current, faces, checkpoint, StabilizeRollback);
                    if (review.BodyCounts == null && report.Steps > 1)
                    {
                        var earlier = AuthorFitLayerClearance.KeepImprovement(garmentPart, mesh, opponents, poses,
                            before, firstImprovement, faces, checkpoint, StabilizeRollback);
                        if (earlier.BodyCounts != null)
                        {
                            report.Steps = 1;
                            report.LayerSummary = " 衣层复核采用更早通过的轻度避让。";
                            review = earlier;
                        }
                    }
                    report.LayerConflicts = review.Conflicts;
                    var conflictNames = review.Conflicts.Select(layer => layer.name).Distinct();
                    if (review.BodyCounts == null)
                    {
                        report.After = report.Before;
                        report.Steps = 0;
                        report.LayerSummary = " 衣层复核保留本次修形前的几何，需检查 " + string.Join("、", conflictNames) + "。";
                    }
                    else
                    {
                        report.After = review.BodyCounts.Sum();
                        current = mesh.vertices;
                        if (review.AdjustedVertices > 0)
                            report.LayerSummary += $" 衣层复核为 {string.Join("、", conflictNames)} 限制 {review.AdjustedVertices} 个冲突顶点的位移，保留有效避让。";
                    }
                }
                if (report.Steps > 0)
                {
                    var activeShapes = Enumerable.Range(0, mesh.blendShapeCount).Select(garmentPart.GetBlendShapeWeight).ToArray();
                    AuthorFitShading.Transport(mesh, before.Positions, current, faces);
                    for (var i = 0; i < activeShapes.Length; i++) garmentPart.SetBlendShapeWeight(i, activeShapes[i]);
                    mesh.RecalculateBounds();
                    poses(() => AuthorSkinnedBounds.ExpandToPose(garmentPart));
                }
                var folded = AuthorMeshFold.Compare(before, mesh);
                report.Turned = folded.Turned;
                report.Collapsed = folded.Collapsed;
                report.NeedsReview = report.After > 0 || report.Collapsed + report.Turned != 0;
                report.Summary = $"两种骨姿、当前衣型的身体交面合计 {report.Before} → {report.After}，局部避让 {report.Steps} 次。新增折回 {report.Turned}，塌面 {report.Collapsed}。" + report.LayerSummary;
                return report;
            }
            catch
            {
                // The caller disposes the candidate. Leave no transient pose on its skeleton.
                mesh.vertices = before.Positions;
                throw;
            }
        }

        internal static bool PreservesAuthoredLayers(Animator target, SkinnedMeshRenderer garment, SkinnedMeshRenderer body,
            Renderer[] layers, Vector3[] previous, Vector3[] proposed, Action checkpoint)
            => layers.Length == 0 || AuthorFitLayerClearance.Preserves(garment, garment.sharedMesh, previous, proposed,
                new Renderer[] { body }.Concat(layers).ToArray(), new Poses(target).Each, checkpoint);

        internal static Action<Action> AuthoredPoses(Animator target) => new Poses(target).Each;

        internal static long MeasureAuthored(Animator target, SkinnedMeshRenderer garment, SkinnedMeshRenderer body)
            => Measure(new Poses(target).Each, garment, body, null);

        internal static PosedCounts PrepareAuthored(Animator target, SkinnedMeshRenderer garment, SkinnedMeshRenderer body)
            => new PosedCounts(new Poses(target).Each, garment, body, null);

        internal sealed class PosedCounts
        {
            readonly Action<Action> poses;
            readonly List<AuthorSurfaceIntersection.CountFrame> frames = new List<AuthorSurfaceIntersection.CountFrame>();

            internal PosedCounts(Action<Action> poses, Renderer garment, Renderer body, Action checkpoint)
            {
                this.poses = poses;
                poses(() =>
                {
                    checkpoint?.Invoke();
                    frames.Add(new AuthorSurfaceIntersection.CountFrame(garment, body));
                });
            }

            internal long[] Measure(Action checkpoint = null)
            {
                var counts = new long[frames.Count];
                int i = 0;
                poses(() =>
                {
                    checkpoint?.Invoke();
                    counts[i] = frames[i].CaptureMoving()(0, long.MaxValue);
                    i++;
                });
                return counts;
            }
        }

        internal static bool Safe(AuthorMeshFold.Snapshot baseline, Mesh mesh, Vector3[] trial, int[] faces,
            Mesh referenceFrames = null)
        {
            var neutral = AuthorMeshFold.Compare(baseline, mesh);
            if (neutral.Turned + neutral.Collapsed != 0) return false;
            if (mesh.blendShapeCount == 0) return true;
            var deltas = new Vector3[trial.Length];
            var reference = referenceFrames ? new Vector3[trial.Length] : deltas;
            var old = baseline.Positions;
            for (var shape = 0; shape < mesh.blendShapeCount; shape++)
            for (var frame = 0; frame < mesh.GetBlendShapeFrameCount(shape); frame++)
            {
                mesh.GetBlendShapeFrameVertices(shape, frame, deltas, null, null);
                if (referenceFrames) referenceFrames.GetBlendShapeFrameVertices(shape, frame, reference, null, null);
                for (var i = 0; i < faces.Length; i += 3)
                {
                    var a = faces[i]; var b = faces[i + 1]; var c = faces[i + 2];
                    var ab = deltas[b] - deltas[a]; var ac = deltas[c] - deltas[a];
                    var refNormal = Vector3.Cross(old[b] - old[a] + (reference[b] - reference[a]),
                        old[c] - old[a] + (reference[c] - reference[a]));
                    if (refNormal.sqrMagnitude == 0) continue;
                    var next = Vector3.Cross(trial[b] - trial[a] + ab, trial[c] - trial[a] + ac);
                    if (Vector3.Dot(refNormal, next) <= 0 || next.sqrMagnitude <= refNormal.sqrMagnitude * 1e-8f)
                        return false;
                }
            }
            return true;
        }

        static long Measure(Action<Action> poses, SkinnedMeshRenderer garment, SkinnedMeshRenderer body, Action checkpoint)
        {
            long total = 0;
            poses(() => { checkpoint?.Invoke(); total += AuthorSurfaceIntersection.Check(garment, -1, body, -1).CrossingPairs; });
            return total;
        }

        static void Collect(SkinnedMeshRenderer garment, SkinnedMeshRenderer body, int[][] clothFaces,
            int[][] bodyFaces, float reach, Vector3[] directions, float[] depths, bool[] adjustable)
        {
            var hits = AuthorSurfaceIntersection.Check(garment, -1, body, -1);
            if (hits.CrossingPairs == 0) return;
            var bakedBody = new Mesh();
            var bakedGarment = new Mesh();
            try
            {
                body.BakeMesh(bakedBody, true);
                garment.BakeMesh(bakedGarment, true);
                var skin = bakedBody.vertices;
                var normals = bakedBody.normals;
                var cloth = bakedGarment.vertices;
                var toWorld = body.transform.localToWorldMatrix;
                var normalsToWorld = toWorld.inverse.transpose;
                var inverse = SkinInverses(garment);
                var radius = reach * .075f;
                var worldSkin = Array.ConvertAll(skin, toWorld.MultiplyPoint3x4);
                var worldNormals = Array.ConvertAll(normals, normalsToWorld.MultiplyVector);
                var surface = new AuthorFitBodySurface(worldSkin, worldNormals, bodyFaces, radius);
                for (var i = 0; i < cloth.Length; i++)
                {
                    if (adjustable != null && !adjustable[i]) continue;
                    var p = garment.transform.TransformPoint(cloth[i]);
                    if (!surface.Nearest(p, radius, out var signed, out var normal) || signed >= 0) continue;
                    var distance = Mathf.Min(reach * .05f, reach * .005f - signed);
                    if (distance <= depths[i]) continue;
                    directions[i] = inverse[i].MultiplyVector(normal * distance);
                    depths[i] = distance;
                }
                foreach (var hit in hits.Samples)
                {
                    var tri = bodyFaces[hit.SecondSlot];
                    var start = 3 * hit.SecondTriangle;
                    var a = tri[start]; var b = tri[start + 1]; var c = tri[start + 2];
                    var p = toWorld.MultiplyPoint3x4(skin[a]);
                    var n = Vector3.Cross(toWorld.MultiplyPoint3x4(skin[b]) - p, toWorld.MultiplyPoint3x4(skin[c]) - p).normalized;
                    if (normals.Length == skin.Length && Vector3.Dot(n, normalsToWorld.MultiplyVector(normals[a] + normals[b] + normals[c])) < 0)
                        n = -n;
                    if (n == Vector3.zero) continue;
                    var face = clothFaces[hit.FirstSlot];
                    for (var k = 0; k < 3; k++)
                    {
                        var i = face[hit.FirstTriangle * 3 + k];
                        if (adjustable != null && !adjustable[i]) continue;
                        var vertex = garment.transform.TransformPoint(cloth[i]);
                        var distance = Mathf.Clamp(reach * .005f - Vector3.Dot(vertex - p, n), reach * .001f, reach * .035f);
                        if (distance <= depths[i]) continue;
                        directions[i] = inverse[i].MultiplyVector(n * distance);
                        depths[i] = distance;
                    }
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(bakedBody); UnityEngine.Object.DestroyImmediate(bakedGarment); }
        }

        internal static Matrix4x4[] SkinInverses(SkinnedMeshRenderer renderer)
        {
            var mesh = renderer.sharedMesh;
            var bind = mesh.bindposes;
            var bones = renderer.bones;
            var matrices = new Matrix4x4[bones.Length];
            for (var i = 0; i < bones.Length; i++)
                if (bones[i]) matrices[i] = bones[i].localToWorldMatrix * bind[i];
            var weights = mesh.GetAllBoneWeights();
            var counts = mesh.GetBonesPerVertex();
            var inverses = new Matrix4x4[mesh.vertexCount];
            var cursor = 0;
            for (var i = 0; i < inverses.Length; i++)
            {
                var sum = Matrix4x4.zero;
                for (var j = 0; j < counts[i]; j++)
                {
                    var w = weights[cursor++];
                    var m = matrices[w.boneIndex];
                    for (var row = 0; row < 3; row++)
                    for (var col = 0; col < 3; col++) sum[row, col] += m[row, col] * w.weight;
                }
                sum[3, 3] = 1;
                inverses[i] = sum.inverse;
            }
            return inverses;
        }

        internal sealed class Neighbours
        {
            readonly int[] groups;
            readonly HashSet<int>[] links;
            readonly bool[] locked;
            internal Neighbours(Vector3[] positions, int[] faces, Mesh mesh, bool[] adjustable)
            {
                var nodes = new Dictionary<(Vector3, int), int>();
                groups = new int[positions.Length];
                var counts = mesh.GetBonesPerVertex(); var weights = mesh.GetAllBoneWeights(); var cursor = 0;
                for (var i = 0; i < groups.Length; i++)
                {
                    var key = (positions[i], counts[i] > 0 ? weights[cursor].boneIndex : -1);
                    cursor += counts[i];
                    if (!nodes.TryGetValue(key, out var group)) nodes.Add(key, group = nodes.Count);
                    groups[i] = group;
                }
                links = Enumerable.Range(0, nodes.Count).Select(_ => new HashSet<int>()).ToArray();
                locked = new bool[nodes.Count];
                if (adjustable != null)
                    for (int i = 0; i < groups.Length; i++)
                        if (!adjustable[i]) locked[groups[i]] = true;
                for (var i = 0; i < faces.Length; i += 3)
                for (var k = 0; k < 3; k++)
                {
                    var a = groups[faces[i + k]]; var b = groups[faces[i + (k + 1) % 3]];
                    if (a != b) { links[a].Add(b); links[b].Add(a); }
                }
            }

            // Keep the restored contact vertices anchored and ease displacement on nearby folding faces.
            internal Vector3[] StabilizeRollback(AuthorMeshFold.Snapshot before, Mesh mesh, int[] faces, Vector3[] points,
                Action checkpoint = null, Func<Vector3[], bool> validate = null)
            {
                var offsets = points.Select((point, i) => point - before.Positions[i]).ToArray();
                for (var step = 1f; step >= .125f; step *= .5f)
                {
                    checkpoint?.Invoke();
                    var next = Propose(before.Positions, offsets, step, before.Positions, faces);
                    if (validate != null)
                    {
                        if (validate(next)) return next;
                        continue;
                    }
                    mesh.vertices = next;
                    if (Safe(before, mesh, next, faces)) return next;
                }
                return null;
            }

            // Reduce movement only around faces that would fold. Keep seams and distant corrections together.
            internal Vector3[] Propose(Vector3[] current, Vector3[] offsets, float step, Vector3[] baseline, int[] faces)
            {
                var fractions = locked.Select(fixedVertex => fixedVertex ? 0f : step).ToArray();
                var next = new Vector3[current.Length];
                var unsafeGroups = new HashSet<int>();
                for (var pass = 0; pass <= 10; pass++)
                {
                    for (var i = 0; i < current.Length; i++) next[i] = current[i] + fractions[groups[i]] * offsets[i];
                    unsafeGroups.Clear();
                    for (var i = 0; i < faces.Length; i += 3)
                    {
                        var a = faces[i]; var b = faces[i + 1]; var c = faces[i + 2];
                        var original = Vector3.Cross(baseline[b] - baseline[a], baseline[c] - baseline[a]);
                        if (original.sqrMagnitude == 0) continue;
                        var pending = Vector3.Cross(next[b] - next[a], next[c] - next[a]);
                        if (Vector3.Dot(original, pending) > original.sqrMagnitude * .005f) continue;
                        unsafeGroups.Add(groups[a]); unsafeGroups.Add(groups[b]); unsafeGroups.Add(groups[c]);
                    }
                    if (unsafeGroups.Count == 0) break;
                    foreach (var group in unsafeGroups) fractions[group] = pass < 7 ? fractions[group] * .5f : 0;
                }
                return next;
            }

            internal Vector3[] Spread(Vector3[] offsets, float[] depths)
            {
                var delta = new Vector3[links.Length]; var depth = new float[links.Length];
                for (var i = 0; i < groups.Length; i++)
                {
                    var g = groups[i];
                    if (!locked[g] && depths[i] > depth[g]) { depth[g] = depths[i]; delta[g] = offsets[i]; }
                }
                for (var pass = 0; pass < 3; pass++)
                {
                    var next = (Vector3[])delta.Clone();
                    for (var i = 0; i < links.Length; i++)
                    {
                        if (locked[i] || links[i].Count == 0) continue;
                        var average = Vector3.zero;
                        foreach (var j in links[i]) average += delta[j];
                        average /= links[i].Count;
                        next[i] = Vector3.Lerp(delta[i], average, depth[i] > 0 ? .18f : .72f);
                    }
                    delta = next;
                }
                return groups.Select(g => delta[g]).ToArray();
            }
        }

        sealed class Poses
        {
            readonly List<(Transform bone, Quaternion local, Vector3 axis, float angle)> edits = new List<(Transform, Quaternion, Vector3, float)>();
            internal readonly AuthorParentFollow Parents;

            internal Poses(Animator animator)
            {
                var root = animator.transform;
                Parents = new AuthorParentFollow(root);
                void Add(HumanBodyBones key, Vector3 axis, float degrees)
                {
                    var bone = animator.GetBoneTransform(key);
                    if (bone) edits.Add((bone, bone.localRotation, axis, degrees));
                }
                Add(HumanBodyBones.LeftLowerArm, root.up, -35);
                Add(HumanBodyBones.RightLowerArm, root.up, 35);
                Add(HumanBodyBones.LeftUpperLeg, root.right, -25);
                Add(HumanBodyBones.LeftLowerLeg, root.right, 40);
            }
            internal void Each(Action sample)
            {
                try
                {
                    Parents.Apply();
                    sample();
                    foreach (var edit in edits) edit.bone.rotation = Quaternion.AngleAxis(edit.angle, edit.axis) * edit.bone.rotation;
                    Parents.Apply();
                    sample();
                }
                finally
                {
                    foreach (var edit in edits) edit.bone.localRotation = edit.local;
                    Parents.Restore();
                }
            }
        }
    }
}
