using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorToeCoverageVariant
    {
        internal const string Marker = "__AW_ClosedToeCoverage";
        internal const string DefaultFolder = AuthorAssets.Root + "/ToeCoverage";
        internal const string Receipt = "ToeCoverage.json";

        internal sealed class PreviewLayer
        {
            internal string Name;
            internal Vector3[] Points, Fitted;
            internal int[] Surface, Coverage;
        }
        internal sealed class Overview
        {
            internal string Summary, SwitchNotice;
            internal bool ShapeRisk;
            internal List<PreviewLayer> Layers = new List<PreviewLayer>();
        }
        [Serializable] internal sealed class Record
        {
            public string source, sourceId, preview, previewId, shoePath, builtShoePath, switchPath, menu, verification;
            public string appearanceStatus = "NeedsVisualReview";
            public string operation = "ShapeChanger.Set";
            public string layeredIssue;
            public bool closedToe, verified, layeredFit;
            public float openingBias;
            public List<LayerRecord> layers = new List<LayerRecord>();
            public LayerContact[] layerContacts;
        }
        [Serializable] internal sealed class LayerContact
        {
            public string first, second;
            public long[] before, after;
        }
        [Serializable] internal sealed class LayerRecord
        {
            public string path, sourceMesh, markedMesh, markedMeshId, summary, quality, shape;
            public int markedVertices, triangles, originalTriangles;
            public float maxDisplacement, originalWeight, wornWeight;
            public bool needsReview, unchanged;
        }

        static string PathOf(Component target, GameObject owner)
            => AnimationUtility.CalculateTransformPath(target.transform, owner.transform);

        static Renderer Resolve(GameObject root, GameObject copy, Renderer part)
        {
            if (!part || !part.transform.IsChildOf(root.transform) || !AuthorSurfaceIntersection.MeshOf(part))
                throw new InvalidOperationException("请选择这份完整角色候选中的身体、鞋及需要的袜层。");
            var path = PathOf(part, root);
            var nodes = AuthorReviewLocations.Find(copy.transform, path, out var match);
            var results = match == ReviewLocationMatch.Exact ? nodes[0].GetComponents<Renderer>() : Array.Empty<Renderer>();
            if (match != ReviewLocationMatch.Exact || results.Length != 1 || results[0].GetType() != part.GetType() ||
                AuthorSurfaceIntersection.MeshOf(results[0]) != AuthorSurfaceIntersection.MeshOf(part))
                throw new InvalidOperationException("所选渲染器无法通过唯一层级重新定位：" + path);
            return results[0];
        }

        // Use the exact selection only on a fresh, unmodified copy of the same Prefab.
        internal static T ManualComponent<T>(Transform root, Transform copy, T selected, out string location) where T : Component
        {
            var steps = SelectionSteps(root,selected);
            int slot = Array.IndexOf(selected.GetComponents<Component>(),selected);
            location = DescribeSlot(steps,slot);
            foreach (var step in steps)
            {
                int i=step.GetSiblingIndex();
                if (i >= copy.childCount || copy.GetChild(i).name != step.name)
                    throw new InvalidOperationException("手动副本中的层级与原选择不同：" + location);
                copy=copy.GetChild(i);
            }
            var components=copy.GetComponents<Component>();
            if (slot<0 || slot>=components.Length || !components[slot] || components[slot].GetType()!=selected.GetType())
                throw new InvalidOperationException("手动副本中的组件槽与原选择不同：" + location);
            return (T)components[slot];
        }

        static string DescribeSlot(IEnumerable<Transform> steps,int slot)
            => "层级序号 " + string.Join("/", steps.Select(t=>(t.GetSiblingIndex()+1).ToString()).DefaultIfEmpty("角色根")) + "，组件槽 " + (slot+1);

        static Stack<Transform> SelectionSteps(Transform root, Component selected)
        {
            if (!selected || !selected.transform.IsChildOf(root))
                throw new InvalidOperationException("手动接手的所选部件已离开原角色。");
            var steps=new Stack<Transform>();
            for(var t=selected.transform;t!=root;t=t.parent) steps.Push(t);
            return steps;
        }

        internal static string SelectionSlot(Transform root, Renderer selected)
            => DescribeSlot(SelectionSteps(root,selected),Array.IndexOf(selected.GetComponents<Component>(),selected));

        static string ShoeSwitch(GameObject avatar, Renderer shoe)
        {
            var toggleType = AuthorBridge.Ma("ModularAvatarObjectToggle");
            var itemType = AuthorBridge.Ma("ModularAvatarMenuItem");
            if (toggleType == null || itemType == null) throw new InvalidOperationException("需要 Modular Avatar 的衣装开关。");
            if (!shoe.enabled || shoe.forceRenderingOff) throw new InvalidOperationException("鞋渲染器已独立关闭。请先确认实际穿鞋状态。");
            foreach (var toggle in avatar.GetComponentsInChildren(toggleType, true))
            {
                var menu = toggle.GetComponentInParent(itemType, true);
                var control = menu ? WorkbenchGesturePreview.Member(menu, "Control") : null;
                if (WorkbenchGesturePreview.Member(control, "type")?.ToString() != "Toggle") continue;
                using (var data = new SerializedObject(toggle))
                {
                    var objects = data.FindProperty("m_objects");
                    if (objects == null || !objects.isArray) continue;
                    for (int i = 0; i < objects.arraySize; i++)
                    {
                        var item = objects.GetArrayElementAtIndex(i);
                        var reference = item.FindPropertyRelative("Object");
                        var obj = reference?.FindPropertyRelative("targetObject")?.objectReferenceValue as GameObject;
                        string path = reference?.FindPropertyRelative("referencePath")?.stringValue;
                        if (!obj || !obj.transform.IsChildOf(avatar.transform))
                        {
                            if (string.IsNullOrEmpty(path)) continue;
                            var found = AuthorReviewLocations.Find(avatar.transform, path, out var match);
                            obj = match == ReviewLocationMatch.Exact ? found[0].gameObject : null;
                        }
                        if (obj && obj != avatar && shoe.transform.IsChildOf(obj.transform) &&
                            (item.FindPropertyRelative("Active")?.boolValue == false || !obj.activeSelf))
                            return PathOf(menu, avatar);
                    }
                }
            }
            throw new InvalidOperationException("找不到可单独关闭这只鞋或其衣装节点的 MA 对象开关。请手动确认挂点及穿脱条件。");
        }

        internal static Mesh FittedCopy(Mesh original, Vector3[] delta)
        {
            if (!original || delta == null || original.vertexCount != delta.Length || original.GetBlendShapeIndex(Marker) >= 0)
                throw new InvalidOperationException("前脚形变与原网格不匹配，或该网格已经带有合成脚型。请从上一次的输入候选调整。");
            if (!delta.Any(v => v.sqrMagnitude > 0) || delta.Any(v => !float.IsFinite(v.x) || !float.IsFinite(v.y) || !float.IsFinite(v.z)))
                throw new InvalidOperationException("脚趾形态没有有效的局部位移。");
            var copy = EditableMeshCopy(original);
            try
            {
                copy.AddBlendShapeFrame(Marker, 100f, delta, null, null);
                if (copy.GetBlendShapeIndex(Marker) != original.blendShapeCount) throw new IOException("无法为候选添加穿鞋脚型。");
                copy.name = original.name + " Toe Coverage";
                return copy;
            }
            catch { Object.DestroyImmediate(copy); throw; }
        }

        static Mesh EditableMeshCopy(Mesh original)
        {
            var copy = Object.Instantiate(original);
            try
            {
                if (!copy.isReadable)
                    using (var data = new SerializedObject(copy))
                    {
                        var flag = data.FindProperty("m_IsReadable");
                        if (flag == null) throw new InvalidOperationException("无法读取私有网格副本。");
                        flag.boolValue = true;
                        data.ApplyModifiedPropertiesWithoutUndo();
                    }
                return copy;
            }
            catch { Object.DestroyImmediate(copy); throw; }
        }

        static GameObject Attach(Transform shoe, SkinnedMeshRenderer target, GameObject avatar, int index, string shapeName, float weight)
        {
            var changerType = AuthorBridge.Ma("ModularAvatarShapeChanger");
            if (changerType == null) throw new InvalidOperationException("当前 MA 缺少 Shape Changer。");
            var node = new GameObject("AW Closed Toe Coverage " + index);
            node.transform.SetParent(shoe, false);
            using (var changer = new SerializedObject(node.AddComponent(changerType)))
            {
                var shapes = changer.FindProperty("m_shapes");
                if (shapes == null || !shapes.isArray) throw new InvalidOperationException("当前 MA 无法序列化脚趾形态控制。");
                shapes.arraySize=1;
                var shape=shapes.GetArrayElementAtIndex(0);
                var binding = shape.FindPropertyRelative("Object");
                var path = PathOf(target, avatar);
                binding.FindPropertyRelative("referencePath").stringValue = path.Length == 0 ?
                    (string)AuthorBridge.Ma("AvatarObjectReference").GetField("AVATAR_ROOT").GetValue(null) : path;
                binding.FindPropertyRelative("targetObject").objectReferenceValue = target.gameObject;
                shape.FindPropertyRelative("ShapeName").stringValue = shapeName;
                var operation = shape.FindPropertyRelative("ChangeType");
                int set = Array.IndexOf(operation.enumNames,"Set");
                if (set < 0) throw new InvalidOperationException("MA 未提供形态赋值模式。");
                operation.enumValueIndex = set;
                shape.FindPropertyRelative("Value").floatValue = weight;
                changer.ApplyModifiedPropertiesWithoutUndo();
            }
            return node;
        }

        internal static string Build(GameObject previewPrefab, SkinnedMeshRenderer body, Renderer shoe,
            SkinnedMeshRenderer[] socks, bool closedToe, float openingBias, string outputFolder)
            => BuildInteractive(previewPrefab, body, shoe, socks, closedToe, openingBias, outputFolder, null);

        internal static string BuildInteractive(GameObject previewPrefab, SkinnedMeshRenderer body, Renderer shoe,
            SkinnedMeshRenderer[] socks, bool closedToe, float openingBias, string outputFolder, Action<string,float> progress)
        {
            ValidateOutput(outputFolder);
            return Evaluate(previewPrefab, body, shoe, socks, closedToe, openingBias, outputFolder, null, progress);
        }

        static void ValidateOutput(string outputFolder)
        {
            if (string.IsNullOrWhiteSpace(outputFolder) || (outputFolder != "Assets" && !outputFolder.StartsWith("Assets/", StringComparison.Ordinal)) ||
                outputFolder.Split('/').Any(p => p.Length == 0 || p == "." || p == ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new ArgumentException("输出文件夹须位于本工程的 Assets 下。");
        }

        static string CandidateFolder(string parent, string stem)
        {
            AuthorAssets.Folder(parent);
            string next = AssetDatabase.GenerateUniqueAssetPath(parent + "/" + stem);
            string guid = AssetDatabase.CreateFolder(parent, Path.GetFileName(next));
            if (string.IsNullOrEmpty(guid)) throw new IOException("无法创建独立鞋头候选文件夹。");
            return AssetDatabase.GUIDToAssetPath(guid);
        }

        internal static string ManualCopy(GameObject avatar, Renderer shoe, SkinnedMeshRenderer body, SkinnedMeshRenderer[] socks,
            string outputFolder, string reason)
        {
            ValidateOutput(outputFolder);
            if (!AuthorAssets.Prefab(avatar) || !AuthorBridge.IsAvatar(avatar)) throw new ArgumentException("请选择完整的角色候选 Prefab。");
            if (!body || !shoe || body == shoe) throw new ArgumentException("请选择要分别复制的身体和鞋网格。");
            var scene = EditorSceneManager.NewPreviewScene();
            string folder = null;
            bool done = false;
            var record = new Record { source = AssetDatabase.GetAssetPath(avatar), appearanceStatus = "Manual", operation = "ManualCopy", verification = reason };
            var transient = new List<Object>();
            var materials = new Dictionary<Material,Material>();
            try
            {
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(avatar,scene);
                PrefabUtility.UnpackPrefabInstance(instance,PrefabUnpackMode.Completely,InteractionMode.AutomatedAction);
                folder = CandidateFolder(outputFolder,"ToeManual");
                var selected = (new Renderer[]{shoe,body}).Concat(socks ?? Array.Empty<SkinnedMeshRenderer>()).Where(r=>r).Distinct();
                foreach (var part in selected)
                {
                    var renderer = ManualComponent(avatar.transform,instance.transform,part,out string location);
                    var original = AuthorSurfaceIntersection.MeshOf(part);
                    if (!original || AuthorSurfaceIntersection.MeshOf(renderer) != original)
                        throw new InvalidOperationException("手动副本中的网格与原选择不同：" + location);
                    var copy = EditableMeshCopy(original);
                    transient.Add(copy);
                    string meshPath = folder + "/Part-" + (record.layers.Count+1) + ".asset";
                    AssetDatabase.CreateAsset(copy,meshPath);
                    if (AssetDatabase.LoadAssetAtPath<Mesh>(meshPath) != copy) throw new IOException("无法保存手动网格：" + meshPath);
                    if (renderer is SkinnedMeshRenderer skin)
                    {
                        var active = Enumerable.Range(0,original.blendShapeCount).Select(skin.GetBlendShapeWeight).ToArray();
                        skin.sharedMesh=copy;
                        for(int i=0;i<active.Length;i++) skin.SetBlendShapeWeight(i,active[i]);
                    }
                    else renderer.GetComponent<MeshFilter>().sharedMesh=copy;
                    var slots = renderer.sharedMaterials;
                    for(int i=0; i<slots.Length;i++)
                    {
                        var source=slots[i];
                        if (!source) continue;
                        if (!materials.TryGetValue(source,out var local))
                        {
                            local=Object.Instantiate(source);
                            local.name=source.name;
                            local.hideFlags=HideFlags.None;
                            transient.Add(local);
                            string matPath=folder+"/Material-"+(materials.Count+1)+".mat";
                            AssetDatabase.CreateAsset(local,matPath);
                            if(AssetDatabase.LoadAssetAtPath<Material>(matPath)!=local) throw new IOException("无法保存手动材质：" + matPath);
                            materials.Add(source,local);
                        }
                        slots[i]=local;
                    }
                    renderer.sharedMaterials=slots;
                    record.layers.Add(new LayerRecord { path = PathOf(part,avatar), markedMesh = meshPath,
                        sourceMesh = AuthorAssets.ObjectId(original), summary=location + "。已为所选部件复制网格与材质。" });
                }
                record.preview=folder+"/Preview.prefab";
                AuthorBridge.Save(instance,record.preview);
                WriteRecord(folder,record);
                done=true;
                return record.preview;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                foreach(var asset in transient) if(asset && !EditorUtility.IsPersistent(asset)) Object.DestroyImmediate(asset);
                if(!done && folder!=null && AssetDatabase.IsValidFolder(folder) && !AssetDatabase.DeleteAsset(folder))
                    Debug.LogError("请清理本次未完成的手动候选：" + folder);
            }
        }

        static void WriteRecord(string folder, Record record)
        {
            var candidate = AssetDatabase.LoadAssetAtPath<GameObject>(record.preview);
            if (!candidate) throw new IOException("鞋头候选未能重新载入。");
            record.previewId = AuthorAssets.ObjectId(candidate);
            string log = folder + "/" + Receipt;
            File.WriteAllText(log, JsonUtility.ToJson(record, true));
            AssetDatabase.ImportAsset(log, ImportAssetOptions.ForceSynchronousImport);
            if (!AssetDatabase.LoadAssetAtPath<TextAsset>(log)) throw new IOException("脚型记录未能重新载入。");

            if (!record.verified) return;
            var fit = AuthorGarmentFitReportReview.Load(candidate, out _);
            if (fit == null) return;
            string report = folder + "/" + AuthorGarmentFitBuild.ReportName;
            File.WriteAllText(report, JsonUtility.ToJson(fit, true));
            AssetDatabase.ImportAsset(report, ImportAssetOptions.ForceSynchronousImport);
            if (!AssetDatabase.LoadAssetAtPath<TextAsset>(report)) throw new IOException("衣片复核记录未能重新载入。");
        }

        internal static Overview Preview(GameObject previewPrefab, SkinnedMeshRenderer body, Renderer shoe,
            SkinnedMeshRenderer[] socks, bool closedToe, float openingBias)
        {
            var overview = new Overview();
            Evaluate(previewPrefab, body, shoe, socks, closedToe, openingBias, null, overview);
            return overview;
        }

        static string Evaluate(GameObject asset, SkinnedMeshRenderer body, Renderer shoe, SkinnedMeshRenderer[] socks,
            bool closed, float bias, string output, Overview overview, Action<string,float> progress = null,
            string nativeShape = null, float weight = 0, bool refineNative = false)
        {
            if (!closed) throw new InvalidOperationException("开放鞋、凉鞋或需要露趾的款式请保留原状。请先确认闭合鞋头，再调整穿鞋脚型。");
            if (!AuthorAssets.Prefab(asset) || !AuthorBridge.IsAvatar(asset)) throw new ArgumentException("请选择完整、可重开的角色候选 Prefab。");
            var input = (new[] { body }).Concat(socks ?? Array.Empty<SkinnedMeshRenderer>()).ToArray();
            if (!shoe || input.Any(r => !r || r == shoe) || input.Distinct().Count() != input.Length)
                throw new ArgumentException("鞋、身体和各袜层必须为不同的有效部件。");
            var scene = EditorSceneManager.NewPreviewScene();
            var owned = new List<Mesh>();
            var shapeControls = new List<GameObject>();
            string folder = null;
            bool complete = false;
            try
            {
                var copy = (GameObject)PrefabUtility.InstantiatePrefab(asset, scene);
                PrefabUtility.UnpackPrefabInstance(copy, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                var rig = copy.GetComponent<Animator>();
                var foot = Resolve(asset, copy, shoe);
                string control;
                try { control = ShoeSwitch(copy, foot); }
                catch (InvalidOperationException ex) when (overview != null)
                {
                    control = "";
                    overview.SwitchNotice = ex.Message;
                }
                string menuLabel = null;
                if (overview == null)
                {
                    var menu = copy.transform.Find(control).GetComponent(AuthorBridge.Ma("ModularAvatarMenuItem"));
                    string label = WorkbenchGesturePreview.Member(menu, "label") as string;
                    menuLabel = string.IsNullOrEmpty(label) ? menu.name : label;
                }
                var record = new Record { source = AssetDatabase.GetAssetPath(asset), sourceId = AuthorAssets.ObjectId(asset), shoePath = PathOf(foot, copy),
                    switchPath = control, closedToe = closed, openingBias = bias };
                if (nativeShape != null) record.operation = "NativeShape.Set";
                if (overview != null) overview.Layers.Add(Surface(foot, copy, null));
                for (int i = 0; i < input.Length; i++)
                {
                    var part = (SkinnedMeshRenderer)Resolve(asset, copy, input[i]);
                    progress?.Invoke("计算 " + part.name + " 的局部脚趾形态", .04f + .46f * i / input.Length);
                    if (nativeShape != null)
                    {
                        if (i == 0) NativeLayer(copy, rig, foot, part, nativeShape, weight, record, owned, overview,
                            refineNative ? menuLabel : null, progress);
                        else
                        {
                            record.layers.Add(new LayerRecord { path = PathOf(part,copy), unchanged = true,
                                sourceMesh = AuthorAssets.ObjectId(part.sharedMesh), summary = "袜层沿用原网格、原权重和原控制。请在穿鞋预览中核对袜尖。" });
                            if (overview != null) overview.Layers.Add(Surface(part,copy,null));
                        }
                        continue;
                    }
                    if (i > 0 && AuthorToeCoverageGeometry.StopsBeforeToeRegion(rig, part, foot))
                    {
                        record.layers.Add(new LayerRecord
                        {
                            path = PathOf(part, copy), unchanged = true, sourceMesh = AuthorAssets.ObjectId(part.sharedMesh),
                            summary = "这层止于鞋头范围之前，保留网格和原控制。保存时核对穿鞋状态下的相邻交面。"
                        });
                        if (overview != null) overview.Layers.Add(Surface(part, copy, null));
                        continue;
                    }
                    var result = AuthorToeCoverageGeometry.Measure(rig, part, foot, closed, bias);
                    if (result.TriangleCount <= 0 || result.Marked.Length != part.sharedMesh.vertexCount)
                        throw new InvalidOperationException("无法确定前脚的安全形变范围：" + part.name);
                    var row = new LayerRecord { path = PathOf(part, copy), sourceMesh = AuthorAssets.ObjectId(part.sharedMesh),
                        markedVertices = result.Marked.Count(v => v), triangles = result.TriangleCount, summary = result.Summary,
                        shape = Marker, wornWeight = 100f };
                    record.layers.Add(row);
                    var saved = Enumerable.Range(0, part.sharedMesh.blendShapeCount).Select(part.GetBlendShapeWeight).ToArray();
                    var mesh = FittedCopy(part.sharedMesh, result.Deltas);
                    owned.Add(mesh);
                    var quality = AuthorToeCoverageQuality.Check(mesh, result.Deltas, saved.Concat(new[]{0f}).ToArray());
                    row.quality = quality.Summary;
                    row.needsReview = quality.NeedsReview;
                    row.originalTriangles = mesh.triangles.Length / 3;
                    row.maxDisplacement = result.Deltas.Max(v => v.magnitude);
                    part.sharedMesh = mesh;
                    for (int j = 0; j < saved.Length; j++) part.SetBlendShapeWeight(j, saved[j]);
                    int key = mesh.GetBlendShapeIndex(Marker);
                    part.SetBlendShapeWeight(key, 0f);
                    if (overview != null)
                    {
                        var layer = Surface(part, copy, result.Marked);
                        part.SetBlendShapeWeight(key, 100f);
                        layer.Fitted = Surface(part, copy, result.Marked).Points;
                        overview.Layers.Add(layer);
                        part.SetBlendShapeWeight(key, 0f);
                    }
                    else shapeControls.Add(Attach(foot.transform, part, copy, i + 1, Marker, 100f));
                }
                if (overview != null)
                {
                    overview.Summary = string.Join("\n", record.layers.Select(r => r.path + " · " + r.summary + "\n" + r.quality));
                    overview.ShapeRisk = record.layers.Any(r => r.needsReview);
                    return null;
                }
                if (record.layers.Any(r=>r.needsReview)) record.appearanceStatus = "NeedsGeometryReview";
                progress?.Invoke("准备独立角色副本",.55f);
                folder = CandidateFolder(output,"ToeCoverage");
                var fittedLayers = record.layers.Where(layer => !layer.unchanged).ToArray();
                for (int i = 0; i < owned.Count; i++)
                {
                    var path = folder + "/Covered-" + (i + 1) + ".asset";
                    AssetDatabase.CreateAsset(owned[i], path);
                    if (AssetDatabase.LoadAssetAtPath<Mesh>(path) != owned[i]) throw new IOException("无法保存候选脚型网格：" + path);
                    fittedLayers[i].markedMesh = path;
                    fittedLayers[i].markedMeshId = AuthorAssets.ObjectId(owned[i]);
                }
                record.preview = folder + "/Preview.prefab";
                AuthorBridge.Save(copy, record.preview);
                var review = ScriptableObject.CreateInstance<AuthorFootwearReview>();
                try
                {
                    progress?.Invoke("构建候选与真实换装菜单",.65f);
                    review.Open(AssetDatabase.LoadAssetAtPath<GameObject>(record.preview), null, "闭合鞋头穿脱核对");
                    var switchState = review.VerifyToeCoverage(record, foot, menuLabel, progress);
                    if (nativeShape == null && fittedLayers.Length > 1)
                    {
                        var originals = input.Length == 2 && fittedLayers.Length == 2 ?
                            input.Select(part => part.sharedMesh).ToArray() : null;
                        var decision = review.ReviewToeLayerContacts(record, foot, switchState, true, progress, originals, owned);
                        float strength = decision.Strength;
                        if (decision.LayeredDeltas != null)
                        {
                            record.layeredFit = SaveLayeredFit(input, owned, fittedLayers, decision.LayeredDeltas);
                            if (record.layeredFit) record.appearanceStatus = "NeedsVisualReview";
                            else record.layeredIssue = "分层脚型在原有形态下出现折回或塌陷。";
                        }
                        if (strength < 1f)
                        {
                            for (int i = 1; i < shapeControls.Count; i++)
                            {
                                var row = fittedLayers[i];
                                row.wornWeight *= strength;
                                row.maxDisplacement *= strength;
                                using var data = new SerializedObject(shapeControls[i].GetComponent(AuthorBridge.Ma("ModularAvatarShapeChanger")));
                                data.FindProperty("m_shapes").GetArrayElementAtIndex(0).FindPropertyRelative("Value").floatValue = row.wornWeight;
                                data.ApplyModifiedPropertiesWithoutUndo();
                            }
                        }
                        if (record.layeredFit || strength < 1f)
                        {
                            record.verified = false;
                            AuthorBridge.Save(copy, record.preview);
                            review.Open(AssetDatabase.LoadAssetAtPath<GameObject>(record.preview), null, "分层脚型穿脱核对");
                            switchState = review.VerifyToeCoverage(record, foot, menuLabel, progress);
                            review.ReviewToeLayerContacts(record, foot, switchState, false, progress);
                        }
                    }
                }
                finally { Object.DestroyImmediate(review); }
                WriteRecord(folder,record);
                complete = true;
                return record.preview;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                foreach (var mesh in owned) if (mesh && !EditorUtility.IsPersistent(mesh)) Object.DestroyImmediate(mesh);
                if (!complete && folder != null && AssetDatabase.IsValidFolder(folder) && !AssetDatabase.DeleteAsset(folder))
                    Debug.LogError("请清理本次未完成的鞋头候选：" + folder);
            }
        }

        static bool SaveLayeredFit(SkinnedMeshRenderer[] input, IReadOnlyList<Mesh> owned, LayerRecord[] rows, Vector3[][] deltas)
        {
            var quality = input.Select((part, index) => AuthorToeCoverageQuality.Check(part.sharedMesh, deltas[index],
                Enumerable.Range(0, part.sharedMesh.blendShapeCount).Select(part.GetBlendShapeWeight).ToArray())).ToArray();
            if (quality.Any(item => item.NeedsReview)) return false;

            // Only replace data in meshes created inside this candidate's own output folder.
            for (int i = 0; i < input.Length; i++)
            {
                var mesh = FittedCopy(input[i].sharedMesh, deltas[i]);
                try
                {
                    EditorUtility.CopySerialized(mesh, owned[i]);
                    EditorUtility.SetDirty(owned[i]);
                    AssetDatabase.SaveAssetIfDirty(owned[i]);
                }
                finally { Object.DestroyImmediate(mesh); }
                var offset = deltas[i];
                var triangles = owned[i].triangles;
                var marked = offset.Select(move => move.sqrMagnitude > 0).ToArray();
                rows[i].markedVertices = marked.Count(m => m);
                rows[i].triangles = Enumerable.Range(0, triangles.Length / 3)
                    .Count(face => marked[triangles[3 * face]] || marked[triangles[3 * face + 1]] || marked[triangles[3 * face + 2]]);
                rows[i].maxDisplacement = offset.Max(move => move.magnitude);
                rows[i].needsReview = quality[i].NeedsReview;
                rows[i].quality = quality[i].Summary;
                rows[i].summary = i == 0 ? "与袜层按共同鞋腔调整，逐姿复核鞋内的身体包覆。" : "与身体共用鞋腔参照，保留袜层原有形态键。";
            }
            return true;
        }

        static PreviewLayer Surface(Renderer part, GameObject avatar, bool[] marked)
        {
            Mesh temporary = null;
            try
            {
                Mesh mesh = AuthorSurfaceIntersection.MeshOf(part);
                if (part is SkinnedMeshRenderer skin) { temporary = new Mesh(); skin.BakeMesh(temporary, true); mesh = temporary; }
                var data = AuthorMeshFold.Capture(mesh);
                var local = avatar.transform.worldToLocalMatrix * part.localToWorldMatrix;
                var remaining = new List<int>();
                var covered = new List<int>();
                foreach (var indices in data.Indices)
                    for (int i = 0; i < indices.Length; i += 3)
                    {
                        var list = marked != null && (marked[indices[i]] || marked[indices[i+1]] || marked[indices[i+2]]) ? covered : remaining;
                        list.Add(indices[i]); list.Add(indices[i+1]); list.Add(indices[i+2]);
                    }
                return new PreviewLayer { Name = part.name, Points = data.Positions.Select(local.MultiplyPoint3x4).ToArray(),
                    Surface = remaining.ToArray(), Coverage = covered.ToArray() };
            }
            finally { if (temporary) Object.DestroyImmediate(temporary); }
        }
    }
}
