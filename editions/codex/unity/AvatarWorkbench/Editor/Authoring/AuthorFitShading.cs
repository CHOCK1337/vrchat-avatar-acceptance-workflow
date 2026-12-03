using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorFitShading
    {
        sealed class Frame
        {
            internal string Name;
            internal float Weight;
            internal Vector3[] Positions, Normals, Tangents;
        }

        // Rotate authored split normals rather than welding UV seams or recalculating the entire mesh.
        static Quaternion[] Rotations(Vector3[] original, Vector3[] edited, int[] faces, Vector3[] offsets,
            Vector3[] editedOffsets = null)
        {
            var oldNormals = new Vector3[original.Length];
            var newNormals = new Vector3[original.Length];
            for (var i = 0; i < faces.Length; i += 3)
            {
                var a = faces[i]; var b = faces[i + 1]; var c = faces[i + 2];
                var offsetB = offsets == null ? Vector3.zero : offsets[b] - offsets[a];
                var offsetC = offsets == null ? Vector3.zero : offsets[c] - offsets[a];
                var n = Vector3.Cross(original[b] - original[a] + offsetB, original[c] - original[a] + offsetC);
                var nextB = editedOffsets == null ? offsetB : editedOffsets[b] - editedOffsets[a];
                var nextC = editedOffsets == null ? offsetC : editedOffsets[c] - editedOffsets[a];
                var m = Vector3.Cross(edited[b] - edited[a] + nextB, edited[c] - edited[a] + nextC);
                oldNormals[a] += n; oldNormals[b] += n; oldNormals[c] += n;
                newNormals[a] += m; newNormals[b] += m; newNormals[c] += m;
            }
            var rotations = new Quaternion[original.Length];
            for (var i = 0; i < rotations.Length; i++)
            {
                var a = oldNormals[i]; var b = newNormals[i];
                rotations[i] = a.sqrMagnitude > 0 && b.sqrMagnitude > 0
                    ? Quaternion.FromToRotation(a / a.magnitude, b / b.magnitude) : Quaternion.identity;
            }
            return rotations;
        }

        internal static void WriteShapeOffsets(Mesh source, Mesh edited, int shape, Vector3[] offsets, bool shading)
        {
            var points = source.vertices;
            var normals = shading ? source.normals : Array.Empty<Vector3>();
            var tangents = shading ? source.tangents : Array.Empty<Vector4>();
            var faces = shading ? source.triangles : null;
            float lastFrame = source.GetBlendShapeFrameWeight(shape, source.GetBlendShapeFrameCount(shape) - 1);
            var delta = new Vector3[points.Length];
            var normal = new Vector3[points.Length];
            var tangent = new Vector3[points.Length];
            edited.ClearBlendShapes();
            for (int key = 0; key < source.blendShapeCount; key++)
            for (int frame = 0; frame < source.GetBlendShapeFrameCount(key); frame++)
            {
                float weight = source.GetBlendShapeFrameWeight(key, frame);
                source.GetBlendShapeFrameVertices(key, frame, delta, normal, tangent);
                if (key == shape && weight > 0)
                {
                    var originalDelta = shading ? (Vector3[])delta.Clone() : null;
                    for (int i = 0; i < delta.Length; i++) delta[i] += (weight / lastFrame) * offsets[i];
                    if (shading)
                    {
                        var rotation = Rotations(points, points, faces, originalDelta, delta);
                        for (int i = 0; i < normals.Length; i++)
                            if (!rotation[i].Equals(Quaternion.identity)) normal[i] = rotation[i] * (normals[i] + normal[i]) - normals[i];
                        for (int i = 0; i < tangents.Length; i++)
                            if (!rotation[i].Equals(Quaternion.identity)) tangent[i] = rotation[i] * ((Vector3)tangents[i] + tangent[i]) - (Vector3)tangents[i];
                    }
                }
                edited.AddBlendShapeFrame(source.GetBlendShapeName(key), weight, delta, normal, tangent);
            }
        }

        internal static void Transport(Mesh mesh, Vector3[] original, Vector3[] edited, int[] faces,
            AuthorFitCollapsedFrames collapsed = null)
        {
            var n = mesh.normals; var t = mesh.tangents;
            if (n.Length == 0 && t.Length == 0)
            {
                collapsed?.WritePreviewFrames(mesh, edited);
                return;
            }
            var rot = Rotations(original, edited, faces, null);
            var finalNormals = (Vector3[])n.Clone(); var finalTangents = (Vector4[])t.Clone();
            for (var i = 0; i < n.Length; i++) finalNormals[i] = rot[i] * n[i];
            for (var i = 0; i < t.Length; i++)
            {
                Vector3 tangent = rot[i] * (Vector3)t[i];
                finalTangents[i] = new Vector4(tangent.x, tangent.y, tangent.z, t[i].w);
            }
            var frames = new List<Frame>();
            for (var shape = 0; shape < mesh.blendShapeCount; shape++)
            for (var frame = 0; frame < mesh.GetBlendShapeFrameCount(shape); frame++)
            {
                var f = new Frame { Name = mesh.GetBlendShapeName(shape), Weight = mesh.GetBlendShapeFrameWeight(shape, frame),
                    Positions = new Vector3[rot.Length], Normals = new Vector3[rot.Length], Tangents = new Vector3[rot.Length] };
                mesh.GetBlendShapeFrameVertices(shape, frame, f.Positions, f.Normals, f.Tangents);
                var editedOffsets = collapsed?.CopyPositions(frames.Count, f.Positions, edited);
                var frameRotation = Rotations(original, edited, faces, f.Positions, editedOffsets);
                if (collapsed != null)
                    foreach (int index in collapsed.Vertices(frames.Count)) frameRotation[index] = Quaternion.identity;
                f.Positions = editedOffsets ?? f.Positions;
                for (var i = 0; i < n.Length; i++) f.Normals[i] = frameRotation[i] * (n[i] + f.Normals[i]) - finalNormals[i];
                for (var i = 0; i < t.Length; i++) f.Tangents[i] = frameRotation[i] * ((Vector3)t[i] + f.Tangents[i]) - (Vector3)finalTangents[i];
                frames.Add(f);
            }
            if (n.Length > 0) mesh.normals = finalNormals;
            if (t.Length > 0) mesh.tangents = finalTangents;
            if (frames.Count == 0) return;
            mesh.ClearBlendShapes();
            foreach (var f in frames) mesh.AddBlendShapeFrame(f.Name, f.Weight, f.Positions, f.Normals, f.Tangents);
        }
    }
}
