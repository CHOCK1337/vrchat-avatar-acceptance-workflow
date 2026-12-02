using System;
using System.Linq;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorToeCoverageGeometry
    {
        internal static (Vector3[][] Deltas, byte Covered) MeasureSharedToes(Animator rig, SkinnedMeshRenderer body,
            SkinnedMeshRenderer sock, Renderer shoe, float bias, AuthorParentFollow follow)
        {
            var frames = FootFrames(rig, out var feet, out var calves);
            var inner = Read(body, feet, frames, false, follow);
            var outer = Read(sock, feet, frames, false, follow);
            var shell = Read(shoe, calves, frames, true, follow);
            byte sides = ShoeSides(frames, shell.Points, shell.Faces, shell.Sides);
            if (Enumerable.Range(1, 2).Any(side => (sides & side) != 0 &&
                (SideFaces(inner, (byte)side, false).Length == 0 || SideFaces(outer, (byte)side, false).Length == 0)))
                throw new InvalidOperationException("鞋面有一侧缺少可确认的身体或袜层。");

            int split = inner.Points.Length;
            var pair = new Geometry
            {
                Points = inner.Points.Concat(outer.Points).ToArray(),
                Sides = inner.Sides.Concat(outer.Sides).ToArray(),
                Faces = inner.Faces.Concat(outer.Faces.Select(vertex => vertex + split)).ToArray()
            };
            var joint = Measure(frames, pair, shell, bias);
            Vector3[] Layer(SkinnedMeshRenderer part, int start)
            {
                var layer = new Result
                {
                    Marked = joint.Marked.Skip(start).Take(part.sharedMesh.vertexCount).ToArray(),
                    Deltas = joint.Deltas.Skip(start).Take(part.sharedMesh.vertexCount).ToArray()
                };
                ToMeshDeltas(part, layer);
                return layer.Deltas;
            }
            return (new[] { Layer(body, 0), Layer(sock, split) }, sides);
        }

        internal sealed class SockSections
        {
            const int SectionCount = 89;
            const float SectionStart = -.20f;
            const float SectionStep = .025f;

            readonly Frame[] frames;
            readonly Vector3[][] bodyPoints;
            readonly CrossSection[][] bodySections, sockSections;
            readonly byte[] sides;
            readonly byte covered;

            internal SockSections(Animator rig, SkinnedMeshRenderer body, SkinnedMeshRenderer sock,
                AuthorParentFollow follow, byte covered)
            {
                this.covered = covered;
                frames = FootFrames(rig, out var feet, out var calves);
                var skin = Read(body, feet, frames, false, follow);
                var cover = Read(sock, calves, frames, false, follow);
                sides = skin.Sides;
                bodyPoints = frames.Select(frame => LocalPoints(skin.Points, frame)).ToArray();
                bodySections = frames.Select((_, i) => Sections(skin, bodyPoints[i], (byte)(i + 1))).ToArray();
                sockSections = frames.Select((frame, i) => Sections(cover, LocalPoints(cover.Points, frame), (byte)(i + 1))).ToArray();
            }

            static Vector3[] LocalPoints(Vector3[] points, Frame frame) =>
                Array.ConvertAll(points, point => frame.Local(point) / frame.Length);

            static CrossSection[] Sections(Geometry layer, Vector3[] points, byte side)
            {
                var indices = SideFaces(layer, side, false);
                return Enumerable.Range(0, SectionCount).Select(row =>
                    Slice(points, indices, SectionStart + row * SectionStep)).ToArray();
            }

            internal Vector3[] Inset(SkinnedMeshRenderer body, float start, float full, float retainedSpan, float maximum)
            {
                var delta = new Vector3[sides.Length];
                for (int side = 0; side < frames.Length; side++)
                {
                    if ((covered & (side + 1)) == 0) continue;
                    var frame = frames[side];
                    var rail = new Vector4[SectionCount];
                    var last = new Vector4(1, 0, 1, 0);
                    int gap = 0;
                    for (int row = 0; row < rail.Length; row++)
                    {
                        var inner = bodySections[side][row];
                        var outer = sockSections[side][row];
                        if (inner.Valid && outer.Valid)
                        {
                            var x = InsetAxis(inner.XMin, inner.XMax, outer.XMin, outer.XMax, retainedSpan);
                            var y = InsetAxis(inner.Floor, inner.Top, outer.Floor, outer.Top, retainedSpan);
                            last = new Vector4(x.x, x.y, y.x, y.y);
                            gap = 0;
                        }
                        else if (++gap > 4) last = new Vector4(1, 0, 1, 0);
                        rail[row] = last;
                    }

                    // Smooth the changes between sampled sections so the inner layer keeps continuous seams.
                    for (int pass = 0; pass < 3; pass++)
                    {
                        var previous = rail;
                        rail = (Vector4[])previous.Clone();
                        for (int row = 1; row < rail.Length - 1; row++)
                            rail[row] = (previous[row - 1] + 2 * previous[row] + previous[row + 1]) * .25f;
                    }
                    for (int i = 0; i < delta.Length; i++)
                    {
                        var point = bodyPoints[side][i];
                        if (sides[i] != side + 1 || point.z <= start || point.z > 1.8f) continue;
                        float sample = Mathf.Clamp((point.z - SectionStart) / SectionStep, 0, rail.Length - 1);
                        int row = (int)sample;
                        var map = Vector4.Lerp(rail[row], rail[Mathf.Min(row + 1, rail.Length - 1)], sample - row);
                        var move = new Vector2(map.x * point.x + map.y - point.x, map.z * point.y + map.w - point.y);
                        move = Vector2.ClampMagnitude(move, maximum) * Mathf.SmoothStep(0, 1, Mathf.InverseLerp(start, full, point.z));
                        delta[i] = (frame.Right * move.x + frame.Up * move.y) * frame.Length;
                    }
                }
                var correction = new Result { Marked = delta.Select(move => move.sqrMagnitude > 0).ToArray(), Deltas = delta };
                ToMeshDeltas(body, correction);
                return delta;
            }

            // Leave already-contained sections in place. Use positive scaling and the smallest translation
            // that moves the inner interval into the chosen part of the sock.
            internal static Vector2 InsetAxis(float innerMin, float innerMax, float outerMin, float outerMax, float retainedSpan)
            {
                float width = outerMax - outerMin;
                if (innerMax - innerMin <= .002f || width <= .010f) return new Vector2(1, 0);
                float pad = width * (1 - retainedSpan) * .5f;
                float scale = Mathf.Min(1, (width - 2 * pad) / (innerMax - innerMin));
                float low = outerMin + pad - scale * innerMin;
                float high = outerMax - pad - scale * innerMax;
                return new Vector2(scale, low <= high ? Mathf.Clamp(0, low, high) : (low + high) * .5f);
            }
        }
    }
}
