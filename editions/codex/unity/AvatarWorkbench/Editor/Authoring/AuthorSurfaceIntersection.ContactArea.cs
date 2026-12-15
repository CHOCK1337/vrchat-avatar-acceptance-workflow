using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorSurfaceIntersection
    {
        internal static (int Slot, int Triangle)[] ContactArea(IEnumerable<Result> frames)
            => frames.SelectMany(frame => frame.FirstContacts).Distinct()
                .OrderBy(face => face.Slot).ThenBy(face => face.Triangle).ToArray();

        internal static Mesh CaptureContactArea(Renderer renderer, (int Slot, int Triangle)[] contacts)
        {
            var surface = Capture(renderer, -1);
            var vertices = new List<Vector3>(contacts.Length * 3);
            foreach (var face in contacts)
            {
                if ((uint)face.Slot >= (uint)surface.Indices.Length ||
                    (uint)face.Triangle >= (uint)(surface.Indices[face.Slot].Length / 3))
                    throw new InvalidOperationException("动作记录的衣面已改变，请重新取样。");

                var indices = surface.Indices[face.Slot];
                int i = face.Triangle * 3;
                var a = surface.ToWorld.MultiplyPoint3x4(surface.Points[indices[i]]);
                var b = surface.ToWorld.MultiplyPoint3x4(surface.Points[indices[i + 1]]);
                var c = surface.ToWorld.MultiplyPoint3x4(surface.Points[indices[i + 2]]);
                var normal = Vector3.Cross(b - a, c - a);
                if (!float.IsFinite(normal.sqrMagnitude) || normal.sqrMagnitude == 0) continue;
                // Offset the marker towards the front of the same face so native depth can still occlude it.
                var lift = normal.normalized * .00035f;
                vertices.Add(a + lift); vertices.Add(b + lift); vertices.Add(c + lift);
            }
            if (vertices.Count == 0) return null;
            var overlay = new Mesh { hideFlags = HideFlags.HideAndDontSave, name = "Motion contact area" };
            if (vertices.Count > ushort.MaxValue) overlay.indexFormat = IndexFormat.UInt32;
            overlay.SetVertices(vertices);
            overlay.SetIndices(Enumerable.Range(0, vertices.Count).ToArray(), MeshTopology.Triangles, 0);
            return overlay;
        }
    }
}
