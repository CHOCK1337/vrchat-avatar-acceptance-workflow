using System;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    // Compare the sleeve's inner contour with the body on the same slice and ray.
    // Every vertex at that slice and angle receives the same displacement, including both sides of the fabric.
    internal static class AuthorFitMeasuredSections
    {
        const int Slices = 23, Rays = 72, Spread = 4;
        const float First = .06f, Last = .94f, Step = (Last - First) / (Slices - 1);
        static readonly float[] Margins = { .009f, .006f, .014f };
        static readonly Vector2[] Directions = new Vector2[Rays];
        internal static int Variants => Margins.Length;

        static AuthorFitMeasuredSections()
        {
            for (int i = 0; i < Rays; i++)
            {
                float angle = 2 * Mathf.PI * i / Rays;
                Directions[i] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            }
        }

        internal sealed class Contour
        {
            internal readonly float[,] Inner = new float[Slices, Rays], Outer = new float[Slices, Rays];

            internal Contour(Vector3[] points, int[] faces, float length)
            {
                float reach = length * .54f;
                for (int face = 0; face < faces.Length; face += 3)
                {
                    var a = points[faces[face]];
                    var b = points[faces[face + 1]];
                    var c = points[faces[face + 2]];
                    float low = Mathf.Min(a.y, Mathf.Min(b.y, c.y));
                    float high = Mathf.Max(a.y, Mathf.Max(b.y, c.y));
                    if (high <= length * First || low > length * Last) continue;

                    for (int row = 0; row < Slices; row++)
                    {
                        float y = length * (First + row * Step);
                        if (y < low || y >= high) continue;
                        bool sameSide = (a.y <= y) == (b.y <= y);
                        var start = sameSide ? Cut(c, a, y) : Cut(a, b, y);
                        var end = sameSide ? Cut(c, b, y) : Cut((a.y <= y) == (c.y <= y) ? b : a, c, y);
                        var edge = end - start;
                        float numerator = Cross(start, edge);
                        for (int ray = 0; ray < Rays; ray++)
                        {
                            var direction = Directions[ray];
                            float denominator = Cross(direction, edge);
                            if (Mathf.Abs(denominator) < 1e-9f) continue;
                            float fraction = Cross(start, direction) / denominator;
                            if (fraction < -1e-5f || fraction > 1f + 1e-5f) continue;
                            float distance = numerator / denominator;
                            if (distance <= 0f || distance >= reach) continue;
                            if (Inner[row, ray] == 0f || distance < Inner[row, ray]) Inner[row, ray] = distance;
                            if (distance > Outer[row, ray]) Outer[row, ray] = distance;
                        }
                    }
                }
            }
        }

        static Vector2 Cut(Vector3 a, Vector3 b, float y)
        {
            float t = (y - a.y) / (b.y - a.y);
            return new Vector2(a.x + t * (b.x - a.x), a.z + t * (b.z - a.z));
        }

        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        internal static float[,] Clearance(Contour body, Contour cloth, float length, int variant)
        {
            var needed = new float[Slices, Rays];
            int usableRows = 0;
            bool any = false;
            for (int row = 0; row < Slices; row++)
            {
                // A sparse set of hits may be a flap or an opening, rather than a layer that surrounds this bone.
                int coverage = 0;
                for (int ray = 0; ray < Rays; ray++)
                    if (body.Outer[row, ray] > 0f && cloth.Inner[row, ray] > 0f) coverage++;
                if (coverage < Rays / 2) continue;
                usableRows++;
                for (int ray = 0; ray < Rays; ray++)
                {
                    float skin = body.Outer[row, ray], lining = cloth.Inner[row, ray];
                    if (skin <= 0f || lining <= 0f) continue;
                    float amount = Mathf.Clamp(skin + length * Margins[variant] - lining, 0f, length * .035f);
                    needed[row, ray] = amount;
                    any |= amount > 0f;
                }
            }
            return usableRows >= 3 && any ? Smooth(needed) : null;
        }

        static float[,] Smooth(float[,] needed)
        {
            var widened = new float[Slices, Rays];
            for (int row = 0; row < Slices; row++)
            for (int ray = 0; ray < Rays; ray++)
            {
                float max = 0;
                for (int axial = -1; axial <= 1; axial++)
                for (int angular = -Spread; angular <= Spread; angular++)
                {
                    float weight = 1f - .30f * Math.Abs(axial) - .40f * Math.Abs(angular) / Spread;
                    int neighbor = Mathf.Clamp(row + axial, 0, Slices - 1);
                    max = Mathf.Max(max, weight * needed[neighbor, (ray + angular + Rays) % Rays]);
                }
                widened[row, ray] = max;
            }

            float Arc(int row, int ray) => (widened[row, (ray + Rays - 1) % Rays] +
                2f * widened[row, ray] + widened[row, (ray + 1) % Rays]) * .25f;
            var smoothed = new float[Slices, Rays];
            for (int row = 0; row < Slices; row++)
            for (int ray = 0; ray < Rays; ray++)
                smoothed[row, ray] = (Arc(Mathf.Max(0, row - 1), ray) + 6f * Arc(row, ray) +
                    Arc(Mathf.Min(Slices - 1, row + 1), ray)) * .125f;
            return smoothed;
        }

        internal static Vector2 Offset(float[,] clearance, Vector3 point, float length)
        {
            var across = new Vector2(point.x, point.z);
            float along = point.y / length;
            if (along <= .02f || along >= .99f || across.sqrMagnitude <= 1e-12f) return Vector2.zero;
            float axial = Mathf.Clamp((along - First) / Step, 0f, Slices - 1);
            float angle = Mathf.Repeat(Mathf.Atan2(point.z, point.x) / (2 * Mathf.PI) * Rays, Rays);
            int row = Mathf.Min(Mathf.FloorToInt(axial), Slices - 2);
            int ray = Mathf.FloorToInt(angle) % Rays, adjacent = (ray + 1) % Rays;
            float arc = angle - Mathf.Floor(angle);
            float offset = Mathf.Lerp(Mathf.Lerp(clearance[row, ray], clearance[row, adjacent], arc),
                Mathf.Lerp(clearance[row + 1, ray], clearance[row + 1, adjacent], arc), axial - row);
            float taper = Mathf.Clamp01((along - .02f) / .08f) * Mathf.Clamp01((.99f - along) / .08f);
            return across.normalized * (offset * taper);
        }
    }
}
