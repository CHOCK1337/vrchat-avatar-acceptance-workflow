using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorFitLinkedClearance
    {
        internal sealed class Part
        {
            internal readonly SkinnedMeshRenderer Skin;
            internal readonly Mesh Original;
            internal readonly int Shape;
            internal readonly float End;
            internal readonly AuthorMeshFold.Snapshot Geometry;
            internal Vector3[] Offsets;
            internal bool[][] Edited;
            readonly float[] depths;

            internal Part(SkinnedMeshRenderer skin, int shape)
            {
                Skin = skin;
                Original = skin.sharedMesh;
                Shape = shape;
                End = Original.GetBlendShapeFrameWeight(shape, Original.GetBlendShapeFrameCount(shape) - 1);
                if (End <= 0)
                    throw new InvalidOperationException("衣片形态缺少正向形态帧：" + skin.name);
                Geometry = AuthorMeshFold.Capture(Original);
                Offsets = new Vector3[Original.vertexCount];
                depths = new float[Original.vertexCount];
            }

            internal long Observe(SkinnedMeshRenderer body, AuthorFitBodySurface surface, float radius, float scale)
            {
                float weight = Skin.GetBlendShapeWeight(Shape);
                var driven = AuthorSurfaceIntersection.ContactCountsByFace(Skin, body);
                if (weight <= 0 || driven.Count == 0) return driven.Values.Sum();
                Dictionary<(int, int), long> rest;
                Skin.SetBlendShapeWeight(Shape, 0);
                try { rest = AuthorSurfaceIntersection.ContactCountsByFace(Skin, body); }
                finally { Skin.SetBlendShapeWeight(Shape, weight); }

                var affected = new HashSet<int>();
                foreach (var contact in driven)
                {
                    if (rest.TryGetValue(contact.Key, out long before) && before >= contact.Value) continue;
                    int[] indices = Geometry.Indices[contact.Key.Slot];
                    int start = contact.Key.Triangle * 3;
                    for (int i = 0; i < 3; i++) affected.Add(indices[start + i]);
                }
                if (affected.Count == 0) return driven.Values.Sum();
                float fraction = weight / End;
                var posed = AuthorFitLocalPatch.PosedVertices(Skin);
                var inverse = AuthorFitClearance.SkinInverses(Skin);
                foreach (int index in affected)
                {
                    if (!surface.Nearest(posed[index], radius, out var signed, out var normal)) continue;
                    float distance = Mathf.Clamp((.00025f * scale - signed) / fraction, 0f, .009f * scale);
                    if (distance <= depths[index]) continue;
                    depths[index] = distance;
                    Offsets[index] = inverse[index].MultiplyVector(normal * distance);
                }
                return driven.Values.Sum();
            }

            internal bool Smooth()
            {
                var vertices = Geometry.Positions;
                Offsets = new AuthorFitClearance.Neighbours(vertices, Original.triangles, Original, null).Spread(Offsets, depths);
                // The finite search only reduces these offsets, so this mask covers every trial.
                Edited = AuthorSurfaceIntersection.EditedContactFrame.ChangedFaces(Geometry,
                    vertices.Select((vertex, i) => vertex + Offsets[i]).ToArray());
                return Edited.Any(slot => slot.Any(face => face));
            }

            internal bool RestoreContacts(AuthorFitContactRollback rollback, float fraction)
            {
                var vertices = Geometry.Positions;
                var proposed = vertices.Select((vertex, i) => vertex + Offsets[i]).ToArray();
                var restored = rollback.Restore(proposed, out int count);
                for (int i = 0; i < proposed.Length; i++)
                    if (!proposed[i].Equals(restored[i])) Offsets[i] *= fraction;
                return count != 0;
            }
        }

        sealed class Check
        {
            internal Part Part;
            internal Renderer Other;
            internal bool OtherMoving;
            internal Dictionary<(int Slot, int Triangle), long> Baseline;
            internal long Count;

            internal Dictionary<(int Slot, int Triangle), long> Read()
            {
                if (!Other) return new AuthorSurfaceIntersection.EditedContactFrame(Part.Skin, Part.Edited).ContactsByFace(Part.Edited);
                return OtherMoving ? AuthorSurfaceIntersection.ContactCountsByFace(Part.Skin, Other) :
                    AuthorSurfaceIntersection.EditedLayerContacts(Part.Skin, Other, Part.Edited);
            }
        }

        sealed class Sample
        {
            internal float Weight;
            internal int Pose;
            internal Check[] Checks;
        }

        internal sealed class Result : IDisposable
        {
            internal readonly Dictionary<Part, Mesh> Meshes = new Dictionary<Part, Mesh>();
            internal long Before, After;
            internal int Samples;
            internal string Message;

            public void Dispose()
            {
                foreach (var mesh in Meshes.Values)
                    if (mesh && !UnityEditor.EditorUtility.IsPersistent(mesh)) Object.DestroyImmediate(mesh);
                Meshes.Clear();
            }
        }

        internal static Result Solve(SkinnedMeshRenderer body, Part[] linked, float[] stops, Action<float, int> sample,
            Func<Renderer[]> shown, Action<string, float> progress)
        {
            var result = new Result();
            var states = (from weight in stops where weight > 0
                          from pose in Enumerable.Range(0, AuthorFitBuiltReview.PoseNames.Length)
                          select new Sample { Weight = weight, Pose = pose }).ToArray();
            result.Samples = states.Length;
            float scale = body.transform.lossyScale.magnitude / Mathf.Sqrt(3f);
            float radius = .022f * scale;
            for (int i = 0; i < states.Length; i++)
            {
                Advance(states[i], "定位联动新增交面", .30f * i / states.Length);
                var surface = CaptureBody(body, radius);
                foreach (var part in linked) result.Before += part.Observe(body, surface, radius, scale);
            }
            var parts = linked.Where(part => part.Smooth()).ToArray();
            if (parts.Length == 0)
            {
                result.Message = "本次形态未找到可以局部避让的新增身体交面。";
                return result;
            }
            sample(0, 0);
            var neutral = parts.Select(part => AuthorFitLocalPatch.PosedVertices(part.Skin)).ToArray();
            var moving = new HashSet<Renderer>(parts.Select(part => (Renderer)part.Skin));
            for (int i = 0; i < states.Length; i++)
            {
                var state = states[i];
                Advance(state, "记录身体、衣片内部和相邻可见层", .30f + .15f * i / states.Length);
                var layers = shown();
                state.Checks = parts.SelectMany(part => layers.Where(layer => layer != part.Skin).Append(null)
                    .Select(other => new Check { Part = part, Other = other, OtherMoving = other && moving.Contains(other) })).ToArray();
                foreach (var check in state.Checks)
                {
                    check.Baseline = check.Read();
                    check.Count = check.Baseline.Values.Sum();
                }
            }

            const int attempts = 7;
            float strength = .5f;
            var meshes = parts.Select(part => Object.Instantiate(part.Original)).ToArray();
            string failingPair = null;
            try
            {
                for (int attempt = 0; attempt < attempts; attempt++)
                {
                    progress?.Invoke($"准备形态试修 {attempt + 1}/{attempts}", .45f + .50f * attempt / attempts);
                    for (int i = 0; i < parts.Length; i++)
                        AuthorFitShading.WriteShapeOffsets(parts[i].Original, meshes[i], parts[i].Shape,
                            Scaled(parts[i].Offsets, strength), false);
                    if (parts.Where((part, i) => !Safe(part, meshes[i])).Any())
                    {
                        strength *= .5f;
                        continue;
                    }
                    for (int i = 0; i < parts.Length; i++) parts[i].Skin.sharedMesh = meshes[i];
                    var rollback = parts.ToDictionary(part => part,
                        part => new AuthorFitContactRollback(part.Geometry.Positions, part.Geometry.Indices));
                    long bodyChange = 0;
                    bool regressed = false;
                    failingPair = null;
                    for (int i = 0; i < states.Length; i++)
                    {
                        var state = states[i];
                        float fraction = (attempt + i / (float)states.Length) / attempts;
                        Advance(state, $"复核形态试修 {attempt + 1}/{attempts}", .45f + .50f * fraction);
                        foreach (var check in state.Checks)
                        {
                            var contacts = check.Read();
                            long difference = contacts.Values.Sum() - check.Count;
                            if (check.Other == body) bodyChange += difference;
                            if (difference <= 0) continue;
                            regressed = true;
                            failingPair ??= $"{check.Part.Skin.name} 与 {(check.Other ? check.Other.name : "衣片内部")}，"
                                + $"{state.Weight:g4} 档 / {AuthorFitBuiltReview.PoseNames[state.Pose]}";
                            rollback[check.Part].Protect(check.Baseline, contacts);
                        }
                    }
                    if (!regressed && bodyChange < 0)
                    {
                        sample(0, 0);
                        if (parts.Where((part, i) => !neutral[i].SequenceEqual(AuthorFitLocalPatch.PosedVertices(part.Skin))).Any())
                        {
                            result.Message = "试修改变了 0 档的实际蒙皮位置，请从当前候选继续手调。";
                            return result;
                        }
                        for (int i = 0; i < parts.Length; i++)
                            AuthorFitShading.WriteShapeOffsets(parts[i].Original, meshes[i], parts[i].Shape,
                                Scaled(parts[i].Offsets, strength), true);
                        for (int i = 0; i < parts.Length; i++) result.Meshes.Add(parts[i], meshes[i]);
                        result.After = result.Before + bodyChange;
                        result.Message = $"{states.Length} 组档位和姿势的身体交面 {result.Before} → {result.After}。衣片内部和相邻可见层均复核。";
                        return result;
                    }
                    if (!regressed) break;
                    bool restored = false;
                    foreach (var part in parts)
                        restored |= part.RestoreContacts(rollback[part], attempt < 2 ? .4f : 0f);
                    if (!restored) break;
                }
                result.Message = failingPair == null ? "没有找到通过复核且减少身体交面的试修。可以从当前候选继续手调。" :
                    "需要继续处理的交面包括 " + failingPair + "。可以从当前候选继续手调。";
                return result;
            }
            finally
            {
                for (int i = 0; i < parts.Length; i++)
                {
                    parts[i].Skin.sharedMesh = parts[i].Original;
                    if (!result.Meshes.ContainsKey(parts[i])) Object.DestroyImmediate(meshes[i]);
                }
            }

            void Advance(Sample state, string step, float fraction)
            {
                progress?.Invoke($"{step} · {state.Weight:g4} · {AuthorFitBuiltReview.PoseNames[state.Pose]}", fraction);
                sample(state.Weight, state.Pose);
            }
        }

        static bool Safe(Part part, Mesh mesh)
            => AuthorFitClearance.Safe(part.Geometry, mesh, part.Geometry.Positions, part.Original.triangles, part.Original);

        static Vector3[] Scaled(Vector3[] offsets, float strength) => offsets.Select(v => v * strength).ToArray();

        static AuthorFitBodySurface CaptureBody(SkinnedMeshRenderer body, float radius)
        {
            var baked = new Mesh();
            try
            {
                body.BakeMesh(baked, true);
                var world = body.localToWorldMatrix;
                var normals = world.inverse.transpose;
                return new AuthorFitBodySurface(Array.ConvertAll(baked.vertices, world.MultiplyPoint3x4),
                    Array.ConvertAll(baked.normals, normals.MultiplyVector),
                    Enumerable.Range(0, baked.subMeshCount).Select(slot => baked.GetTriangles(slot)).ToArray(), radius);
            }
            finally { Object.DestroyImmediate(baked); }
        }
    }
}
