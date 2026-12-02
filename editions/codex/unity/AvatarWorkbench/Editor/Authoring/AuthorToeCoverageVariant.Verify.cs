using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        sealed class ToeShapeProbe
        {
            internal readonly SkinnedMeshRenderer Part;
            readonly Mesh mesh;
            readonly int shape;
            readonly float originalWeight, wornWeight;
            readonly byte shoeSides;
            readonly byte[] vertices;
            internal float LastDistance;
            internal string Mismatch;

            internal void UseOriginal() => Part.SetBlendShapeWeight(shape, originalWeight);
            internal void UseWorn() => Part.SetBlendShapeWeight(shape, wornWeight);

            internal ToeShapeProbe(SkinnedMeshRenderer part, AuthorToeCoverageVariant.LayerRecord row,byte shoeSides,byte[] vertexSides)
            {
                Part = part;
                this.shoeSides=shoeSides;
                vertices=vertexSides;
                mesh = part.sharedMesh;
                shape = mesh.GetBlendShapeIndex(row.shape);
                originalWeight = row.originalWeight;
                wornWeight = row.wornWeight;
                if (shape < 0 || !mesh.isReadable || mesh.GetBlendShapeFrameCount(shape) == 0)
                    throw new InvalidOperationException("构建后缺少可采样的脚趾形态：" + row.path);
                if (mesh.triangles.Length / 3 != row.originalTriangles)
                    throw new InvalidOperationException("构建后网格三角面数量已改变，不能确认脚趾表面完整：" + row.path);
            }

            internal bool Matches(bool worn)
            {
                Mismatch = null;
                LastDistance = 0;
                if (Part.sharedMesh != mesh) { Mismatch = Part.name + " 切换时替换了网格"; return false; }
                float live = Part.GetBlendShapeWeight(shape);
                float expected = worn ? wornWeight : originalWeight;
                if (Mathf.Abs(live - expected) > .01f)
                {
                    Mismatch = $"{Part.name}/{mesh.GetBlendShapeName(shape)} 预期 {expected:g4}、实测 {live:g4}";
                    return false;
                }
                var baked = new Mesh();
                try
                {
                    Part.BakeMesh(baked, true);
                    var actual = baked.vertices;
                    Part.SetBlendShapeWeight(shape, originalWeight);
                    Part.BakeMesh(baked, true);
                    var rest = baked.vertices;
                    if(worn && vertices!=null)
                        AuthorNativeFootPose.RequireSideMotion(shoeSides,vertices,rest,actual,Part.localToWorldMatrix,true);
                    float max = 0;
                    for (int i=0;i<rest.Length;i++)
                    {
                        var diff = Part.localToWorldMatrix.MultiplyVector(actual[i] - rest[i]).sqrMagnitude;
                        if (!float.IsFinite(diff)) return false;
                        max = Mathf.Max(max, diff);
                    }
                    LastDistance = Mathf.Sqrt(max);
                    return worn ? LastDistance > 1e-6f : LastDistance <= 1e-6f;
                }
                finally
                {
                    Part.SetBlendShapeWeight(shape, live);
                    DestroyImmediate(baked);
                }
            }
        }

        internal static Renderer ResolveBuiltShoe(Renderer authoredShoe, Transform built, string originalPath)
            => ResolveBuiltToePart(authoredShoe, built, originalPath, "这只鞋");

        static Renderer ResolveBuiltToePart(Renderer authoredPart, Transform built, string originalPath, string label)
        {
            var nodes = AuthorReviewLocations.Find(built, originalPath, out var match);
            if (match == ReviewLocationMatch.Exact)
            {
                var renderers = nodes[0].GetComponents<Renderer>();
                if (renderers.Length == 1 && renderers[0].GetType() == authoredPart.GetType() &&
                    AuthorSurfaceIntersection.MeshOf(renderers[0])) return renderers[0];
            }
            else if (match == ReviewLocationMatch.NearestParent)
            {
                var mesh = AuthorSurfaceIntersection.MeshOf(authoredPart);
                if (mesh && EditorUtility.IsPersistent(mesh) &&
                    authoredPart.transform.root.GetComponentsInChildren<Renderer>(true)
                        .Count(r => AuthorSurfaceIntersection.MeshOf(r) == mesh) == 1)
                {
                    var candidates = built.GetComponentsInChildren<Renderer>(true)
                        .Where(r => AuthorSurfaceIntersection.MeshOf(r) == mesh).ToArray();
                    if (candidates.Length == 1 && candidates[0].GetType() == authoredPart.GetType()) return candidates[0];
                }
            }
            throw new InvalidOperationException($"构建后无法唯一定位{label}，请在候选预览中指定部件并核对实际穿脱。");
        }

        internal void VerifyToeCoverage(AuthorToeCoverageVariant.Record record, Renderer authoredShoe, string label, Action<string,float> progress)
        {
            if (!copy || !graph.IsValid() || toggles == null)
                throw new InvalidOperationException("构建后鞋部预览不可用：" + error);
            var shoe = ResolveBuiltShoe(authoredShoe, copy.transform, record.shoePath);
            var builtPath = AnimationUtility.CalculateTransformPath(shoe.transform, copy.transform);
            var descriptor = copy.GetComponents<Component>().First(c => c && c.GetType().Name == "VRCAvatarDescriptor");
            var layers = WorkbenchGesturePreview.Member(descriptor, "baseAnimationLayers") as System.Collections.IEnumerable;
            var fxLayer = layers?.Cast<object>().FirstOrDefault(l => WorkbenchGesturePreview.Member(l, "type")?.ToString() == "FX");
            var fx = WorkbenchGesturePreview.Member(fxLayer, "animatorController") as RuntimeAnimatorController;
            if (fx && fx.animationClips.Distinct().Any(c => AnimationUtility.GetCurveBindings(c).Any(b =>
                b.path == builtPath && typeof(Renderer).IsAssignableFrom(b.type) &&
                (b.propertyName == "m_Enabled" || b.propertyName == "m_ForceRenderingOff"))))
                throw new InvalidOperationException("FX 另行控制鞋渲染器的可见性。无法保证脚型与每次穿脱同步，请保留原候选手动处理。");
            var rig=copy.GetComponent<Animator>();
            byte shoeSides=record.operation=="NativeShape.Set" ? AuthorToeCoverageGeometry.ShoeSides(rig,shoe) : (byte)0;
            var probes = record.layers.Where(r=>!r.unchanged).Select(r => {
                var node = string.IsNullOrEmpty(r.path) ? copy.transform : copy.transform.Find(r.path);
                var part = node ? node.GetComponent<SkinnedMeshRenderer>() : null;
                if (!part || !part.sharedMesh) throw new InvalidOperationException("构建后找不到身体或袜层：" + r.path);
                return new ToeShapeProbe(part,r,shoeSides,shoeSides!=0?AuthorNativeFootPose.VertexSides(rig,part):null);
            }).ToArray();
            string last = "构建菜单中没有同名衣装开关";
            for (int i = 0; i < toggles.Length; i++)
            {
                if (toggles[i].Name != WorkbenchGesturePreview.Plain(label)) continue;
                var states = new List<bool>();
                var sampled = new List<string>();
                bool correct = true;
                foreach (int value in new[]{1,2,1})
                {
                    progress?.Invoke("切换鞋菜单并测量实际脚趾形变", .75f + .07f * states.Count);
                    SampleToggle(i, value);
                    bool worn = shoe.enabled && shoe.gameObject.activeInHierarchy && !shoe.forceRenderingOff;
                    states.Add(worn);
                    foreach (var probe in probes) if (!probe.Matches(worn)) correct = false;
                    sampled.Add((worn ? "穿鞋 " : "脱鞋 ") + string.Join("/", probes.Select(p => p.Mismatch ?? (p.LastDistance * 1000f).ToString("0.###") + " mm")));
                    if (!probes[0].Part.enabled || !probes[0].Part.gameObject.activeInHierarchy) correct = false;
                }
                last = string.Join(" → ", sampled);
                if (correct && states[0] != states[1] && states[0] == states[2])
                {
                    var preserved = record.layers.Where(row => row.unchanged).ToArray();
                    if (record.operation == "ShapeChanger.Set" && preserved.Length > 0)
                    {
                        progress?.Invoke("复核保留袜层的相邻交面", .94f);
                        int wornValue = states[0] ? 1 : 2;
                        SampleToggle(i, wornValue);
                        VerifyPreservedToeLayers(preserved, probes, authoredShoe.transform.root, rig);
                    }
                    record.builtShoePath = builtPath;
                    record.menu = toggleNames[i];
                    record.verification = last;
                    record.verified = true;
                    return;
                }
                SampleToggle(i, 0);
            }
            throw new InvalidOperationException("无法证实脚趾形态随穿鞋启用、脱鞋恢复原权重。实际检查：" + last);
        }

        void VerifyPreservedToeLayers(AuthorToeCoverageVariant.LayerRecord[] rows, ToeShapeProbe[] probes,
            Transform authored, Animator rig)
        {
            var layers = new Renderer[rows.Length];
            for (int i = 0; i < rows.Length; i++)
            {
                var path = rows[i].path;
                var nodes = AuthorReviewLocations.Find(authored, path, out var match);
                var renderers = match == ReviewLocationMatch.Exact ? nodes[0].GetComponents<Renderer>() : Array.Empty<Renderer>();
                if (renderers.Length != 1)
                    throw new InvalidOperationException("无法定位源候选中的保留袜层 " + path);
                layers[i] = ResolveBuiltToePart(renderers[0], copy.transform, path, "保留袜层 " + path);
            }

            var parents = new AuthorParentFollow(rig.transform);
            var template = authored.GetComponent<Animator>();
            var poses = AuthorFitBuiltReview.PoseNames;
            var comparisons = layers.Select(_ => new List<string>()).ToArray();
            for (int pose = 0; pose < poses.Length; pose++)
            {
                AuthorFitBuiltReview.SetPose(rig, template, pose, parents);
                for (int i = 0; i < layers.Length; i++)
                {
                    var layer = layers[i];
                    if (!layer.enabled || !layer.gameObject.activeInHierarchy || layer.forceRenderingOff) continue;
                    foreach (var probe in probes)
                    {
                        var frame = new AuthorSurfaceIntersection.CountFrame(probe.Part, new[] { layer });
                        probe.UseOriginal();
                        long before;
                        try { before = frame.CaptureMoving()(0, long.MaxValue); }
                        finally { probe.UseWorn(); }
                        var after = frame.CaptureMoving()(0, long.MaxValue);
                        if (after > before)
                            throw new InvalidOperationException($"{poses[pose]}时 {probe.Part.name} 与保留袜层 {rows[i].path} 的交面由 {before} 增至 {after}。请调整鞋口微调或接手修改。");
                        comparisons[i].Add($"{poses[pose]} {probe.Part.name} {before} → {after}");
                    }
                }
            }
            for (int i = 0; i < rows.Length; i++)
                rows[i].quality = comparisons[i].Count > 0 ? string.Join(" · ", comparisons[i])
                    : "选定穿鞋状态下此层不可见。请复核可见的搭配。";
        }
    }
}
