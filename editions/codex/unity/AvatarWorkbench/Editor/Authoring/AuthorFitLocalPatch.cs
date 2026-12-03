using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal sealed class AuthorFitLocalPatch : IDisposable
    {
        readonly SkinnedMeshRenderer cloth;
        readonly Renderer[] opponents;
        readonly Mesh original, probe;
        readonly float[] weights;
        readonly Vector3[] vertices, world;
        readonly Matrix4x4[] inverses;
        readonly int[] faces, seam;
        readonly AuthorMeshFold.Snapshot snapshot;
        readonly AuthorFitCollapsedFrames collapsed;
        readonly AuthorSurfaceIntersection.CountFrame[] frames;
        readonly AuthorSurfaceIntersection.EditedContactFrame[] selfFrames;
        readonly Action<int> pose;
        readonly int anchor;
        readonly AuthorFitVisibleSkin[] visibility;
        readonly Func<long> readAppearance;
        readonly Func<bool> checkAdditionalEvidence;
        readonly long initialAppearance;
        readonly AuthorFitShoeForefoot forefoot;
        readonly (int Key, float Weight)[] shapeStates;
        readonly int poseCount;
        static readonly float[] ReducedStrengths = { .8f, .6f, .4f, .2f };
        long bestAppearance;
        Vector3[] firstRejected;
        Func<bool[][], bool> protectsFailedFrames;
        Vector3[] restoredMotion;
        int restoredMotionVertices;
        bool restoredSectionFit;
        bool axialFallback;
        internal readonly int[] VisibleBefore;
        internal int[] VisibleAfter { get; private set; }
        internal bool Finished => Attempt >= Total ||
            (readAppearance != null || forefoot != null ? bestAppearance == 0 :
                visibility != null && VisibleAfter.All(remaining => remaining <= 0));
        internal bool Retrying => protectsFailedFrames != null;
        internal bool UsingAxialFallback => axialFallback;
        internal int ShapeStateCount => shapeStates?.Length ?? 1;
        internal int ProtectedShoeVertices => forefoot?.ProtectedVertices ?? 0;
        internal int PreservedCollapsedFrames => collapsed?.Count ?? 0;
        internal long AppearanceBefore => initialAppearance;
        internal long AppearanceAfter => bestAppearance;
        readonly int[] islandByVertex;
        readonly List<(Vector3 Center, float Radius, Vector3 Direction, float Move, int Island)> options =
            new List<(Vector3, float, Vector3, float, int)>();
        readonly List<(Vector3 Center, float Radius, Vector3 Direction, float Move, int Island)> axialOptions =
            new List<(Vector3, float, Vector3, float, int)>();
        readonly Vector3[][] sectionOptions = Array.Empty<Vector3[]>();
        internal int SelectedIslands { get; }
        internal readonly long[][] Before;
        internal long[][] After { get; private set; }
        internal Vector3[] Winner { get; private set; }
        internal bool[][] WinningFaces { get; private set; }
        internal bool SawSelfContactRegression { get; private set; }
        internal bool UsedSectionFit { get; private set; }
        internal int RestoredMotionVertices { get; private set; }
        internal int Attempt { get; private set; }
        int GeometricOptions => axialFallback ? axialOptions.Count : forefoot?.Count ?? (sectionOptions.Length + options.Count);
        internal int Total => GeometricOptions + (axialFallback ? 0 :
            (Retrying ? ReducedStrengths.Length : 0) + (restoredMotion != null ? 1 : 0));

        internal AuthorFitLocalPatch(Animator rig, SkinnedMeshRenderer renderer, Renderer[] layers,
            int selectedPose, Action<int> setPose, AuthorFitVisibleSkin[] visibility = null, Func<long> readAppearance = null,
            long initialAppearance = 0, Func<bool> checkAdditionalEvidence = null,
            byte shoeSides = 0, AuthorParentFollow parents = null, (int Key, float Weight)[] shapeStates = null,
            bool[] sourceContacts = null, SkinnedMeshRenderer sectionBody = null)
        {
            this.visibility = visibility;
            this.readAppearance = readAppearance;
            this.checkAdditionalEvidence = checkAdditionalEvidence;
            VisibleBefore = VisibleAfter = visibility?.Select(sample => sample?.Initial ?? -1).ToArray() ?? Array.Empty<int>();
            this.initialAppearance = bestAppearance = initialAppearance;
            cloth = renderer;
            opponents = layers;
            pose = setPose;
            anchor = selectedPose;
            this.shapeStates = shapeStates;
            original = cloth.sharedMesh;
            weights = AuthorFitLimbClearance.ShapeWeights(cloth);
            snapshot = AuthorMeshFold.Capture(original);
            vertices = snapshot.Positions;
            faces = snapshot.Indices.SelectMany(slot => slot).ToArray();
            collapsed = AuthorFitCollapsedFrames.Capture(original, vertices, faces);
            var points = new Dictionary<Vector3, int>();
            seam = new int[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                if (!points.TryGetValue(vertices[i], out var first)) points.Add(vertices[i], first = i);
                seam[i] = first;
            }

            poseCount = AuthorFitBuiltReview.PoseNames.Length;
            int count = poseCount * ShapeStateCount;
            frames = new AuthorSurfaceIntersection.CountFrame[count];
            selfFrames = new AuthorSurfaceIntersection.EditedContactFrame[count];
            Before = new long[count][];
            for (int i = 0; i < count; i++)
            {
                CheckPose(i);
                var f = frames[i] = new AuthorSurfaceIntersection.CountFrame(cloth, layers);
                Before[i] = Read(f.CaptureMoving(), layers.Length);
                selfFrames[i] = new AuthorSurfaceIntersection.EditedContactFrame(cloth);
            }

            if (shoeSides != 0)
            {
                CheckPose(1);
                forefoot = new AuthorFitShoeForefoot(rig, cloth, parents, shoeSides, vertices, faces, seam, sourceContacts);
                CheckPose(anchor);
                probe = Object.Instantiate(original);
                return;
            }

            CheckPose(anchor);
            var hips = rig.GetBoneTransform(HumanBodyBones.Hips).position;
            var head = rig.GetBoneTransform(HumanBodyBones.Head).position;
            float reach = Vector3.Distance(hips, head);
            if (!(reach > 0) || !float.IsFinite(reach)) throw new InvalidOperationException("本体比例无法用于局部修形。");
            Dictionary<int, Bounds> sectionAreas = null;
            if (visibility != null)
            {
                var visual = visibility[anchor];
                islandByVertex = AreasByIsland(vertices, faces, visual.ContactAreas, out var selected);
                sectionAreas = selected;
                SelectedIslands = selected.Count;
                if (SelectedIslands > 1)
                    foreach (var island in selected)
                        AddVisibleOptions(island.Value, visual.TowardCamera, rig, hips, reach, island.Key);
                AddVisibleOptions(visual.Area, visual.TowardCamera, rig, hips, reach, -1);
                foreach (var island in selected)
                {
                    var contacts = visual.ContactAreas.Where(contact => islandByVertex[contact.Vertex] == island.Key)
                        .Select(contact => contact.Vertex);
                    var axis = AuthorFitSectionClearance.ContactAxis(rig, cloth, island.Value.center, contacts);
                    if (axis != Vector3.zero) AddAxialOptions(island.Value, visual.TowardCamera, axis, reach, island.Key);
                }
            }
            else
            {
                var hits = AuthorSurfaceIntersection.Check(cloth, -1, layers[0], -1);
                if (hits.Samples.Count == 0)
                    throw new InvalidOperationException("当前姿势没有可试修的衣片交线。");
                var group = Cluster(hits.Samples.Select(hit => hit.WorldPoint).ToArray(), reach * .18f);
                var center = group.Aggregate(Vector3.zero, (a, b) => a + b) / group.Length;
                var extent = new Bounds(center, Vector3.zero);
                foreach (var p in group) extent.Encapsulate(p);
                float width = Mathf.Clamp(Mathf.Max(extent.size.x, extent.size.y, extent.size.z), reach * .06f, reach * .27f);
                Vector3 up = rig.transform.up;
                var outward = Vector3.ProjectOnPlane(center - hips, up).normalized;
                if (outward == Vector3.zero) outward = rig.transform.forward;
                foreach (var pivot in new[] { center, center + up * width * .21f, center + outward * width * .17f })
                foreach (float radius in new[] { .70f, 1.04f, 1.45f })
                foreach (float turn in new[] { 0, -36, 36, -72, 72 })
                foreach (float lift in new[] { 0f, .45f })
                foreach (float distance in new[] { .14f, .255f, .42f, .64f })
                {
                    var direction = (Quaternion.AngleAxis(turn, up) * outward + up * lift).normalized;
                    options.Add((pivot, radius * width, direction, distance * width, -1));
                }
            }
            world = PosedVertices(cloth);
            inverses = AuthorFitClearance.SkinInverses(cloth);
            if (sectionBody)
            {
                sectionOptions = AuthorFitSectionClearance.Propose(rig, cloth, sectionBody, vertices, world, faces, seam, inverses);
                if (sectionAreas != null)
                    sectionOptions = FocusSections(sectionOptions, sectionAreas, reach);
            }
            probe = Object.Instantiate(original);
        }

        Vector3[][] FocusSections(Vector3[][] proposals, Dictionary<int, Bounds> selected, float reach)
        {
            if (proposals.Length == 0) return proposals;
            var areas = selected.ToDictionary(pair => pair.Key, pair =>
                (Bounds: pair.Value, Fade: Mathf.Clamp(pair.Value.size.magnitude * .65f, reach * .035f, reach * .15f)));
            var weights = new float[vertices.Length];
            for (int i = 0; i < weights.Length; i++)
            {
                int root = seam[i];
                if (!areas.TryGetValue(islandByVertex[root], out var area)) continue;
                float distance = Mathf.Sqrt(area.Bounds.SqrDistance(world[root]));
                weights[i] = 1f - Mathf.SmoothStep(0f, 1f, distance / area.Fade);
            }

            var focused = new List<Vector3[]>(proposals.Length);
            foreach (var proposal in proposals)
            {
                bool moved = false;
                for (int i = 0; i < proposal.Length; i++)
                {
                    proposal[i] = Vector3.LerpUnclamped(vertices[i], proposal[i], weights[i]);
                    moved |= proposal[i] != vertices[i];
                }
                if (moved) focused.Add(proposal);
            }
            return focused.ToArray();
        }

        internal static int[] AreasByIsland(Vector3[] vertices, int[] faces,
            (int Vertex, Bounds Area)[] contacts, out Dictionary<int, Bounds> selected)
        {
            var islands = AuthorFitLimbClearance.WeldedIslands(vertices, faces);
            var owner = Enumerable.Repeat(-1, vertices.Length).ToArray();
            for (int index = 0; index < islands.Length; index++)
                foreach (int vertex in islands[index]) owner[vertex] = index;

            selected = new Dictionary<int, Bounds>();
            foreach (var contact in contacts)
            {
                int island = owner[contact.Vertex];
                if (island < 0) continue;
                if (selected.TryGetValue(island, out var bounds))
                {
                    bounds.Encapsulate(contact.Area);
                    selected[island] = bounds;
                }
                else selected.Add(island, contact.Area);
            }
            return owner;
        }

        void AddVisibleOptions(Bounds area, Vector3 view, Animator rig, Vector3 hips, float reach, int island)
        {
            var center = area.center;
            var size = area.size;
            float width = Mathf.Clamp(Mathf.Max(size.x, size.y, size.z), reach * .032f, reach * .13f);
            var up = rig.transform.up;
            var outward = Vector3.ProjectOnPlane(center - hips, up).normalized;
            var directions = new[] { view, outward, (outward + view).normalized,
                Quaternion.AngleAxis(25, up) * view, Quaternion.AngleAxis(-25, up) * view,
                (view + up * .3f).normalized, (view - up * .3f).normalized };
            foreach (var at in new[] { center, center + view * width * .22f, center - view * width * .18f })
            foreach (float radius in new[] { .69f, 1f, 1.4f, 1.9f, 2.55f })
            foreach (var dir in directions.Where(d => d != Vector3.zero).Distinct())
            foreach (float move in new[] { .09f, .17f, .26f, .42f, .60f })
                options.Add((at, width * radius, dir, width * move, island));
        }

        void AddAxialOptions(Bounds area, Vector3 view, Vector3 axis, float reach, int island)
        {
            // Retain the camera-facing component that covers the exposed cloth, but allow the
            // cuff to give along its weighted limb when there is little room under an outer sleeve.
            var size = area.size;
            float width = Mathf.Clamp(Mathf.Max(size.x, size.y, size.z), reach * .022f, reach * .10f);
            foreach (var center in new[] { area.center, area.center + axis * width * .28f, area.center - axis * width * .28f })
            foreach (float radius in new[] { .48f, .67f, .9f, 1.25f, 1.65f })
            foreach (float along in new[] { 1.2f, -.65f, .65f, -1.2f, 2.8f, -2.8f })
            foreach (float move in new[] { .055f, .12f, .20f, .32f, .50f, .70f })
                axialOptions.Add((center, radius * width, (view + along * axis).normalized, width * move, island));
        }

        // A small separated contact (e.g. a hem touching at the back) must not pull the patch across the garment.
        internal static Vector3[] Cluster(Vector3[] samples, float radius)
        {
            float limit = radius * radius;
            return samples.Select(p => samples.Where(q => (q - p).sqrMagnitude <= limit).ToArray())
                .OrderByDescending(group => group.Length).First();
        }

        internal static Vector3[] PosedVertices(SkinnedMeshRenderer renderer)
        {
            var baked = new Mesh();
            try
            {
                renderer.BakeMesh(baked, true);
                return Array.ConvertAll(baked.vertices, renderer.localToWorldMatrix.MultiplyPoint3x4);
            }
            finally { Object.DestroyImmediate(baked); }
        }

        internal static long[] Read(Func<int, long, long> count, int layers) =>
            Enumerable.Range(0, layers).Select(i => count(i, long.MaxValue)).ToArray();

        internal static bool LayersPreserved(long[] original, long[] candidate) =>
            candidate.Length == original.Length && !candidate.Where((value, i) => value > original[i]).Any();

        internal void SetShapeState(int state)
        {
            if (shapeStates != null)
                AuthorFitShoeForefoot.ApplyShapeState(cloth, weights, shapeStates[state]);
        }

        void CheckPose(int index)
        {
            pose(index % poseCount);
            SetShapeState(index / poseCount);
        }

        internal void Tick(int batch)
        {
            var trial = new Vector3[vertices.Length];
            WithProbe(() =>
            {
                while (batch-- > 0 && !Finished)
                {
                    int choice = Attempt++;
                    if (!axialFallback && restoredMotion != null)
                    {
                        if (choice == 0)
                        {
                            SetProbeVertices(restoredMotion);
                            Consider(restoredMotion);
                            if (Winner != null)
                            {
                                RestoredMotionVertices = restoredMotionVertices;
                                UsedSectionFit = restoredSectionFit;
                                Attempt = Total;
                            }
                            continue;
                        }
                        choice--;
                    }
                    bool isSection = !axialFallback && choice < sectionOptions.Length;
                    if (choice < GeometricOptions)
                    {
                        if (isSection) Array.Copy(sectionOptions[choice], trial, trial.Length);
                        else if (forefoot != null) forefoot.Fill(choice, trial, Winner);
                        else
                        {
                            var option = axialFallback ? axialOptions[choice] : options[choice - sectionOptions.Length];
                            float radiusSquared = option.Radius * option.Radius;
                            for (int i = 0; i < trial.Length; i++)
                            {
                                int j = seam[i];
                                if (option.Island >= 0 && islandByVertex[i] != option.Island)
                                {
                                    trial[i] = Winner?[i] ?? vertices[i];
                                    continue;
                                }
                                float blend = Mathf.Clamp01(1 - (world[j] - option.Center).sqrMagnitude / radiusSquared);
                                trial[i] = vertices[i] + inverses[j].MultiplyVector(option.Direction * (option.Move * blend * blend));
                            }
                        }
                    }
                    else
                    {
                        float strength = ReducedStrengths[choice - GeometricOptions];
                        for (int i = 0; i < trial.Length; i++)
                            trial[i] = Vector3.LerpUnclamped(vertices[i], firstRejected[i], strength);
                    }
                    SetProbeVertices(trial);
                    var previous = Winner;
                    Consider(trial, isSection);
                    if (Winner != previous) UsedSectionFit = isSection;
                }
            });
        }

        void SetProbeVertices(Vector3[] trial)
        {
            WriteTrialGeometry(probe, trial);
            if (collapsed == null) return;
            AuthorFitLimbClearance.RestoreWeights(cloth, weights);
        }

        internal void WriteTrialGeometry(Mesh target, Vector3[] trial)
        {
            target.vertices = trial;
            collapsed?.WritePreviewFrames(target, trial);
        }

        internal bool PreservesShapeFrames(Mesh target, Vector3[] trial) =>
            AuthorFitClearance.Safe(snapshot, target, trial, faces, collapsed == null ? null : original);

        internal void SearchAfterMotionFailure(Func<bool[][], bool> protects, Vector3[] restoredPoints, int restoredVertices)
        {
            axialFallback = false;
            firstRejected ??= Winner;
            protectsFailedFrames = protects;
            restoredMotion = restoredPoints;
            restoredMotionVertices = restoredVertices;
            restoredSectionFit = UsedSectionFit;
            RestoredMotionVertices = 0;
            Attempt = 0;
            Winner = null;
            UsedSectionFit = false;
            After = null;
            WinningFaces = null;
            VisibleAfter = VisibleBefore;
            bestAppearance = initialAppearance;
        }

        internal bool BeginAxialFallback()
        {
            if (!Retrying || axialFallback || Winner != null || axialOptions.Count == 0) return false;
            axialFallback = true;
            Attempt = 0;
            return true;
        }

        void WithProbe(Action test)
        {
            cloth.sharedMesh = probe;
            AuthorFitLimbClearance.RestoreWeights(cloth, weights);
            try { test(); }
            finally
            {
                cloth.sharedMesh = original;
                AuthorFitLimbClearance.RestoreWeights(cloth, weights);
            }
        }

        void Consider(Vector3[] trial, bool repairSectionContact = false)
        {
            var current = After ?? Before;
            var remaining = visibility == null ? null : new int[poseCount];
            long appearance = long.MaxValue;
            void RetrySection()
            {
                if (!repairSectionContact) return;
                var protectedTrial = ProtectSectionContacts(trial);
                if (protectedTrial != null) Consider(protectedTrial);
            }
            if (forefoot != null)
            {
                CheckPose(anchor);
                appearance = readAppearance();
                if (appearance >= bestAppearance) return;
            }
            bool CheckVisibility(int index)
            {
                var sample = visibility[index];
                if (sample == null) { remaining[index] = -1; return true; }
                CheckPose(index);
                var screened = sample.Check();
                remaining[index] = screened.Remaining;
                return screened.NewlyExposed == 0 && screened.Remaining <= VisibleAfter[index];
            }

            if (visibility != null && (!CheckVisibility(anchor) || remaining[anchor] >= VisibleBefore[anchor])) return;
            var measured = new Func<int, long, long>[frames.Length];
            long[] skin = new long[frames.Length];
            bool Body(int i)
            {
                CheckPose(i);
                measured[i] = frames[i].CaptureMoving();
                skin[i] = measured[i](0, Before[i][0] + 1);
                return skin[i] <= Before[i][0];
            }

            if (!Body(anchor)) return;
            if (readAppearance == null && (skin[anchor] >= Before[anchor][0] || skin[anchor] > current[anchor][0])) return;
            bool[][] edited = null;
            if (Retrying)
            {
                edited = AuthorSurfaceIntersection.EditedContactFrame.ChangedFaces(snapshot, trial);
                if (!protectsFailedFrames(edited)) return;
            }
            for (int i = 0; i < frames.Length; i++) if (i != anchor && !Body(i)) return;
            if (readAppearance == null && skin.Sum() >= current.Sum(row => row[0])) return;
            if (!PreservesShapeFrames(probe, trial)) return;
            if (visibility != null)
                for (int i = 0; i < poseCount; i++)
                    if (i != anchor && !CheckVisibility(i)) return;
            var upgrade = new long[frames.Length][];
            for (int i = 0; i < frames.Length; i++)
            {
                var counts = upgrade[i] = new long[Before[i].Length];
                counts[0] = skin[i];
                for (int j = 1; j < counts.Length; j++)
                {
                    counts[j] = measured[i](j, Before[i][j] + 1);
                    if (counts[j] <= Before[i][j]) continue;
                    RetrySection();
                    return;
                }
            }
            edited ??= AuthorSurfaceIntersection.EditedContactFrame.ChangedFaces(snapshot, trial);
            for (int i = 0; i < selfFrames.Length; i++)
            {
                CheckPose(i);
                if (selfFrames[i].Preserves(cloth, edited)) continue;
                SawSelfContactRegression = true;
                RetrySection();
                return;
            }
            if (readAppearance != null)
            {
                CheckPose(anchor);
                if (forefoot == null) appearance = readAppearance();
                if (appearance >= bestAppearance ||
                    (checkAdditionalEvidence != null && !checkAdditionalEvidence())) return;
                if (remaining != null) VisibleAfter = remaining;
                bestAppearance = appearance;
            }
            After = upgrade;
            Winner = (Vector3[])trial.Clone();
            WinningFaces = edited;
        }

        // Keep the section adjustment away from triangles that add a crossing of the cloth or a neighbour.
        Vector3[] ProtectSectionContacts(Vector3[] proposal)
        {
            var rollback = new AuthorFitContactRollback(vertices, snapshot.Indices);
            var points = proposal;
            for (int pass = 0; pass <= 3; pass++)
            {
                var (crosses, altered) = MarkPoseContacts(points, rollback, firstLayer: 1);
                if (!crosses) return points;
                if (!altered || pass == 3) break;
                points = rollback.Restore(proposal, out _);
                SetProbeVertices(points);
            }
            return null;
        }

        internal (bool Crosses, bool Anchored) MarkRollbackContacts(Vector3[] points, AuthorFitContactRollback rollback)
        {
            (bool Crosses, bool Anchored) result = default;
            WithProbe(() =>
            {
                SetProbeVertices(points);
                result = MarkPoseContacts(points, rollback, firstLayer: 0);
            });
            return result;
        }

        (bool Crosses, bool Anchored) MarkPoseContacts(Vector3[] points, AuthorFitContactRollback rollback, int firstLayer)
        {
            var edited = AuthorSurfaceIntersection.EditedContactFrame.ChangedFaces(snapshot, points);
            bool crosses = false, anchored = false;
            for (int i = 0; i < selfFrames.Length; i++)
            {
                CheckPose(i);
                var before = selfFrames[i];
                var after = new AuthorSurfaceIntersection.EditedContactFrame(cloth, edited);
                long limit = before.Count(edited);
                if (after.Count(edited, limit + 1) > limit)
                {
                    crosses = true;
                    anchored |= rollback.Protect(before.ContactsByFace(edited), after.ContactsByFace(edited));
                }

                var measure = frames[i].CaptureMoving();
                for (int layer = firstLayer; layer < opponents.Length; layer++)
                {
                    long baseline = Before[i][layer];
                    if (measure(layer, baseline + 1) <= baseline) continue;
                    crosses = true;
                    var other = opponents[layer];
                    var added = AuthorSurfaceIntersection.ContactCountsByFace(cloth, other);
                    cloth.sharedMesh = original;
                    try
                    {
                        AuthorFitLimbClearance.RestoreWeights(cloth, weights);
                        SetShapeState(i / poseCount);
                        var previous = AuthorSurfaceIntersection.ContactCountsByFace(cloth, other);
                        anchored |= rollback.Protect(previous, added, face => edited[face.Slot][face.Triangle]);
                    }
                    finally
                    {
                        cloth.sharedMesh = probe;
                        AuthorFitLimbClearance.RestoreWeights(cloth, weights);
                        SetShapeState(i / poseCount);
                    }
                }
            }
            return (crosses, anchored);
        }

        internal Mesh MakeMesh(Mesh basis, Vector3[] proposal = null)
        {
            proposal ??= Winner;
            if (proposal == null || !AuthorMeshFold.SameGeometry(snapshot, basis))
                throw new InvalidOperationException("试修网格无法安全对应原衣片。");
            var result = Object.Instantiate(basis);
            try
            {
                result.vertices = proposal;
                var retained = basis == original ? collapsed :
                    AuthorFitCollapsedFrames.Capture(basis, snapshot.Positions, faces);
                AuthorFitShading.Transport(result, snapshot.Positions, proposal, faces, retained);
                result.RecalculateBounds();
                result.name = basis.name + " · 局部修形";
                return result;
            }
            catch { Object.DestroyImmediate(result); throw; }
        }

        public void Dispose()
        {
            if (probe) Object.DestroyImmediate(probe);
        }
    }
}
