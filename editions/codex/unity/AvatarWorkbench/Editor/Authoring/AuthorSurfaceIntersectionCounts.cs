
using System;
using System.Threading;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorSurfaceIntersection
    {
        // Fixed geometry for one frozen diagnostic pose. The caller creates a fresh frame for
        // each pose and for each garment it solves, so earlier accepted garments are recaptured.
        internal sealed class CountFrame
        {
            readonly Renderer moving;
            readonly Vector3 origin;
            readonly PreparedLayer[] layers;

            internal CountFrame(Renderer moving, params Renderer[] opponents)
            {
                this.moving = moving;
                origin = moving.localToWorldMatrix.MultiplyPoint3x4(Vector3.zero);
                layers = new PreparedLayer[opponents.Length];
                for (int i = 0; i < layers.Length; i++)
                {
                    Validate(moving, -1, opponents[i], -1);
                    layers[i] = new PreparedLayer(AtOrigin(opponents[i], origin));
                }
            }

            // Bake the changing garment once, then compare that same trial to each fixed layer.
            internal Func<int, long, long> CaptureMoving()
            {
                if (!origin.Equals(moving.localToWorldMatrix.MultiplyPoint3x4(Vector3.zero)))
                    throw new InvalidOperationException("衣片的取样位置已改变，请重新取样。");
                var faces = AtOrigin(moving, origin);
                return (layer, limit) => layers[layer].Count(faces, limit);
            }
        }

        static Face[] AtOrigin(Renderer renderer, Vector3 origin)
        {
            var captured = Capture(renderer, -1);
            TransformPoints(captured, origin, CancellationToken.None);
            var faces = Faces(captured, CancellationToken.None, out _);
            if (faces.Length == 0)
                throw new InvalidOperationException("所选槽没有可计算的有效三角面。");
            return faces;
        }

        sealed class PreparedLayer
        {
            readonly Face[] faces;
            readonly Node tree;
            readonly int[] order;

            internal PreparedLayer(Face[] faces)
            {
                this.faces = faces;
                tree = IndexFaces(faces, CancellationToken.None, out order);
            }

            // With a limit, this is the exact count up to that limit. A rejected trial only
            // needs enough crossings to prove it exceeded an allowed pose or layer budget.
            internal long Count(Face[] moving, long limit)
            {
                if (limit <= 0) return 0;
                long hits = 0;
                foreach (var face in moving)
                {
                    hits += Visit(tree, face, faces, order, null, CancellationToken.None, limit - hits);
                    if (hits >= limit) break;
                }
                return hits;
            }
        }
    }
}
