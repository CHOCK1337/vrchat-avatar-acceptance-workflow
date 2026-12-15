using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        internal (Vector3[] Delta, int[] Before, int[] After, float[] WornWeights, string RearCoverage) RefineForefoot(
            GameObject authored, SkinnedMeshRenderer authoredBody, Renderer authoredShoe, Renderer[] authoredRetained,
            AuthorToeCoverageVariant.LayerRecord shape, (int Index, int Worn) switchState,
            Func<Vector3[], float[], bool> safeShape, Action<string, float> progress, bool refineHeel = false)
        {
            SampleToggle(switchState.Index, switchState.Worn);
            string Relative(Component part) => UnityEditor.AnimationUtility.CalculateTransformPath(part.transform, authored.transform);
            var shoe = ResolveBuiltToePart(authoredShoe, copy.transform, Relative(authoredShoe), "鞋面");
            var skin = ResolveBuiltToePart(authoredBody, copy.transform, Relative(authoredBody), "身体") as SkinnedMeshRenderer;
            var basis = authoredBody.sharedMesh;
            if (!skin || !Shown(skin) || !Shown(shoe) || !skin.sharedMesh.isReadable ||
                !AuthorMeshFold.SameGeometry(AuthorMeshFold.Capture(basis), skin.sharedMesh) ||
                !AuthorFitLimbClearance.SameShapeFrames(basis, skin.sharedMesh))
                throw new InvalidOperationException("构建改变了身体网格或当前穿着。可继续使用已有脚型，或在候选中手动适配。");

            var rig = copy.GetComponent<Animator>();
            var authoredRig = authored.GetComponent<Animator>();
            var parents = new AuthorParentFollow(rig.transform);
            var rest = copy.GetComponentsInChildren<Transform>(true)
                .Select(t => (Bone: t, Position: t.localPosition, Rotation: t.localRotation, Scale: t.localScale)).ToArray();
            void Pose(int index)
            {
                foreach (var t in rest)
                {
                    t.Bone.SetLocalPositionAndRotation(t.Position, t.Rotation);
                    t.Bone.localScale = t.Scale;
                }
                AuthorFitBuiltReview.SetPose(rig, authoredRig, index, parents);
            }

            Pose(1);
            var foot = AuthorToeCoverageGeometry.SampleShoe(rig, shoe, parents);
            var side = AuthorNativeFootPose.VertexSides(rig, skin);
            var world = AuthorFitLocalPatch.PosedVertices(skin);
            var local = new Vector3[world.Length];
            var zone = new List<Vector3>();
            for (int i = 0; i < side.Length; i++)
            {
                if ((side[i] & foot.Covered) == 0) continue;
                var frame = foot.Frames[side[i] - 1];
                local[i] = frame.Local(world[i]);
                if (local[i].z >= .52f * frame.Length) zone.Add(world[i]);
            }
            if (zone.Count == 0) throw new InvalidOperationException("所选鞋没有可确认的前掌蒙皮。");

            float length = foot.Frames.Max(f => f.Length);
            var center = (foot.Frames[0].Ankle + foot.Frames[1].Ankle) * .5f;
            var frontPivot = center + rig.transform.up * (.08f * length);
            float frontDistance = Mathf.Max(9f * length, 1.8f * Vector3.Distance(foot.Frames[0].Ankle, foot.Frames[1].Ankle));
            var viewport = new Rect(0, 0, 520, 490);
            var angles = new[] { new Vector2(-28, 18), new Vector2(31, 17), new Vector2(0, -26), new Vector2(-15, 54) };
            var buffer = new Texture2D(520, 490, TextureFormat.RGB24, false) { hideFlags = HideFlags.HideAndDontSave };
            var original = skin.sharedMesh;
            int nativeKey = shape == null ? -1 : original.GetBlendShapeIndex(shape.shape);
            var trial = Instantiate(original);
            var weights = AuthorFitLimbClearance.ShapeWeights(skin);
            void Use(Mesh mesh)
            {
                skin.sharedMesh = mesh;
                AuthorFitLimbClearance.RestoreWeights(skin, weights);
            }
            void View(Vector2 angle)
            {
                preview.Yaw = angle.x; preview.Pitch = angle.y; preview.Dirty = true;
            }
            void Aim(Vector3 pivot, float distance, Vector2 angle)
            {
                preview.Pivot = pivot;
                preview.Distance = distance;
                View(angle);
            }
            try
            {
                var bounds = new Bounds(zone[0], Vector3.zero);
                foreach (var point in zone) bounds.Encapsulate(point);
                bounds.Expand(.44f * length);
                var retained = authoredRetained.Select(r => ResolveBuiltToePart(r, copy.transform, Relative(r), "保留袜层"))
                    .Where(Shown).ToArray();
                var layers = copy.GetComponentsInChildren<Renderer>(true)
                    .Where(r => r != skin && Shown(r) && (r == shoe || r.bounds.Intersects(bounds) || retained.Contains(r)))
                    .ToArray();
                var retainedIndices = Enumerable.Range(0, layers.Length).Where(i => retained.Contains(layers[i])).ToArray();
                (AuthorSurfaceIntersection.CountFrame Frame, long[] Limits) CaptureContacts()
                {
                    var frame = new AuthorSurfaceIntersection.CountFrame(skin, layers);
                    var limits = AuthorFitLocalPatch.Read(frame.CaptureMoving(), layers.Length);
                    if (nativeKey >= 0 && retainedIndices.Length > 0)
                    {
                        skin.SetBlendShapeWeight(nativeKey, shape.originalWeight);
                        try
                        {
                            var count = frame.CaptureMoving();
                            foreach (int i in retainedIndices) limits[i] = Math.Min(limits[i], count(i, limits[i]));
                        }
                        finally { skin.SetBlendShapeWeight(nativeKey, weights[nativeKey]); }
                    }
                    return (frame, limits);
                }
                bool PreservesContacts((AuthorSurfaceIntersection.CountFrame Frame, long[] Limits) baseline)
                {
                    var count = baseline.Frame.CaptureMoving();
                    return !baseline.Limits.Where((limit, i) => count(i, limit + 1) > limit).Any();
                }
                var standing = CaptureContacts();

                var regions = new RectInt[angles.Length];
                var without = new Color32[angles.Length][];
                var frameSize = new Vector2Int(buffer.width, buffer.height);
                Color32[] WithoutBody(RectInt region)
                {
                    skin.enabled = false;
                    try { return ReadRegion(viewport, region, buffer, frameSize); }
                    finally { skin.enabled = true; }
                }
                RectInt ProjectFootArea(AuthorToeCoverageGeometry.Frame f, float width, float low, float high,
                    float rear, float front)
                {
                    var points = new List<Vector3>(8);
                    foreach (float x in new[] { -width, width })
                    foreach (float y in new[] { low, high })
                    foreach (float z in new[] { rear, front })
                        points.Add(preview.Project(f.Ankle + f.Length * (f.Right * x + f.Up * y + f.Forward * z)));
                    float left = points.Min(p => p.x), right = points.Max(p => p.x);
                    float floor = points.Min(p => p.y), top = points.Max(p => p.y);
                    return ToReadback(new Rect(left, 1 - top, right - left, top - floor), frameSize.x, frameSize.y);
                }
                for (int i = 0; i < angles.Length; i++)
                {
                    Aim(frontPivot, frontDistance, angles[i]);
                    preview.Render(viewport);
                    var a = ProjectFootArea(foot.Frames[0], .58f, -.83f, .07f, .84f, 1.90f);
                    var b = ProjectFootArea(foot.Frames[1], .58f, -.83f, .07f, .84f, 1.90f);
                    regions[i] = new RectInt(Mathf.Min(a.xMin, b.xMin), Mathf.Min(a.yMin, b.yMin),
                        Mathf.Max(a.xMax, b.xMax) - Mathf.Min(a.xMin, b.xMin),
                        Mathf.Max(a.yMax, b.yMax) - Mathf.Min(a.yMin, b.yMin));
                    if (regions[i].width == 0 || regions[i].height == 0)
                        throw new InvalidOperationException("前掌已离开核对画面，请使用站姿或手动接手。");
                    without[i] = WithoutBody(regions[i]);
                }

                int[] Appearance() => angles.Select((angle, i) => {
                    Aim(frontPivot, frontDistance, angle);
                    return CountChanged(ReadRegion(viewport, regions[i], buffer, frameSize), without[i]);
                }).ToArray();

                var before = Appearance();
                var vertices = original.vertices;
                var inverses = AuthorFitClearance.SkinInverses(skin);
                var delta = new Vector3[vertices.Length];
                var adjusted = (Vector3[])vertices.Clone();
                void SetTrial(float width, float reach, float height, float heelLift = 0, float heelWidth = 1,
                    float instepDepth = 0)
                {
                    for (int i = 0; i < delta.Length; i++)
                    {
                        if ((side[i] & foot.Covered) == 0) continue;
                        var f = foot.Frames[side[i] - 1];
                        var point = local[i];
                        var heel = NativeHeelDelta(point, f.Length, heelLift, heelWidth);
                        var d = NativeForefootDelta(point, f.Length, width, reach, height) + heel +
                            NativeInstepDelta(point + heel, f.Length, instepDepth);
                        delta[i] = inverses[i].MultiplyVector(f.Right * d.x + f.Up * d.y + f.Forward * d.z);
                        adjusted[i] = vertices[i] + delta[i];
                    }
                    trial.vertices = adjusted;
                    trial.RecalculateBounds();
                }
                var candidates = new List<(float Width, float Reach, float Height, int[] Pixels)>();
                Use(trial);
                int beforeTotal = before.Sum();
                foreach (float width in new[] { 1f, .94f, .86f, .76f })
                foreach (float reach in refineHeel ? new[] { .94f, .87f, .79f, .71f, .64f, .59f } :
                    new[] { .94f, .87f, .79f, .71f })
                foreach (float height in new[] { 0f, -.035f, .035f })
                {
                    progress?.Invoke("对照鞋头、鞋口和鞋底", .52f);
                    SetTrial(width, reach, height);
                    var pixels = Appearance();
                    if (pixels.Sum() < beforeTotal && !pixels.Where((v, i) => v > before[i]).Any() &&
                        PreservesContacts(standing) && safeShape(delta, weights))
                        candidates.Add((width, reach, height, pixels));
                }
                if (candidates.Count == 0 && !refineHeel)
                    throw new InvalidOperationException("所选脚型未找到各取景不退化、且保留鞋与袜层交面的前掌方案。可试其他脚型或接手调整。");

                Use(original);
                var poses = Enumerable.Range(0, AuthorFitBuiltReview.PoseNames.Length).Where(p => p != 1).ToArray();
                var contacts = poses.Select(p => { Pose(p); return CaptureContacts(); }).ToArray();
                bool PreservesPoses() => Enumerable.Range(0, poses.Length).All(i =>
                {
                    int pose = poses[i];
                    progress?.Invoke("复核 " + AuthorFitBuiltReview.PoseNames[pose] + " 的鞋与邻衣", .54f);
                    Pose(pose);
                    return PreservesContacts(contacts[i]);
                });

                var extraViews = new List<(int Pose, Vector2 Angle, Vector3 Pivot, float Distance, RectInt Region,
                    Color32[] Hidden, bool Sole)>();
                if (refineHeel)
                    foreach (int pose in new[] { 1, 3 })
                    {
                        Pose(pose);
                        var feet = AuthorToeCoverageGeometry.PreviewFootFrames(rig);
                        if (feet == null) throw new InvalidOperationException("当前姿势无法确认脚跟方向。可手动接手。");
                        for (int s = 0; s < feet.Length; s++)
                        {
                            if ((foot.Covered & (s + 1)) == 0) continue;
                            var f = feet[s];
                            float distance = 4.3f * f.Length;
                            void AddView(bool sole, Vector3 direction, Vector3 pivot, float low, float high, float rear, float front)
                            {
                                var view = Quaternion.LookRotation(direction, Vector3.up).eulerAngles;
                                var angle = new Vector2(view.y, view.x);
                                Aim(pivot, distance, angle);
                                preview.Render(viewport);
                                var region = ProjectFootArea(f, .61f, low, high, rear, front);
                                if (region.width <= 0 || region.height <= 0)
                                    throw new InvalidOperationException("鞋底或脚背离开了复核画面。可手动接手。");
                                extraViews.Add((pose, angle, pivot, distance, region, WithoutBody(region), sole));
                            }
                            AddView(true, f.Forward * .36f - f.Up * .93f,
                                f.Ankle + f.Length * (.18f * f.Forward - .42f * f.Up), -1.08f, .08f, -.48f, .74f);
                            AddView(false, f.Forward * .54f + f.Up * .83f,
                                f.Ankle + f.Length * (.72f * f.Forward - .22f * f.Up), -.62f, .15f, .30f, 1.14f);
                        }
                    }
                int[] ExtraAppearance()
                {
                    int current = -1;
                    return extraViews.Select(view =>
                    {
                        if (current != view.Pose) { Pose(view.Pose); current = view.Pose; }
                        Aim(view.Pivot, view.Distance, view.Angle);
                        return CountChanged(ReadRegion(viewport, view.Region, buffer, frameSize), view.Hidden);
                    }).ToArray();
                }
                var extraBefore = refineHeel ? ExtraAppearance() : Array.Empty<int>();
                bool Increased(int[] pixels, int[] baseline) => pixels.Where((n, i) => n > baseline[i]).Any();
                if (refineHeel) candidates.Add((1f, 1f, 0f, before));
                Use(trial);
                foreach (var candidate in candidates.OrderBy(c => c.Pixels.Sum()))
                {
                    SetTrial(candidate.Width, candidate.Reach, candidate.Height);
                    if (!PreservesPoses()) continue;
                    if (!refineHeel) return (delta, before, candidate.Pixels, weights, null);

                    var extra = ExtraAppearance();
                    var bestFront = candidate.Pixels;
                    int[] bestExtra = Increased(extra, extraBefore) ? null : extra;
                    var best = (Lift: 0f, Width: 1f, Instep: 0f);
                    if (extra.Sum() > 0 || bestExtra == null)
                    {
                        foreach (float lift in new[] { 0f, .34f, .50f, .64f, .74f })
                        foreach (float width in new[] { 1f, .88f, .76f })
                        foreach (float depth in new[] { 0f, .28f, .46f, .64f })
                        {
                            if (lift == 0 && width == 1 && depth == 0) continue;
                            progress?.Invoke("复核站立和屈膝时左右脚底与脚背的遮盖", .55f);
                            SetTrial(candidate.Width, candidate.Reach, candidate.Height, lift, width, depth);
                            var measured = ExtraAppearance();
                            if (Increased(measured, extraBefore) || bestExtra != null && measured.Sum() >= bestExtra.Sum()) continue;
                            Pose(1);
                            var front = Appearance();
                            if (Increased(front, candidate.Pixels) || !PreservesContacts(standing) ||
                                !safeShape(delta, weights) || !PreservesPoses()) continue;
                            best = (lift, width, depth);
                            bestFront = front;
                            bestExtra = measured;
                        }
                    }
                    if (bestExtra == null || bestFront.Sum() >= beforeTotal && bestExtra.Sum() >= extraBefore.Sum()) continue;
                    SetTrial(candidate.Width, candidate.Reach, candidate.Height, best.Lift, best.Width, best.Instep);
                    string Pixels(int[] all, bool sole) =>
                        string.Join(" / ", all.Where((_, index) => extraViews[index].Sole == sole));
                    string rearSummary = $" 站立、屈膝时逐脚核对皮肤变化像素。后跟与足弓 {Pixels(extraBefore, true)} → {Pixels(bestExtra, true)}。"
                        + $" 脚背 {Pixels(extraBefore, false)} → {Pixels(bestExtra, false)}。";
                    return (delta, before, bestFront, weights, rearSummary);
                }
                throw new InvalidOperationException(refineHeel
                    ? "试修未同时改善遮盖并通过鞋和邻衣的逐姿检查。可换脚型或手动接手。"
                    : "站姿下可改善鞋头，但所有方案都在其他姿势增加了鞋或邻衣穿插。可换脚型或手动接手。");
            }
            finally
            {
                Use(original);
                DestroyImmediate(trial);
                DestroyImmediate(buffer);
            }
        }

        internal static Vector3 NativeForefootDelta(Vector3 point, float length, float width, float reach, float height)
        {
            float blend = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.52f, .92f, point.z / length));
            return blend * new Vector3(point.x * (width - 1), height * length,
                (point.z - .52f * length) * (reach - 1));
        }

        internal static Vector3 NativeHeelDelta(Vector3 point, float length, float lift, float width)
        {
            float rear = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.38f, .92f, point.z / length));
            float depth = Mathf.Max(0, -.08f * length - point.y);
            float low = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0, .30f * length, depth));
            return rear * new Vector3(point.x * (width - 1) * low, lift * depth, 0);
        }

        internal static Vector3 NativeInstepDelta(Vector3 point, float length, float depth)
        {
            float z = point.z / length;
            float midfoot = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.13f, .50f, z)) *
                (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.80f, 1.23f, z)));
            float underAnkle = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.02f, .26f, point.y / length));
            float height = Mathf.Max(0, point.y + .43f * length);
            return Vector3.down * (midfoot * underAnkle * height * depth);
        }
    }
}
