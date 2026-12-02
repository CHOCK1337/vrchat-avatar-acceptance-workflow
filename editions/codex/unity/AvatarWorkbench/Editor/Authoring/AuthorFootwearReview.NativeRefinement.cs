using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        internal (Vector3[] Delta, int[] Before, int[] After) RefineNativeForefoot(
            GameObject authored, SkinnedMeshRenderer authoredBody, Renderer authoredShoe, string menu,
            Func<Vector3[], bool> safeShape, Action<string, float> progress)
        {
            int control = AuthorGarmentFitReportReview.MenuIndex(toggleNames, menu);
            SampleToggle(control, 2);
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
            preview.Pivot = center + rig.transform.up * (.08f * length);
            preview.Distance = Mathf.Max(9f * length, 1.8f * Vector3.Distance(foot.Frames[0].Ankle, foot.Frames[1].Ankle));
            var viewport = new Rect(0, 0, 520, 490);
            var angles = new[] { new Vector2(-28, 18), new Vector2(31, 17), new Vector2(0, -26), new Vector2(-15, 54) };
            var buffer = new Texture2D(520, 490, TextureFormat.RGB24, false) { hideFlags = HideFlags.HideAndDontSave };
            var original = skin.sharedMesh;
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
            try
            {
                var bounds = new Bounds(zone[0], Vector3.zero);
                foreach (var point in zone) bounds.Encapsulate(point);
                bounds.Expand(.44f * length);
                var layers = copy.GetComponentsInChildren<Renderer>(true)
                    .Where(r => r != skin && Shown(r) && (r == shoe || r.bounds.Intersects(bounds))).ToArray();
                var contact = new AuthorSurfaceIntersection.CountFrame(skin, layers);
                var originalContacts = AuthorFitLocalPatch.Read(contact.CaptureMoving(), layers.Length);

                var regions = new RectInt[angles.Length];
                var without = new Color32[angles.Length][];
                var frameSize = new Vector2Int(buffer.width, buffer.height);
                for (int i = 0; i < angles.Length; i++)
                {
                    View(angles[i]); preview.Render(viewport);
                    var points = new List<Vector3>();
                    foreach (var f in foot.Frames)
                    foreach (float x in new[] { -.58f, .58f })
                    foreach (float y in new[] { -.83f, .07f })
                    foreach (float z in new[] { .84f, 1.90f })
                        points.Add(preview.Project(f.Ankle + f.Length * (f.Right * x + f.Up * y + f.Forward * z)));
                    float x0 = points.Min(p => p.x), x1 = points.Max(p => p.x);
                    float y0 = points.Min(p => p.y), y1 = points.Max(p => p.y);
                    regions[i] = ToReadback(new Rect(x0, 1 - y1, x1 - x0, y1 - y0), frameSize.x, frameSize.y);
                    if (regions[i].width == 0 || regions[i].height == 0)
                        throw new InvalidOperationException("前掌已离开核对画面，请使用站姿或手动接手。");
                    skin.enabled = false;
                    try { without[i] = ReadRegion(viewport, regions[i], buffer, frameSize); }
                    finally { skin.enabled = true; }
                }

                int[] Appearance() => angles.Select((angle, i) => {
                    View(angle);
                    return CountChanged(ReadRegion(viewport, regions[i], buffer, frameSize), without[i]);
                }).ToArray();

                var before = Appearance();
                int[] best = before;
                Vector3[] winner = null;
                var vertices = original.vertices;
                var inverses = AuthorFitClearance.SkinInverses(skin);
                Use(trial);
                foreach (float width in new[] { 1f, .94f, .86f, .76f })
                foreach (float reach in new[] { .94f, .87f, .79f, .71f })
                foreach (float height in new[] { 0f, -.035f, .035f })
                {
                    progress?.Invoke("对照鞋头、鞋口和鞋底", .52f);
                    var delta = new Vector3[vertices.Length];
                    var adjusted = (Vector3[])vertices.Clone();
                    for (int i = 0; i < delta.Length; i++)
                    {
                        if ((side[i] & foot.Covered) == 0) continue;
                        var f = foot.Frames[side[i] - 1];
                        var d = NativeForefootDelta(local[i], f.Length, width, reach, height);
                        delta[i] = inverses[i].MultiplyVector(f.Right * d.x + f.Up * d.y + f.Forward * d.z);
                        adjusted[i] += delta[i];
                    }
                    trial.vertices = adjusted;
                    trial.RecalculateBounds();
                    var candidate = Appearance();
                    if (candidate.Sum() >= best.Sum() || candidate.Where((v, i) => v > before[i]).Any() ||
                        !AuthorFitLocalPatch.LayersPreserved(originalContacts, AuthorFitLocalPatch.Read(contact.CaptureMoving(), layers.Length)) ||
                        !safeShape(delta)) continue;
                    best = candidate;
                    winner = delta;
                }
                if (winner == null)
                    throw new InvalidOperationException("所选脚型未找到各角度都能改善、且保留邻衣的前掌方案。可继续使用已有脚型或接手调整。");

                trial.vertices = vertices.Select((v, i) => v + winner[i]).ToArray();
                trial.RecalculateBounds();
                for (int pose = 0; pose < AuthorFitBuiltReview.PoseNames.Length; pose++)
                {
                    progress?.Invoke("复核 " + AuthorFitBuiltReview.PoseNames[pose] + " 的鞋与邻衣", .54f);
                    Use(original); Pose(pose);
                    var comparison = new AuthorSurfaceIntersection.CountFrame(skin, layers);
                    var old = AuthorFitLocalPatch.Read(comparison.CaptureMoving(), layers.Length);
                    Use(trial);
                    if (!AuthorFitLocalPatch.LayersPreserved(old, AuthorFitLocalPatch.Read(comparison.CaptureMoving(), layers.Length)))
                        throw new InvalidOperationException(AuthorFitBuiltReview.PoseNames[pose] + " 的穿插增加，请缩小脚型调整或手动接手。");
                }
                return (winner, before, best);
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
    }
}
