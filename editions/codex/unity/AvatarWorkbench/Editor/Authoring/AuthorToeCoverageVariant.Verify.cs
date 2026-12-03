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
            internal void UseWorn(float strength = 1f) =>
                Part.SetBlendShapeWeight(shape, Mathf.Lerp(originalWeight, wornWeight, strength));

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

        Renderer ResolveShoeForMenu(Renderer authoredShoe, string path, out string builtPath)
        {
            if (!copy || !graph.IsValid() || toggles == null)
                throw new InvalidOperationException("构建后鞋部预览不可用：" + error);
            var shoe = ResolveBuiltShoe(authoredShoe, copy.transform, path);
            string shoePath = AnimationUtility.CalculateTransformPath(shoe.transform, copy.transform);
            var descriptor = copy.GetComponents<Component>().First(c => c && c.GetType().Name == "VRCAvatarDescriptor");
            var layers = WorkbenchGesturePreview.Member(descriptor, "baseAnimationLayers") as System.Collections.IEnumerable;
            var fxLayer = layers?.Cast<object>().FirstOrDefault(l => WorkbenchGesturePreview.Member(l, "type")?.ToString() == "FX");
            var fx = WorkbenchGesturePreview.Member(fxLayer, "animatorController") as RuntimeAnimatorController;
            if (fx && fx.animationClips.Distinct().Any(c => AnimationUtility.GetCurveBindings(c).Any(b =>
                b.path == shoePath && typeof(Renderer).IsAssignableFrom(b.type) &&
                (b.propertyName == "m_Enabled" || b.propertyName == "m_ForceRenderingOff"))))
                throw new InvalidOperationException("FX 另行控制鞋渲染器的可见性。无法保证脚型与每次穿脱同步，请保留原候选手动处理。");
            builtPath = shoePath;
            return shoe;
        }

        internal (int Index, int Worn) SampleCurrentShoeSwitch(Renderer authoredShoe, SkinnedMeshRenderer authoredBody,
            string shoePath, string bodyPath, string label)
        {
            var shoe = ResolveShoeForMenu(authoredShoe, shoePath, out _);
            var body = ResolveBuiltToePart(authoredBody, copy.transform, bodyPath, "身体");
            var state = SampleShoeMenu(shoe, label, _ => (Shown(body), Shown(body) ? "身体可见" : "身体隐藏"), null,
                "无法核实当前鞋的真实穿脱。可打开候选手动检查。");
            return (state.Index, state.Worn);
        }

        internal (int Index, int Worn) VerifyToeCoverage(AuthorToeCoverageVariant.Record record, Renderer authoredShoe,
            string label, Action<string,float> progress)
        {
            var shoe = ResolveShoeForMenu(authoredShoe, record.shoePath, out string builtPath);
            var rig=copy.GetComponent<Animator>();
            byte shoeSides=record.operation=="NativeShape.Set" ? AuthorToeCoverageGeometry.ShoeSides(rig,shoe) : (byte)0;
            var probes = ReadToeProbes(record, rig, shoeSides);
            var state = SampleShoeMenu(shoe, label, worn =>
            {
                bool correct = probes[0].Part.enabled && probes[0].Part.gameObject.activeInHierarchy;
                foreach (var probe in probes) if (!probe.Matches(worn)) correct = false;
                return (correct, string.Join("/", probes.Select(p => p.Mismatch ?? (p.LastDistance * 1000f).ToString("0.###") + " mm")));
            }, progress, "无法证实脚趾形态随穿鞋启用、脱鞋恢复原权重。");
            var preserved = record.layers.Where(row => row.unchanged).ToArray();
            if (record.operation == "ShapeChanger.Set" && preserved.Length > 0)
            {
                progress?.Invoke("复核保留袜层的相邻交面", .94f);
                SampleToggle(state.Index, state.Worn);
                VerifyPreservedToeLayers(preserved, probes, authoredShoe.transform.root, rig);
            }
            record.builtShoePath = builtPath;
            record.menu = toggleNames[state.Index];
            record.verification = state.Evidence;
            record.verified = true;
            return (state.Index, state.Worn);
        }

        (int Index, int Worn, string Evidence) SampleShoeMenu(Renderer shoe, string label,
            Func<bool, (bool Correct, string Evidence)> check, Action<string,float> progress, string failure)
        {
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
                    bool worn = Shown(shoe);
                    states.Add(worn);
                    var result = check(worn);
                    correct &= result.Correct;
                    sampled.Add((worn ? "穿鞋 " : "脱鞋 ") + result.Evidence);
                }
                last = string.Join(" → ", sampled);
                if (correct && states[0] != states[1] && states[0] == states[2])
                    return (i, states[0] ? 1 : 2, last);
                SampleToggle(i, 0);
            }
            throw new InvalidOperationException(failure + "实际检查：" + last);
        }

        ToeShapeProbe[] ReadToeProbes(AuthorToeCoverageVariant.Record record, Animator rig, byte shoeSides)
        {
            return record.layers.Where(row => !row.unchanged).Select(row => {
                var part = AuthorGarmentFitReportReview.At(copy.transform, row.path);
                if (!part) throw new InvalidOperationException("构建后找不到唯一的身体或袜层：" + row.path);
                return new ToeShapeProbe(part, row, shoeSides, shoeSides != 0 ? AuthorNativeFootPose.VertexSides(rig, part) : null);
            }).ToArray();
        }

        internal (float Strength, Vector3[][] LayeredDeltas) ReviewToeLayerContacts(AuthorToeCoverageVariant.Record record,
            Renderer authoredShoe, (int Index, int Worn) switchState, bool balance, Action<string, float> progress,
            Mesh[] originals = null, IReadOnlyList<Mesh> fitted = null)
        {
            SampleToggle(switchState.Index, switchState.Worn);
            var rig = copy.GetComponent<Animator>();
            var shoe = ResolveBuiltShoe(authoredShoe, copy.transform, record.shoePath);
            var probes = ReadToeProbes(record, rig, 0);
            var visible = probes.Select(probe => (Renderer)probe.Part).Append(shoe).Where(Shown).ToArray();
            var poses = AuthorFitBuiltReview.PoseNames;
            var parents = new AuthorParentFollow(rig.transform);
            var template = authoredShoe.transform.root.GetComponent<Animator>();
            var fxPose = rig.GetComponentsInChildren<Transform>(true)
                .Select(bone => (bone, position: bone.localPosition, rotation: bone.localRotation)).ToArray();
            var pairs = visible.SelectMany((first, index) => visible.Skip(index + 1).Select(second => new {
                first = AnimationUtility.CalculateTransformPath(first.transform, copy.transform),
                second = AnimationUtility.CalculateTransformPath(second.transform, copy.transform)
            })).ToArray();

            void Pose(int mode)
            {
                // Mode zero keeps the current bones. Restore the exact worn FX pose before each pass.
                foreach (var t in fxPose) t.bone.SetLocalPositionAndRotation(t.position, t.rotation);
                AuthorFitBuiltReview.SetPose(rig, template, mode, parents);
            }

            long[][] Sample(string step)
            {
                var table = pairs.Select(_ => new long[poses.Length]).ToArray();
                for (int pose = 0; pose < poses.Length; pose++)
                {
                    Action check = () => progress?.Invoke(step + " · " + poses[pose], .96f);
                    Pose(pose);
                    int row = 0;
                    for (int i = 0; i + 1 < visible.Length; i++)
                    {
                        var neighbors = visible.Skip(i + 1).ToArray();
                        var counts = AuthorSurfaceIntersection.MeasureLayerPairs(new[] { visible[i] }, neighbors, copy.transform.position, check);
                        for (int j = 0; j < neighbors.Length; j++) table[row++][pose] = counts[0, j];
                    }
                }
                return table;
            }

            try
            {
                foreach (var probe in probes) probe.UseOriginal();
                var before = Sample("核对修正前的鞋袜交面");
                foreach (var probe in probes) probe.UseWorn();
                var after = Sample("复查鞋、身体与袜层");
                Vector3[][] layered = null;
                if (balance && !ToeLayerContactsPreserved(before, after))
                {
                    // Keep the proven body correction. Find the strongest positive sock adjustment
                    // among the sampled values that protects every pair in every pose.
                    float strength = PickToeSockStrength(before, after, value => {
                        foreach (var sock in probes.Skip(1)) sock.UseWorn(value);
                        return Sample($"试算袜层强度 {value:P1}");
                    });
                    if (strength < 1f) return (strength, null);
                    if (originals != null && probes.Length == 2 && visible.Length == 3)
                        layered = TryLayeredToeFit(probes, originals, fitted, rig, shoe, parents, record.openingBias,
                            Pose, Sample, before, progress, out record.layeredIssue);
                }
                record.layerContacts = pairs.Select((pair, index) => new AuthorToeCoverageVariant.LayerContact {
                    first = pair.first, second = pair.second, before = before[index], after = after[index]
                }).ToArray();
                if (!ToeLayerContactsPreserved(before, after)) record.appearanceStatus = "NeedsGeometryReview";
                return (1f, layered);
            }
            finally
            {
                foreach (var probe in probes) probe.UseWorn();
                Pose(0);
            }
        }

        static Vector3[][] TryLayeredToeFit(ToeShapeProbe[] probes, Mesh[] originals, IReadOnlyList<Mesh> fitted,
            Animator rig, Renderer shoe, AuthorParentFollow parents, float bias, Action<int> pose,
            Func<string, long[][]> sample, long[][] before, Action<string, float> progress, out string issue)
        {
            issue = null;
            var parts = probes.Select(probe => probe.Part).ToArray();
            var meshes = parts.Select(part => part.sharedMesh).ToArray();
            if (!meshes.SequenceEqual(fitted))
            {
                issue = "构建改变了身体或袜层网格的对应关系，分层试算需要手动确认。";
                return null;
            }
            var weights = parts.Select(part => Enumerable.Range(0, part.sharedMesh.blendShapeCount)
                .Select(part.GetBlendShapeWeight).ToArray()).ToArray();
            var current = new Mesh[parts.Length];
            var liveWeights = weights.Select(row => row.Take(row.Length - 1).ToArray()).ToArray();

            void Apply(int layer, Vector3[] offsets)
            {
                var mesh = AuthorToeCoverageVariant.FittedCopy(originals[layer], offsets);
                var previous = current[layer];
                current[layer] = mesh;
                parts[layer].sharedMesh = mesh;
                for (int i = 0; i < liveWeights[layer].Length; i++)
                    parts[layer].SetBlendShapeWeight(i, liveWeights[layer][i]);
                parts[layer].SetBlendShapeWeight(mesh.GetBlendShapeIndex(AuthorToeCoverageVariant.Marker), 100f);
                if (previous) DestroyImmediate(previous);
            }

            bool HasShape(int layer, Vector3[] offset) => offset.Any(move => move.sqrMagnitude > 0) &&
                !AuthorToeCoverageQuality.Check(originals[layer], offset, liveWeights[layer]).NeedsReview;

            // The measured pair order is body↔sock, body↔shoe, sock↔shoe.
            bool Improved(long[][] candidate) => ToeLayerContactsPreserved(before, candidate) &&
                candidate[1].Where((count, poseIndex) => count < before[1][poseIndex]).Any();

            try
            {
                progress?.Invoke("试算身体与袜层的共同鞋腔", .96f);
                foreach (var probe in probes) probe.UseOriginal();
                pose(1);
                (Vector3[][] Deltas, byte Covered) common;
                try
                {
                    common = AuthorToeCoverageGeometry.MeasureSharedToes(rig, parts[0], parts[1], shoe, bias, parents);
                }
                catch (InvalidOperationException error)
                {
                    issue = error.Message;
                    return null;
                }
                var shared = common.Deltas;
                if (!HasShape(0, shared[0]) || !HasShape(1, shared[1]))
                {
                    issue = "共同鞋腔未生成有效且连续的身体和袜层脚型。";
                    return null;
                }
                Apply(0, shared[0]);
                Apply(1, shared[1]);
                if (Improved(sample("逐姿比较共同鞋腔试穿"))) return shared;

                pose(1);
                var sections = new AuthorToeCoverageGeometry.SockSections(rig, parts[0], parts[1], parents, common.Covered);
                var insets = new (float Start, float Full, float Span, float Maximum)[]
                {
                    (.08f, .35f, .66f, .41f), (.08f, .35f, .58f, .44f),
                    (.05f, .33f, .53f, .46f), (.03f, .30f, .48f, .48f)
                };
                foreach (var inset in insets)
                {
                    pose(1);
                    var aside = sections.Inset(parts[0], inset.Start, inset.Full, inset.Span, inset.Maximum);
                    var body = shared[0].Zip(aside, (original, extra) => original + extra).ToArray();
                    if (!HasShape(0, body)) continue;
                    Apply(0, body);
                    if (Improved(sample("逐姿比较袜层包覆修正"))) return new[] { body, shared[1] };
                }
                issue = "袜层包覆试算没有同时通过鞋面、相邻交面和形态完整性检查。";
                return null;
            }
            finally
            {
                for (int layer = 0; layer < parts.Length; layer++)
                {
                    parts[layer].sharedMesh = meshes[layer];
                    for (int i = 0; i < weights[layer].Length; i++) parts[layer].SetBlendShapeWeight(i, weights[layer][i]);
                    if (current[layer]) DestroyImmediate(current[layer]);
                }
            }
        }

        internal static float PickToeSockStrength(long[][] before, long[][] full, Func<float, long[][]> measure)
        {
            if (ToeLayerContactsPreserved(before, full)) return 1f;
            for (int step = 7; step >= 1; step--)
            {
                float strength = step / 8f;
                if (ToeLayerContactsPreserved(before, measure(strength))) return strength;
            }
            return 1f;
        }

        static bool ToeLayerContactsPreserved(long[][] before, long[][] after)
        {
            for (int pair = 0; pair < before.Length; pair++)
                for (int pose = 0; pose < before[pair].Length; pose++)
                    if (after[pair][pose] > before[pair][pose]) return false;
            return true;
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
