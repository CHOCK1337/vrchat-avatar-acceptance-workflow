using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorFitSectionClearance
    {
        static readonly (HumanBodyBones Upper, HumanBodyBones Lower, HumanBodyBones End)[] Limbs =
        {
            (HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot),
            (HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot),
            (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand),
            (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand),
        };
        const float First = .06f, Last = .94f, JointOverlap = .16f;
        static readonly float[] Levels = { -JointOverlap, -.08f, 0f, First, .15f, .25f, .35f, .45f, .55f,
            .65f, .75f, .85f, Last, 1f, 1.08f, 1f + JointOverlap };
        const int Angles = 24;

        internal static Vector3 ContactAxis(Animator rig, SkinnedMeshRenderer cloth, Vector3 center, IEnumerable<int> contacts)
        {
            var segments = Limbs.SelectMany(limb => new[] { (limb.Upper, limb.Lower), (limb.Lower, limb.End) })
                .Select(pair => (rig.GetBoneTransform(pair.Item1), rig.GetBoneTransform(pair.Item2)));
            return ContactAxis(segments, cloth.sharedMesh, cloth.bones, center, contacts);
        }

        internal static Vector3 ContactAxis(IEnumerable<(Transform From, Transform To)> segments, Mesh mesh, Transform[] bones,
            Vector3 center, IEnumerable<int> contacts)
        {
            var weights = mesh.GetAllBoneWeights();
            var counts = mesh.GetBonesPerVertex();
            var offsets = new int[counts.Length + 1];
            for (int i = 0; i < counts.Length; i++) offsets[i + 1] = offsets[i] + counts[i];
            var support = new float[bones.Length];
            foreach (int vertex in contacts.Distinct())
                for (int i = offsets[vertex]; i < offsets[vertex + 1]; i++)
                    support[weights[i].boneIndex] += weights[i].weight;
            float required = support.Sum() * .5f;
            if (required <= 0f) return Vector3.zero;
            float nearest = float.PositiveInfinity;
            var result = Vector3.zero;
            foreach (var (from, to) in segments)
            {
                if (!from || !to || !to.IsChildOf(from)) continue;
                var span = to.position - from.position;
                if (span.sqrMagnitude <= Mathf.Epsilon) continue;
                float influence = 0f;
                for (int i = 0; i < bones.Length; i++)
                {
                    var bone = bones[i];
                    if (bone && (bone == from || bone == to || bone.IsChildOf(from) && !bone.IsChildOf(to)))
                        influence += support[i];
                }
                if (influence < required) continue;
                var closest = from.position + span * Mathf.Clamp01(Vector3.Dot(center - from.position, span) / span.sqrMagnitude);
                float distance = (center - closest).sqrMagnitude;
                if (distance >= nearest) continue;
                nearest = distance;
                result = span.normalized;
            }
            return result;
        }

        // Proposals keep the original skin weights and leave the end of a sleeve/stocking in place.
        // The caller still checks the complete candidate against the other layers and poses.
        internal static Vector3[][] Propose(Animator rig, SkinnedMeshRenderer cloth, SkinnedMeshRenderer body,
            Vector3[] rest, Vector3[] world, int[] faces, int[] seam, Matrix4x4[] inverses)
        {
            var bones = cloth.bones;
            var joints = Limbs.Select(limb => (Upper: rig.GetBoneTransform(limb.Upper),
                Lower: rig.GetBoneTransform(limb.Lower), End: rig.GetBoneTransform(limb.End))).ToArray();
            var slots = Enumerable.Repeat(-1, bones.Length).ToArray();
            var tip = new bool[bones.Length];
            for (int l = 0; l < joints.Length; l++)
            {
                var (upper, lower, end) = joints[l];
                if (!upper || !lower || !end || !lower.IsChildOf(upper) || !end.IsChildOf(lower) ||
                    !bones.Contains(lower)) continue;
                for (int b = 0; b < bones.Length; b++)
                {
                    var bone = bones[b];
                    if (!bone) continue;
                    bool terminal = bone == end || bone.IsChildOf(end);
                    if (bone != upper && bone != lower && !terminal) continue;
                    slots[b] = l;
                    tip[b] = terminal;
                }
            }
            if (!slots.Any(slot => slot >= 0)) return Array.Empty<Vector3[]>();

            var mesh = cloth.sharedMesh;
            var weights = mesh.GetAllBoneWeights();
            var counts = mesh.GetBonesPerVertex();
            var offsets = new int[counts.Length + 1];
            for (int i = 0; i < counts.Length; i++) offsets[i + 1] = offsets[i] + counts[i];
            var islands = AuthorFitLimbClearance.WeldedIslands(rest, faces);
            var vertexIsland = new int[rest.Length];
            var islandTriangles = new List<int>[islands.Length];
            for (int i = 0; i < islands.Length; i++)
            {
                islandTriangles[i] = new List<int>();
                foreach (int vertex in islands[i]) vertexIsland[vertex] = i;
            }
            for (int t = 0; t < faces.Length; t += 3)
            {
                var indices = islandTriangles[vertexIsland[faces[t]]];
                indices.Add(faces[t]); indices.Add(faces[t + 1]); indices.Add(faces[t + 2]);
            }
            var projectedCloth = new Vector3[joints.Length * 2][];
            var projectedSkin = new Vector3[projectedCloth.Length][];
            var profiles = new float[joints.Length * 2][,];
            var skinContours = new AuthorFitMeasuredSections.Contour[profiles.Length];
            var measuredUpper = Enumerable.Range(0, AuthorFitMeasuredSections.Variants).Select(_ => new Vector3[rest.Length]).ToArray();
            var measuredLower = Enumerable.Range(0, AuthorFitMeasuredSections.Variants).Select(_ => new Vector3[rest.Length]).ToArray();
            var upperMoves = new Vector3[rest.Length];
            var lowerMoves = new Vector3[rest.Length];
            var upperJoined = new Vector3[rest.Length];
            var lowerJoined = new Vector3[rest.Length];
            bool joinsJoint = false;
            var baked = new Mesh();
            try
            {
                body.BakeMesh(baked, true);
                var skin = Array.ConvertAll(baked.vertices, body.localToWorldMatrix.MultiplyPoint3x4);
                var skinFaces = baked.triangles;
                for (int group = 0; group < islands.Length; group++)
                {
                    var island = islands[group];
                    var influence = new float[joints.Length];
                    var anchorWeight = new float[bones.Length];
                    foreach (int vertex in island)
                        for (int b = offsets[vertex]; b < offsets[vertex + 1]; b++)
                        {
                            var weight = weights[b];
                            int side = slots[weight.boneIndex];
                            if (side >= 0) influence[side] += weight.weight;
                            anchorWeight[weight.boneIndex] += weight.weight;
                        }
                    int limb = Array.IndexOf(influence, influence.Max());
                    if (influence[limb] < island.Length * .9f) continue;
                    var (upper, lower, end) = joints[limb];
                    var islandFaces = islandTriangles[group].ToArray();
                    bool hasUpper = Sample(upper, lower, upperMoves, upperJoined, true);
                    bool hasLower = Sample(lower, end, lowerMoves, lowerJoined, false);
                    if (hasUpper && hasLower) joinsJoint = true;
                    else
                        foreach (int vertex in island)
                        {
                            upperJoined[vertex] = upperMoves[vertex];
                            lowerJoined[vertex] = lowerMoves[vertex];
                        }

                    bool Sample(Transform from, Transform to, Vector3[] moves, Vector3[] joined, bool proximal)
                    {
                        var axis = to.position - from.position;
                        float length = axis.magnitude;
                        if (!(length > Mathf.Epsilon)) return false;
                        axis /= length;
                        var x = Vector3.ProjectOnPlane(rig.transform.right, axis);
                        if (x.sqrMagnitude < .1f) x = Vector3.ProjectOnPlane(rig.transform.up, axis);
                        x.Normalize();
                        var z = Vector3.Cross(x, axis);
                        int segment = limb * 2 + (proximal ? 0 : 1);
                        Vector3[] Project(Vector3[] verticesToProject) =>
                            Array.ConvertAll(verticesToProject, point =>
                            {
                                var offset = point - from.position;
                                return new Vector3(Vector3.Dot(offset, x), Vector3.Dot(offset, axis), Vector3.Dot(offset, z));
                            });
                        var posed = projectedCloth[segment] ??= Project(world);
                        var sections = AuthorGenericFit.TraceSections(posed, islandFaces, length, Levels);
                        if (sections.Where((_, index) => Levels[index] >= First && Levels[index] <= Last)
                            .Count(row => row.X.Diameter > 0 && row.Z.Diameter > 0) < 2) return false;
                        var sectionSkin = projectedSkin[segment] ??= Project(skin);
                        var profile = profiles[segment] ??= Profile(sectionSkin, skinFaces, length);
                        float anchored = 0f;
                        for (int bone = 0; bone < bones.Length; bone++)
                            if (bones[bone] == from) anchored += anchorWeight[bone];
                        if (anchored >= island.Length * .9f)
                        {
                            var bodyContour = skinContours[segment] ??= new AuthorFitMeasuredSections.Contour(sectionSkin, skinFaces, length);
                            var clothContour = new AuthorFitMeasuredSections.Contour(posed, islandFaces, length);
                            var measured = proximal ? measuredUpper : measuredLower;
                            for (int trial = 0; trial < measured.Length; trial++)
                            {
                                var gap = AuthorFitMeasuredSections.Clearance(bodyContour, clothContour, length, trial);
                                if (gap == null) continue;
                                foreach (int i in island)
                                {
                                    int root = seam[i];
                                    var offset = AuthorFitMeasuredSections.Offset(gap, posed[root], length);
                                    measured[trial][i] = inverses[root].MultiplyVector(offset.x * x + offset.y * z);
                                }
                            }
                        }
                        float begin = proximal ? First : -JointOverlap;
                        float end = proximal ? 1f + JointOverlap : Last;
                        foreach (int i in island)
                        {
                            int root = seam[i];
                            var point = posed[root];
                            float along = point.y / length;
                            float radius = new Vector2(point.x, point.z).magnitude;
                            if (along <= begin || along >= end || !(radius > 0f)) continue;
                            float terminal = 0;
                            for (int b = offsets[root]; b < offsets[root + 1]; b++)
                                if (tip[weights[b].boneIndex]) terminal += weights[b].weight;
                            var angle = Mathf.Atan2(point.z, point.x);
                            float skinRadius = Radius(profile, along, angle);
                            if (!(skinRadius > 0f) || skinRadius > length * .5f) continue;
                            float amount = Mathf.Clamp(skinRadius + length * .006f - radius, 0, length * .065f);
                            if (amount == 0) continue;
                            var outward = (point.x * x + point.z * z) / radius;
                            var delta = inverses[root].MultiplyVector(outward * (amount * (1f - terminal)));
                            moves[i] = delta * Window(along, First, Last, .10f, .12f);
                            joined[i] = delta * Window(along, begin, end,
                                proximal ? .10f : 2 * JointOverlap, proximal ? 2 * JointOverlap : .12f);
                        }
                        return true;
                    }
                }
            }
            finally { Object.DestroyImmediate(baked); }

            var proposals = new List<Vector3[]>();
            for (int trial = 0; trial < measuredUpper.Length; trial++)
            {
                var upper = measuredUpper[trial];
                var lower = measuredLower[trial];
                if (upper.Any(move => move != Vector3.zero) && lower.Any(move => move != Vector3.zero))
                {
                    AddProposal(upper, lower, 1f);
                    AddProposal(upper, null, 1f);
                    AddProposal(null, lower, 1f);
                }
                else AddProposal(upper, lower, 1f);
            }
            AddOptions(upperMoves, lowerMoves);
            if (joinsJoint) AddOptions(upperJoined, lowerJoined);
            if (upperMoves.Any(move => move != Vector3.zero)) AddOptions(null, lowerMoves);
            return proposals.ToArray();

            void AddOptions(Vector3[] upper, Vector3[] lower)
            {
                foreach (float strength in new[] { 1f, .65f, 1.25f })
                    AddProposal(upper, lower, strength);
            }

            void AddProposal(Vector3[] upper, Vector3[] lower, float strength)
            {
                var points = new Vector3[rest.Length];
                bool edited = false;
                for (int i = 0; i < rest.Length; i++)
                {
                    var delta = (lower?[i] ?? Vector3.zero) + (upper?[i] ?? Vector3.zero);
                    points[i] = rest[i] + strength * delta;
                    edited |= points[i] != rest[i];
                }
                if (edited) proposals.Add(points);
            }
        }

        // When both segments wrap the joint, their two windows crossfade at the shared end.
        static float Window(float at, float first, float last, float fadeIn, float fadeOut) =>
            Mathf.SmoothStep(0, 1, (at - first) / fadeIn) * Mathf.SmoothStep(0, 1, (last - at) / fadeOut);

        static float[,] Profile(Vector3[] points, int[] faces, float length)
        {
            var radii = new float[Levels.Length, Angles];
            for (int i = 0; i < Angles / 4; i++)
            {
                var angle = 2 * Mathf.PI * i / Angles;
                float c = Mathf.Cos(angle), s = Mathf.Sin(angle);
                var rotated = Array.ConvertAll(points, p => new Vector3(c * p.x + s * p.z, p.y, c * p.z - s * p.x));
                var sections = AuthorGenericFit.TraceSections(rotated, faces, length, Levels);
                for (int j = 0; j < sections.Length; j++)
                {
                    var section = sections[j];
                    if (section.X.Diameter > 0)
                    {
                        radii[j, i] = section.X.Diameter * .5f + section.X.Center;
                        radii[j, i + Angles / 2] = section.X.Diameter * .5f - section.X.Center;
                    }
                    if (section.Z.Diameter > 0)
                    {
                        radii[j, i + Angles / 4] = section.Z.Diameter * .5f + section.Z.Center;
                        radii[j, i + Angles * 3 / 4] = section.Z.Diameter * .5f - section.Z.Center;
                    }
                }
            }
            return radii;
        }

        static float Radius(float[,] profile, float along, float angle)
        {
            int level = 0;
            while (Levels[level + 1] < along) level++;
            var sector = Mathf.Repeat(angle * Angles / (2 * Mathf.PI), Angles);
            int first = Mathf.FloorToInt(sector) % Angles, next = (first + 1) % Angles;
            float a = profile[level, first], b = profile[level, next];
            float c = profile[level + 1, first], d = profile[level + 1, next];
            if (!(a > 0 && b > 0 && c > 0 && d > 0)) return 0;
            float across = sector - Mathf.Floor(sector);
            return Mathf.Lerp(Mathf.Lerp(a, b, across), Mathf.Lerp(c, d, across),
                Mathf.InverseLerp(Levels[level], Levels[level + 1], along));
        }
    }
}
