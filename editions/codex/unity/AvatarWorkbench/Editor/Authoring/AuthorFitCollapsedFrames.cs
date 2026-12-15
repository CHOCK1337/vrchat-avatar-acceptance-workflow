using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    // Preserve the authored position of a whole component that a morph nearly collapses.
    // Neutral corrections would otherwise expand or invert the hidden cloth at that frame.
    internal sealed class AuthorFitCollapsedFrames
    {
        readonly Mesh source;
        readonly Vector3[] original;
        readonly int[][] retained;
        readonly Vector3[] positions, normals, tangents;
        internal int Count { get; }

        AuthorFitCollapsedFrames(Mesh source, Vector3[] original, int[][] retained)
        {
            this.source = source;
            this.original = original;
            this.retained = retained;
            Count = retained.Count(frame => frame.Length != 0);
            positions = new Vector3[original.Length];
            normals = new Vector3[original.Length];
            tangents = new Vector3[original.Length];
        }

        internal int[] Vertices(int frame) => retained[frame];

        internal static AuthorFitCollapsedFrames Capture(Mesh mesh, Vector3[] vertices, int[] faces)
        {
            if (mesh.blendShapeCount == 0) return null;
            const float maximumScale = .08f;
            var islands = AuthorFitLimbClearance.WeldedIslands(vertices, faces);
            var originalSize = islands.Select(island => Extent(island, vertices, null)).ToArray();
            var frames = new List<int[]>();
            var deltas = new Vector3[vertices.Length];
            bool found = false;
            for (int key = 0; key < mesh.blendShapeCount; key++)
            for (int frame = 0; frame < mesh.GetBlendShapeFrameCount(key); frame++)
            {
                mesh.GetBlendShapeFrameVertices(key, frame, deltas, null, null);
                var keep = new List<int>();
                for (int i = 0; i < islands.Length; i++)
                    if (originalSize[i] > 1e-12f && Extent(islands[i], vertices, deltas) <= maximumScale * maximumScale * originalSize[i])
                        keep.AddRange(islands[i]);
                found |= keep.Count != 0;
                frames.Add(keep.Count == 0 ? Array.Empty<int>() : keep.ToArray());
            }
            return found ? new AuthorFitCollapsedFrames(mesh, vertices, frames.ToArray()) : null;
        }

        static float Extent(int[] island, Vector3[] points, Vector3[] deltas)
        {
            int first = island[0];
            var bounds = new Bounds(points[first] + (deltas?[first] ?? Vector3.zero), Vector3.zero);
            foreach (int index in island)
                bounds.Encapsulate(points[index] + (deltas?[index] ?? Vector3.zero));
            return bounds.size.sqrMagnitude;
        }

        internal Vector3[] CopyPositions(int frame, Vector3[] deltas, Vector3[] edited)
        {
            if (retained[frame].Length == 0) return deltas;
            var result = (Vector3[])deltas.Clone();
            PreservePositions(retained[frame], original, edited, result);
            return result;
        }

        static void PreservePositions(int[] protectedVertices, Vector3[] original, Vector3[] edited, Vector3[] deltas)
        {
            foreach (int vertex in protectedVertices)
                deltas[vertex] = original[vertex] + deltas[vertex] - edited[vertex];
        }

        internal void WritePreviewFrames(Mesh target, Vector3[] edited)
        {
            target.ClearBlendShapes();
            int at = 0;
            for (int key = 0; key < source.blendShapeCount; key++)
            for (int frame = 0; frame < source.GetBlendShapeFrameCount(key); frame++)
            {
                source.GetBlendShapeFrameVertices(key, frame, positions, normals, tangents);
                PreservePositions(retained[at++], original, edited, positions);
                target.AddBlendShapeFrame(source.GetBlendShapeName(key), source.GetBlendShapeFrameWeight(key, frame),
                    positions, normals, tangents);
            }
        }
    }
}
