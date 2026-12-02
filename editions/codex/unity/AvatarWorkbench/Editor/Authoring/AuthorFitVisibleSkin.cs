using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed class AuthorFitVisibleSkin
    {
        const float DepthMargin = .0002f;
        readonly AuthorFootwearCamera camera;
        readonly Vector2Int frame;
        readonly RectInt region;
        readonly float[] bodyDepth;
        readonly bool[] visible, covered;
        readonly SkinnedMeshRenderer cloth;
        readonly int[] triangles;
        readonly (int Vertex, Vector2 Pixel)[] tracked;
        internal RectInt Region => region;
        internal readonly Bounds Area;
        internal readonly Vector3 TowardCamera;
        internal readonly int Initial;
        internal readonly (int Vertex, Bounds Area)[] ContactAreas;
        internal IReadOnlyList<bool> ConfirmedPixels => visible;

        internal Vector3[] ConfirmedWorldPoints() => Enumerable.Range(0, visible.Length)
            .Where(i => visible[i]).Select(i => WorldAt(i, bodyDepth[i])).ToArray();

        internal AuthorFitVisibleSkin(AuthorFootwearCamera camera, Vector2Int frame, RectInt region,
            Renderer body, SkinnedMeshRenderer cloth, Color32[] renderedOverlap, float maxDepth,
            bool trackSelection = false)
        {
            this.camera = camera;
            this.frame = frame;
            this.region = region;
            this.cloth = cloth;
            triangles = Triangles(cloth);
            bodyDepth = Depth(body, Triangles(body));
            var selectedFace = trackSelection ? new int[renderedOverlap.Length] : null;
            var fabricDepth = Depth(cloth, triangles, selectedFace);
            visible = ConfirmNearSkin(bodyDepth, fabricDepth, renderedOverlap, maxDepth);
            covered = bodyDepth.Select((b, i) => float.IsFinite(b) && fabricDepth[i] + DepthMargin < b).ToArray();

            var contactFaces = trackSelection ? new Dictionary<int, Bounds>() : null;
            Bounds box = default;
            Vector3 direction = Vector3.zero;
            int count = 0;
            for (int i = 0; i < visible.Length; i++)
            {
                if (!visible[i]) continue;
                var clothPoint = WorldAt(i, fabricDepth[i]);
                if (contactFaces != null)
                {
                    int face = selectedFace[i];
                    if (contactFaces.TryGetValue(face, out var area)) area.Encapsulate(clothPoint);
                    else area = new Bounds(clothPoint, Vector3.zero);
                    contactFaces[face] = area;
                }
                if (count++ == 0) box = new Bounds(clothPoint, Vector3.zero);
                else box.Encapsulate(clothPoint);
                direction += camera.ViewOrigin - clothPoint;
            }
            Area = box;
            TowardCamera = direction.normalized;
            Initial = count;
            if (contactFaces != null)
            {
                var pixels = ProjectedVertices(cloth);
                ContactAreas = contactFaces.Select(face => (triangles[face.Key], face.Value)).ToArray();
                tracked = contactFaces.Keys.SelectMany(face => new[]
                    { triangles[face], triangles[face + 1], triangles[face + 2] }).Distinct()
                    .Select(vertex => (vertex, (Vector2)pixels[vertex])).ToArray();
            }
            else ContactAreas = Array.Empty<(int, Bounds)>();
        }

        internal RectInt FollowSelection()
        {
            var next = ProjectedVertices(cloth);
            var movement = tracked.Where(sample => next[sample.Vertex].z > 0f && float.IsFinite(next[sample.Vertex].sqrMagnitude))
                .Select(sample => (Vector2)next[sample.Vertex] - sample.Pixel).ToArray();
            return FollowRegion(region, frame, movement);
        }

        internal static RectInt FollowRegion(RectInt original, Vector2Int frame, Vector2[] motion)
        {
            if (motion.Length == 0) return default;
            // Preserve the margin around all selected contact faces, including separated limbs.
            int left = Mathf.FloorToInt(Mathf.Clamp(original.xMin + motion.Min(point => point.x), 0, frame.x));
            int bottom = Mathf.FloorToInt(Mathf.Clamp(original.yMin + motion.Min(point => point.y), 0, frame.y));
            int right = Mathf.CeilToInt(Mathf.Clamp(original.xMax + motion.Max(point => point.x), 0, frame.x));
            int top = Mathf.CeilToInt(Mathf.Clamp(original.yMax + motion.Max(point => point.y), 0, frame.y));
            return new RectInt(left, bottom, right - left, top - bottom);
        }

        internal static float DepthLimit(Animator rig)
        {
            var head = rig.GetBoneTransform(HumanBodyBones.Head);
            var hips = rig.GetBoneTransform(HumanBodyBones.Hips);
            return Vector3.Distance(head.position, hips.position) * .04f;
        }

        internal Color32[] Overlay()
        {
            var mask = new Color32[visible.Length];
            for (int i = 0; i < mask.Length; i++)
                if (visible[i]) mask[i] = new Color32(255, 76, 31, 210);
            return mask;
        }

        Vector3 WorldAt(int index, float depth) => camera.Unproject(new Vector3(
            (region.x + index % region.width + .5f) / frame.x,
            (region.y + index / region.width + .5f) / frame.y, depth));

        internal (byte Sides, int Separated, int Outside) CompareForefoot(Animator rig,
            Color32[] exposed, Color32[] renderedOverlap, Color32[] overlay, float maxDepth)
        {
            var feet = AuthorToeCoverageGeometry.PreviewFootFrames(rig);
            if (feet == null) return default;
            var fabric = Depth(cloth, triangles);
            byte sides = 0;
            int separated = 0, outside = 0;
            for (int i = 0; i < exposed.Length; i++)
            {
                if (exposed[i].a == 0 || !float.IsFinite(bodyDepth[i])) continue;
                var point = WorldAt(i, bodyDepth[i]);
                byte side = AuthorToeCoverageGeometry.ForefootSide(point, feet);
                if (side == 0) continue;
                sides |= side;
                var foot = feet[side - 1];
                if (foot.Local(point).z < foot.Length) continue;
                if (!float.IsFinite(fabric[i])) outside++;
                else if (renderedOverlap[i].a != 0 && fabric[i] - bodyDepth[i] > maxDepth) separated++;
                else continue;
                overlay[i] = new Color32(61, 163, 255, 210);
            }
            return (sides, separated, outside);
        }

        internal (int Remaining, int NewlyExposed) Check()
        {
            var fabricDepth = Depth(cloth, triangles);
            int remaining = 0, newExposure = 0;
            for (int i = 0; i < fabricDepth.Length; i++)
            {
                // A triangle that moved away from a target pixel did not cover it.
                if (visible[i] && !(fabricDepth[i] + DepthMargin < bodyDepth[i])) remaining++;
                if (covered[i] && fabricDepth[i] > bodyDepth[i] + DepthMargin) newExposure++;
            }
            return (remaining, newExposure);
        }

        internal long MaterialDifference(Color32[] wearing, Color32[] withoutBody)
        {
            long sum = 0;
            for (int i = 0; i < visible.Length; i++)
            {
                if (!visible[i]) continue;
                sum += Math.Abs(wearing[i].r - withoutBody[i].r) + Math.Abs(wearing[i].g - withoutBody[i].g) +
                    Math.Abs(wearing[i].b - withoutBody[i].b);
            }
            return sum;
        }

        float[] Depth(Renderer renderer, int[] indices, int[] selectedFace = null) =>
            Rasterize(ProjectedVertices(renderer), indices, region, selectedFace);

        Vector3[] ProjectedVertices(Renderer renderer)
            => ProjectedVertices(renderer, camera, frame);

        internal static float[] RegionDepth(AuthorFootwearCamera camera, Vector2Int frame, RectInt region,
            Renderer renderer)
            => Rasterize(ProjectedVertices(renderer, camera, frame), Triangles(renderer), region);

        internal static bool[] BodyPixels(AuthorFootwearCamera camera, Vector2Int frame, RectInt region,
            SkinnedMeshRenderer body)
        {
            return RegionDepth(camera, frame, region, body).Select(float.IsFinite).ToArray();
        }

        static Vector3[] ProjectedVertices(Renderer renderer, AuthorFootwearCamera camera, Vector2Int frame)
        {
            var mesh = AuthorSurfaceIntersection.MeshOf(renderer);
            var points = renderer is SkinnedMeshRenderer skin ? AuthorFitLocalPatch.PosedVertices(skin) :
                mesh.vertices.Select(renderer.localToWorldMatrix.MultiplyPoint3x4).ToArray();
            var pixels = points.Select(camera.Project).ToArray();
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i].x *= frame.x;
                pixels[i].y *= frame.y;
            }
            return pixels;
        }

        static int[] Triangles(Renderer renderer)
        {
            var mesh = AuthorSurfaceIntersection.MeshOf(renderer);
            return Enumerable.Range(0, mesh.subMeshCount).Where(slot => mesh.GetTopology(slot) == MeshTopology.Triangles)
                .SelectMany(slot => mesh.GetTriangles(slot)).ToArray();
        }

        internal static bool[] ConfirmNearSkin(float[] body, float[] fabric, Color32[] renderedOverlap, float limit)
        {
            var mask = new bool[renderedOverlap.Length];
            for (int i = 0; i < mask.Length; i++)
            {
                float gap = fabric[i] - body[i];
                mask[i] = renderedOverlap[i].a != 0 && gap > DepthMargin && gap <= limit;
            }
            return mask;
        }

        internal static float[] Rasterize(Vector3[] points, int[] triangles, RectInt region, int[] selectedFace = null)
        {
            var result = Enumerable.Repeat(float.PositiveInfinity, region.width * region.height).ToArray();
            for (int k = 0; k < triangles.Length; k += 3)
            {
                var a = points[triangles[k]];
                var b = points[triangles[k + 1]];
                var c = points[triangles[k + 2]];
                if (!(a.z > 0 && b.z > 0 && c.z > 0) || !float.IsFinite(a.sqrMagnitude + b.sqrMagnitude + c.sqrMagnitude))
                    continue;
                int x0 = Mathf.Max(region.x, Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))));
                int y0 = Mathf.Max(region.y, Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y))));
                int x1 = Mathf.Min(region.xMax, Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
                int y1 = Mathf.Min(region.yMax, Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y))));
                if (x0 >= x1 || y0 >= y1) continue;
                float denom = Edge(a, b, c.x, c.y);
                if (Mathf.Abs(denom) <= 1e-8f) continue;
                for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    float u = Edge(b, c, x + .5f, y + .5f) / denom;
                    float v = Edge(c, a, x + .5f, y + .5f) / denom;
                    float w = 1 - u - v;
                    if (u < 0 || v < 0 || w < 0) continue;
                    float depth = 1f / (u / a.z + v / b.z + w / c.z);
                    int index = (y - region.y) * region.width + x - region.x;
                    if (!(depth < result[index])) continue;
                    result[index] = depth;
                    if (selectedFace != null) selectedFace[index] = k;
                }
            }
            return result;
        }

        static float Edge(Vector3 a, Vector3 b, float x, float y) =>
            (b.x - a.x) * (y - a.y) - (b.y - a.y) * (x - a.x);
    }
}
