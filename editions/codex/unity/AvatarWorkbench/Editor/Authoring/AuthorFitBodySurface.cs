using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    // A bounded nearest-surface query. Index triangles by their entire extent, including broad faces.
    internal sealed class AuthorFitBodySurface
    {
        readonly struct Face
        {
            internal readonly Vector3 A, B, C, Normal;
            internal Face(Vector3 a, Vector3 b, Vector3 c, Vector3 normal)
            { A = a; B = b; C = c; Normal = normal; }
        }
        readonly Dictionary<Vector3Int, List<int>> grid = new Dictionary<Vector3Int, List<int>>();
        readonly List<Face> faces = new List<Face>();
        readonly List<int> broad = new List<int>();
        readonly float cellSize;
        internal AuthorFitBodySurface(Vector3[] points, Vector3[] normals, int[][] slots, float distance)
        {
            cellSize = distance * 2;
            foreach (var slot in slots)
            for (var i = 0; i < slot.Length; i += 3)
            {
                var ia = slot[i]; var ib = slot[i + 1]; var ic = slot[i + 2];
                var a = points[ia]; var b = points[ib]; var c = points[ic];
                var cross = Vector3.Cross(b - a, c - a);
                var length = cross.magnitude;
                if (length <= 0) continue;
                var n = cross / length;
                if (normals.Length == points.Length && Vector3.Dot(n, normals[ia] + normals[ib] + normals[ic]) < 0) n = -n;
                var id = faces.Count;
                faces.Add(new Face(a, b, c, n));
                var padding = Vector3.one * distance;
                var low = Cell(Vector3.Min(a, Vector3.Min(b, c)) - padding);
                var high = Cell(Vector3.Max(a, Vector3.Max(b, c)) + padding);
                if ((long)(high.x - low.x + 1) * (high.y - low.y + 1) * (high.z - low.z + 1) > 256)
                { broad.Add(id); continue; }
                for (var x = low.x; x <= high.x; x++)
                for (var y = low.y; y <= high.y; y++)
                for (var z = low.z; z <= high.z; z++)
                {
                    var cell = new Vector3Int(x, y, z);
                    if (!grid.TryGetValue(cell, out var ids)) grid.Add(cell, ids = new List<int>());
                    ids.Add(id);
                }
            }
        }

        Vector3Int Cell(Vector3 p) => Vector3Int.FloorToInt(p / cellSize);

        internal bool Nearest(Vector3 point, float radius, out float signed, out Vector3 normal)
        {
            var best = radius * radius; var found = false;
            var resultNormal = Vector3.zero; var separation = 0f;
            void Search(List<int> candidates)
            {
                foreach (var id in candidates)
                {
                    var f = faces[id];
                    var q = Closest(point, f.A, f.B, f.C);
                    var displacement = point - q;
                    var d = displacement.sqrMagnitude;
                    if (d >= best) continue;
                    best = d;
                    separation = Vector3.Dot(displacement, f.Normal);
                    resultNormal = f.Normal;
                    found = true;
                }
            }
            if (grid.TryGetValue(Cell(point), out var local)) Search(local);
            Search(broad);
            normal = resultNormal;
            signed = separation;
            return found;
        }

        static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            var ab = b - a; var ac = c - a; var ap = p - a;
            var d1 = Vector3.Dot(ab, ap); var d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0 && d2 <= 0) return a;
            var bp = p - b;
            var d3 = Vector3.Dot(ab, bp); var d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0 && d4 <= d3) return b;
            var vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
            var cp = p - c;
            var d5 = Vector3.Dot(ab, cp); var d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0 && d5 <= d6) return c;
            var vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
            var va = d3 * d6 - d5 * d4;
            if (va <= 0 && d4 >= d3 && d5 >= d6) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
            var inv = 1f / (va + vb + vc);
            return a + ab * (vb * inv) + ac * (vc * inv);
        }
    }
}
