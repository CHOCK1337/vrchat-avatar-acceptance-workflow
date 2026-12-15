using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorFitLayerClearance
    {
        internal sealed class Result
        {
            internal long[] BodyCounts;
            internal int AdjustedVertices;
            internal Renderer[] Conflicts;
        }

        sealed class Sample
        {
            internal AuthorSurfaceIntersection.CountFrame Frame;
            internal long[] Before;
            internal readonly Dictionary<int, Dictionary<(int Slot, int Triangle), long>> Contacts =
                new Dictionary<int, Dictionary<(int Slot, int Triangle), long>>();

            internal long[] Measure() => Count(Frame.CaptureMoving(), Before.Length, Before);

            internal static Sample Capture(Renderer garment, Renderer[] opponents)
            {
                var frame = new AuthorSurfaceIntersection.CountFrame(garment, opponents);
                return new Sample { Frame = frame, Before = Count(frame.CaptureMoving(), opponents.Length) };
            }

            static long[] Count(Func<int, long, long> count, int length, long[] limits = null)
            {
                var result = new long[length];
                for (int i = 0; i < length; i++) result[i] = count(i, limits == null ? long.MaxValue : limits[i] + 1);
                return result;
            }
        }

        internal static Renderer[] VisibleLayers(Transform root)
            => VisibleLayers(root.GetComponentsInChildren<Renderer>(true));

        internal static Renderer[] VisibleLayers(IEnumerable<Renderer> renderers)
        {
            return renderers.Where(r =>
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy || r.forceRenderingOff) return false;
                var mesh = AuthorSurfaceIntersection.MeshOf(r);
                if (!mesh || mesh.vertexCount == 0 || mesh.subMeshCount == 0) return false;
                bool hasFaces = false;
                for (int slot = 0; slot < mesh.subMeshCount; slot++)
                {
                    if (mesh.GetTopology(slot) != MeshTopology.Triangles) return false;
                    hasFaces |= mesh.GetIndexCount(slot) >= 3;
                }
                return hasFaces;
            }).ToArray();
        }

        // The first opponent is the body. Every opponent has a separate crossing limit in each pose.
        internal static Result KeepImprovement(Renderer garment, Mesh mesh, Renderer[] opponents, Action<Action> poses,
            AuthorMeshFold.Snapshot original, Vector3[] proposal, int[] indices, Action checkpoint,
            Func<Vector3[], Vector3[]> stabilize = null)
        {
            var rollback = new AuthorFitContactRollback(original.Positions, original.Indices);
            var conflicts = new HashSet<Renderer>();
            var result = new Result();
            try
            {
                mesh.vertices = original.Positions;
                var samples = Capture(garment, opponents, poses, checkpoint);
                long initial = samples.Sum(sample => sample.Before[0]);
                var active = proposal;
                mesh.vertices = active;
                var counts = new long[samples.Count];
                var lastAttempt = 4;
                bool partial = false;
                for (int attempt = 0; attempt <= lastAttempt; attempt++)
                {
                    if (attempt > 0 && !AuthorFitClearance.Safe(original, mesh, active, indices))
                    {
                        active = stabilize?.Invoke(active);
                        if (active == null && partial)
                        {
                            active = rollback.Restore(proposal, out _);
                            mesh.vertices = active;
                            if (!AuthorFitClearance.Safe(original, mesh, active, indices))
                                active = stabilize?.Invoke(active);
                            partial = false;
                        }
                        if (active == null) break;
                        mesh.vertices = active;
                    }
                    bool preserved = true;
                    int pose = 0;
                    poses(() =>
                    {
                        checkpoint?.Invoke();
                        var sample = samples[pose];
                        var current = sample.Measure();
                        counts[pose++] = current[0];
                        for (int layer = 0; layer < opponents.Length; layer++)
                        {
                            if (current[layer] <= sample.Before[layer]) continue;
                            preserved = false;
                            conflicts.Add(opponents[layer]);
                            var next = AuthorSurfaceIntersection.ContactCountsByFace(garment, opponents[layer]);
                            if (!sample.Contacts.TryGetValue(layer, out var before))
                            {
                                mesh.vertices = original.Positions;
                                try { before = AuthorSurfaceIntersection.ContactCountsByFace(garment, opponents[layer]); }
                                finally { mesh.vertices = active; }
                                sample.Contacts.Add(layer, before);
                            }
                            rollback.Protect(before, next);
                        }
                    });
                    if (preserved)
                    {
                        if (counts.Sum() < initial) result.BodyCounts = counts;
                        break;
                    }
                    if (attempt == lastAttempt) break;
                    var nextPoints = rollback.Restore(proposal, out var affected);
                    if (affected <= result.AdjustedVertices && !partial) break;
                    result.AdjustedVertices = affected;
                    // Give the constrained faces some movement before locking them at rest.
                    // An accepted adjustment still has to pass every pose and layer.
                    partial = attempt == 0;
                    if (partial)
                        for (int i = 0; i < nextPoints.Length; i++)
                            nextPoints[i] = Vector3.Lerp(nextPoints[i], proposal[i], .5f);
                    active = nextPoints;
                    mesh.vertices = active;
                }
                result.Conflicts = opponents.Where(conflicts.Contains).ToArray();
                return result;
            }
            finally
            {
                if (result.BodyCounts == null) mesh.vertices = original.Positions;
            }
        }

        // A processed mesh can agree with its authored mesh at rest and still use different pose or shape weights.
        internal static bool Preserves(Renderer garment, Mesh mesh, Vector3[] previous, Vector3[] proposal,
            Renderer[] opponents, Action<Action> poses, Action checkpoint)
        {
            List<Sample> samples;
            mesh.vertices = previous;
            try { samples = Capture(garment, opponents, poses, checkpoint); }
            finally { mesh.vertices = proposal; }
            bool preserved = true;
            int i = 0;
            poses(() =>
            {
                checkpoint?.Invoke();
                var sample = samples[i++];
                if (!preserved) return;
                var current = sample.Measure();
                preserved = !current.Where((n, layer) => n > sample.Before[layer]).Any();
            });
            return preserved;
        }

        static List<Sample> Capture(Renderer garment, Renderer[] opponents, Action<Action> poses, Action checkpoint)
        {
            var samples = new List<Sample>();
            poses(() =>
            {
                checkpoint?.Invoke();
                samples.Add(Sample.Capture(garment, opponents));
            });
            return samples;
        }
    }
}
