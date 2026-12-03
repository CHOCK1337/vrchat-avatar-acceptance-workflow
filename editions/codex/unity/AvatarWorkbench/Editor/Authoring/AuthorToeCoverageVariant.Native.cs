using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorToeCoverageVariant
    {
        internal static List<AuthorNativeFootPose.Option> NativeOptions(GameObject avatar, SkinnedMeshRenderer body)
        {
            if (!AuthorAssets.Prefab(avatar) || !AuthorBridge.IsAvatar(avatar)) throw new ArgumentException("请选择完整的角色候选 Prefab。");
            var scene = EditorSceneManager.NewPreviewScene();
            Mesh readable = null;
            try
            {
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(avatar, scene);
                var part = (SkinnedMeshRenderer)Resolve(avatar, instance, body);
                if (!part.sharedMesh.isReadable)
                {
                    readable = EditableMeshCopy(part.sharedMesh);
                    part.sharedMesh = readable;
                }
                return AuthorNativeFootPose.Find(instance.GetComponent<Animator>(), part);
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); if (readable) Object.DestroyImmediate(readable); }
        }

        internal static string BuildNative(GameObject previewPrefab, SkinnedMeshRenderer body, Renderer shoe,
            SkinnedMeshRenderer[] socks, bool closedToe, string shape, float weight, string outputFolder)
            => BuildNativeInteractive(previewPrefab, body, shoe, socks, closedToe, shape, weight, outputFolder, null);

        internal static string BuildNativeInteractive(GameObject previewPrefab, SkinnedMeshRenderer body, Renderer shoe,
            SkinnedMeshRenderer[] socks, bool closedToe, string shape, float weight, string outputFolder, Action<string,float> progress)
        {
            ValidateNative(shape, weight);
            ValidateOutput(outputFolder);
            return Evaluate(previewPrefab, body, shoe, socks, closedToe, 0, outputFolder, null, progress, shape, weight);
        }

        internal static string BuildNativeRefinedInteractive(GameObject previewPrefab, SkinnedMeshRenderer body,
            Renderer shoe, SkinnedMeshRenderer[] socks, bool closedToe, string shape, float weight,
            string outputFolder, Action<string, float> progress)
        {
            ValidateNative(shape, weight);
            ValidateOutput(outputFolder);
            return Evaluate(previewPrefab, body, shoe, socks, closedToe, 0, outputFolder, null, progress, shape, weight, true);
        }

        internal static string BuildCurrentForefootInteractive(GameObject previewPrefab, SkinnedMeshRenderer body,
            Renderer shoe, SkinnedMeshRenderer[] socks, bool closedToe, string outputFolder, Action<string, float> progress)
        {
            ValidateOutput(outputFolder);
            return Evaluate(previewPrefab, body, shoe, socks, closedToe, 0, outputFolder, null, progress, refineForefoot: true);
        }

        internal static string BuildCurrentSoleInteractive(GameObject previewPrefab, SkinnedMeshRenderer body,
            Renderer shoe, SkinnedMeshRenderer[] socks, bool closedToe, string outputFolder, Action<string, float> progress)
        {
            ValidateOutput(outputFolder);
            return Evaluate(previewPrefab, body, shoe, socks, closedToe, 0, outputFolder, null, progress,
                refineForefoot: true, refineHeel: true);
        }

        internal static Overview PreviewNative(GameObject previewPrefab, SkinnedMeshRenderer body, Renderer shoe,
            SkinnedMeshRenderer[] socks, bool closedToe, string shape, float weight)
        {
            ValidateNative(shape, weight);
            var overview = new Overview();
            Evaluate(previewPrefab, body, shoe, socks, closedToe, 0, null, overview, null, shape, weight);
            return overview;
        }

        static void ValidateNative(string shape, float weight)
        {
            if (string.IsNullOrWhiteSpace(shape) || !float.IsFinite(weight))
                throw new ArgumentException("请选择已有的脚型和有效的穿鞋权重。");
        }

        internal static float[] NativeStops(Mesh mesh, int shape, float original, float worn, float[] supported)
        {
            if (!float.IsFinite(original) || !float.IsFinite(worn)) throw new ArgumentException("形态权重必须是有效数值。");
            if (Mathf.Abs(worn-original) < .01f) throw new InvalidOperationException("穿鞋权重和原权重相同，请选择有实际变化的权重或其他脚型。");
            var frames = Enumerable.Range(0,mesh.GetBlendShapeFrameCount(shape))
                .Select(i=>mesh.GetBlendShapeFrameWeight(shape,i)).Append(0f).Distinct().OrderBy(v=>v).ToArray();
            float low=Mathf.Min(original,worn), high=Mathf.Max(original,worn);
            if (low < frames[0] || high > frames[frames.Length-1])
                throw new InvalidOperationException("穿鞋或脱鞋的权重超出了原作者的形态帧范围。");
            for (int i=1;i<frames.Length;i++)
            {
                float a=frames[i-1], b=frames[i];
                if (b<=low || a>=high) continue;
                if ((a!=0 && !supported.Contains(a)) || (b!=0 && !supported.Contains(b)))
                    throw new InvalidOperationException("这段穿鞋权重会经过未确认的身体形态帧，请缩小范围或手动处理。");
            }
            var inside = frames.Where(v=>v>low && v<high);
            return (worn>original ? inside : inside.Reverse()).Append(worn).ToArray();
        }

        static void NativeLayer(GameObject avatar, Animator rig, Renderer shoe, SkinnedMeshRenderer part, string shape,
            float weight, Record record, List<Mesh> owned, Overview overview, string refineMenu, Renderer[] retained,
            Action<string, float> progress)
        {
            var source = part.sharedMesh;
            string sourceId = AuthorAssets.ObjectId(source);
            var oldWeights = Enumerable.Range(0,source.blendShapeCount).Select(part.GetBlendShapeWeight).ToArray();
            var mesh = EditableMeshCopy(source);
            owned.Add(mesh);
            part.sharedMesh = mesh;
            for (int i = 0; i < oldWeights.Length; i++) part.SetBlendShapeWeight(i,oldWeights[i]);
            var options = AuthorNativeFootPose.Find(rig,part).Where(p=>p.Name == shape).ToArray();
            if (options.Length == 0 || options.Select(o=>o.Index).Distinct().Count()!=1)
                throw new InvalidOperationException("当前身体无法唯一确认所选脚部形态：" + shape);
            int key = options[0].Index;
            float original = oldWeights[key];
            var weights = NativeStops(mesh,key,original,weight,options.Select(o=>o.Weight).ToArray());
            var row = new LayerRecord { path = PathOf(part,avatar), shape=shape, originalWeight=original, wornWeight=weight,
                sourceMesh=sourceId, originalTriangles=mesh.triangles.Length/3 };
            byte covered=AuthorToeCoverageGeometry.ShoeSides(rig,shoe);
            var vertexSides=AuthorNativeFootPose.VertexSides(rig,part);
            var before = new Mesh();
            var after = new Mesh();
            try
            {
                part.BakeMesh(before,true);
                var start = before.vertices;
                Vector3[] end = null;
                var summaries = new List<string>();
                float previousWeight = original;
                foreach (float nextWeight in weights)
                {
                    part.SetBlendShapeWeight(key,nextWeight);
                    part.BakeMesh(after,true);
                    end = after.vertices;
                    var previous = before.vertices;
                    AuthorNativeFootPose.RequireSideMotion(covered,vertexSides,previous,end,part.localToWorldMatrix,false);
                    var delta = new Vector3[end.Length];
                    for (int i=0;i<end.Length;i++) delta[i]=end[i]-previous[i];
                    var check = AuthorToeCoverageQuality.Check(before,delta,Array.Empty<float>());
                    summaries.Add($"{previousWeight:g4} → {nextWeight:g4} · {check.Summary}");
                    row.needsReview |= check.NeedsReview;
                    previousWeight = nextWeight;
                    var swap = before; before = after; after = swap;
                }
                AuthorNativeFootPose.RequireSideMotion(covered,vertexSides,start,end,part.localToWorldMatrix,true);
                var marked = new bool[start.Length];
                float maxSq = 0;
                for (int i=0;i<start.Length;i++)
                {
                    float sq = (end[i]-start[i]).sqrMagnitude;
                    if (sq > 1e-14f) { marked[i] = true; row.markedVertices++; }
                    maxSq = Mathf.Max(maxSq,sq);
                }
                if (row.markedVertices == 0) throw new InvalidOperationException("实际采样没有脚部位移：" + shape);
                row.maxDisplacement=Mathf.Sqrt(maxSq);
                var triangles=mesh.triangles;
                for (int i=0;i<triangles.Length;i+=3)
                    if(marked[triangles[i]] || marked[triangles[i+1]] || marked[triangles[i+2]]) row.triangles++;
                row.summary=$"原作者脚型 {shape}，穿鞋 {weight:g4}，脱鞋恢复 {original:g4}。实际影响 {row.markedVertices} 个顶点。";
                row.quality=string.Join("\n",summaries);
                record.layers.Add(row);
                if (overview!=null)
                {
                    var fitted=Surface(part,avatar,marked).Points;
                    part.SetBlendShapeWeight(key,original);
                    var surface=Surface(part,avatar,marked);
                    surface.Fitted=fitted;
                    overview.Layers.Add(surface);
                }
                else
                {
                    part.SetBlendShapeWeight(key, original);
                    var node = Attach(shoe.transform, part, avatar, 1, shape, weight);
                    if (refineMenu != null)
                        RefineNativeLayer(avatar, shoe, part, node, key, weight, oldWeights, record, row, owned,
                            refineMenu, retained, progress);
                }
            }
            finally
            {
                part.SetBlendShapeWeight(key,original);
                Object.DestroyImmediate(before);
                Object.DestroyImmediate(after);
            }
        }

        static void RefineNativeLayer(GameObject avatar, Renderer shoe, SkinnedMeshRenderer part, GameObject nativeNode,
            int key, float worn, float[] originalWeights, Record record, LayerRecord row, List<Mesh> owned,
            string menuLabel, Renderer[] retained, Action<string, float> progress)
        {
            var mesh = part.sharedMesh;
            var vertices = mesh.vertices;
            var wornWeights = (float[])originalWeights.Clone();
            wornWeights[key] = worn;
            var rest = AuthorToeCoverageQuality.EvaluateShapes(mesh, vertices, originalWeights);
            var shaped = AuthorToeCoverageQuality.EvaluateShapes(mesh, vertices, wornWeights);
            var nativeDelta = shaped.Select((point, i) => point - rest[i]).ToArray();
            Vector3[] Combined(Vector3[] adjustment) => nativeDelta.Select((d, i) => d + adjustment[i]).ToArray();

            var review = ScriptableObject.CreateInstance<AuthorFootwearReview>();
            try
            {
                progress?.Invoke("用真实穿脱菜单开启已有脚型", .49f);
                review.Open(avatar, null, "已有脚型与前掌试修");
                var switchState = review.VerifyToeCoverage(record, shoe, menuLabel, null);
                var result = review.RefineForefoot(avatar, part, shoe, retained, row, switchState,
                    (adjustment, _) => !AuthorToeCoverageQuality.Check(mesh, Combined(adjustment), originalWeights).NeedsReview, progress);
                var delta = Combined(result.Delta);
                var quality = AuthorToeCoverageQuality.Check(mesh, delta, originalWeights);
                InstallForefootLayer(avatar, shoe, part, nativeNode, (delta, result.Before, result.After),
                    originalWeights, quality, row, owned);
                record.operation = "ShapeChanger.Set";
                record.verified = false;
            }
            finally { Object.DestroyImmediate(review); }
        }

        static void CurrentForefootLayer(GameObject avatar, Renderer shoe, SkinnedMeshRenderer part, Renderer[] retained,
            Record record, List<Mesh> owned, string menuLabel, Action<string, float> progress, bool refineHeel)
        {
            var source = part.sharedMesh;
            var originalWeights = AuthorFitLimbClearance.ShapeWeights(part);
            var mesh = EditableMeshCopy(source);
            owned.Add(mesh);
            part.sharedMesh = mesh;
            AuthorFitLimbClearance.RestoreWeights(part, originalWeights);
            var review = ScriptableObject.CreateInstance<AuthorFootwearReview>();
            try
            {
                progress?.Invoke("构建原脚型的实际换装", .49f);
                review.Open(avatar, null, "当前脚型与前掌试修");
                string bodyPath = PathOf(part, avatar);
                var state = review.SampleCurrentShoeSwitch(shoe, part, record.shoePath, bodyPath, menuLabel);
                var result = review.RefineForefoot(avatar, part, shoe, retained, null, state,
                    (delta, wornWeights) => !AuthorToeCoverageQuality.Check(mesh, delta, wornWeights).NeedsReview, progress, refineHeel);
                var row = new LayerRecord { path = bodyPath, sourceMesh = AuthorAssets.ObjectId(source),
                    originalTriangles = mesh.triangles.Length / 3, summary = "沿用当前脚型。" };
                var quality = AuthorToeCoverageQuality.Check(mesh, result.Delta, result.WornWeights);
                InstallForefootLayer(avatar, shoe, part, null, (result.Delta, result.Before, result.After),
                    originalWeights, quality, row, owned);
                row.summary += result.RearCoverage;
                record.layers.Add(row);
            }
            finally { Object.DestroyImmediate(review); }
        }

        static void InstallForefootLayer(GameObject avatar, Renderer shoe, SkinnedMeshRenderer part, GameObject previousControl,
            (Vector3[] Delta, int[] Before, int[] After) result, float[] originalWeights, AuthorToeCoverageQuality.Report quality,
            LayerRecord row, List<Mesh> owned)
        {
            var mesh = part.sharedMesh;
            var delta = result.Delta;
            var refined = FittedCopy(mesh, delta);
            owned[owned.IndexOf(mesh)] = refined;
            part.sharedMesh = refined;
            for (int i = 0; i < originalWeights.Length; i++) part.SetBlendShapeWeight(i, originalWeights[i]);
            Object.DestroyImmediate(mesh);
            if (previousControl) Object.DestroyImmediate(previousControl);
            Attach(shoe.transform, part, avatar, 1, Marker, 100f);

            var indices = refined.triangles;
            int changed = 0;
            for (int i = 0; i < indices.Length; i += 3)
                if (delta[indices[i]] != Vector3.zero || delta[indices[i + 1]] != Vector3.zero ||
                    delta[indices[i + 2]] != Vector3.zero) changed++;
            row.shape = Marker;
            row.originalWeight = 0;
            row.wornWeight = 100;
            row.markedVertices = delta.Count(d => d != Vector3.zero);
            row.triangles = changed;
            row.maxDisplacement = delta.Max(d => d.magnitude);
            row.needsReview = quality.NeedsReview;
            row.quality = quality.Summary;
            row.summary += $" 前掌试修的四个原材质选区皮肤变化像素 {string.Join(" / ", result.Before)} → {string.Join(" / ", result.After)}。";
        }
    }
}
