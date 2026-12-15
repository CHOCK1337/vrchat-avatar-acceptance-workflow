using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed class AuthorFitContactRollback
    {
        readonly Vector3[] original;
        readonly int[][] triangles;
        readonly HashSet<Vector3> protectedPositions = new HashSet<Vector3>();

        internal AuthorFitContactRollback(Vector3[] original, int[][] triangles)
        {
            this.original = original;
            this.triangles = triangles;
        }

        internal bool Protect(IReadOnlyDictionary<(int Slot, int Triangle), long> before,
            IReadOnlyDictionary<(int Slot, int Triangle), long> after,
            Func<(int Slot, int Triangle), bool> includes = null)
        {
            int count = protectedPositions.Count;
            bool hasNewFaces = after.Keys.Any(face => !before.ContainsKey(face) && (includes == null || includes(face)));
            foreach (var hit in after)
            {
                if (includes != null && !includes(hit.Key)) continue;
                if (before.TryGetValue(hit.Key, out long previous) && (hasNewFaces || hit.Value <= previous))
                    continue;
                var indices = triangles[hit.Key.Slot];
                for (int i = 0; i < 3; i++) protectedPositions.Add(original[indices[3 * hit.Key.Triangle + i]]);
            }
            return protectedPositions.Count > count;
        }

        internal Vector3[] Restore(Vector3[] proposed, out int restored)
        {
            restored = 0;
            var result = (Vector3[])proposed.Clone();
            for (int i = 0; i < result.Length; i++)
            {
                // Duplicate positions at UV and normal seams must move together.
                if (!protectedPositions.Contains(original[i]) || result[i].Equals(original[i])) continue;
                result[i] = original[i];
                restored++;
            }
            return result;
        }
    }
}
