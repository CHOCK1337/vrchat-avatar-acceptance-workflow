using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace AvatarWorkbench.Authoring
{
    internal sealed class AuthorToeCoverageVariantWindow : EditorWindow
    {
        [SerializeField] GameObject avatar, saved;
        [SerializeField] Renderer shoe;
        [SerializeField] SkinnedMeshRenderer body;
        [SerializeField] List<SkinnedMeshRenderer> socks = new List<SkinnedMeshRenderer>();
        [SerializeField] DefaultAsset folder;
        [SerializeField] float bias;
        [SerializeField] bool closed;
        [SerializeField] bool useNative = true;
        [SerializeField] bool refineNative, useCurrentForefoot, refineHeel;
        [SerializeField] float strength = 100;
        List<AuthorNativeFootPose.Option> native;
        int nativeIndex;
        Renderer[] renderers = Array.Empty<Renderer>();
        SkinnedMeshRenderer[] skins = Array.Empty<SkinnedMeshRenderer>();
        string[] rendererNames, skinNames;
        Vector2 scroll;
        string message;
        int layer;
        float yaw = 24f;
        bool showShoe, fitted = true, drawnFitted;
        readonly List<UnityEngine.Object> owned = new List<UnityEngine.Object>();
        AuthorToeCoverageVariant.Overview overview;
        AuthorToeCoverageVariant.Record receipt;
        bool showLayerContacts;
        AuthorFootwearCamera cameraView;
        GameObject[] shown;

        [MenuItem("Tools/Avatar Workbench/作者/闭合鞋头适配")]
        static void ShowTool() => GetWindow<AuthorToeCoverageVariantWindow>("闭合鞋头适配").Show();

        internal static void Open(GameObject input)
        {
            var w = GetWindow<AuthorToeCoverageVariantWindow>("闭合鞋头适配");
            if (w.avatar != input) w.SetAvatar(input);
            w.Show();
        }

        void OnEnable()
        {
            RefreshLists();
            LoadReceipt();
        }
        void OnDisable() => ReleasePreview();
        void SetAvatar(GameObject next)
        {
            ReleasePreview(); avatar = next; body = null; shoe = null; socks.Clear();
            native = null; nativeIndex = 0;
            closed = false; refineHeel = false; saved = null; message = null; RefreshLists();
        }

        void RefreshLists()
        {
            renderers = avatar ? avatar.GetComponentsInChildren<Renderer>(true).Where(r => AuthorSurfaceIntersection.MeshOf(r)).ToArray() : Array.Empty<Renderer>();
            skins = renderers.OfType<SkinnedMeshRenderer>().ToArray();
            string Label(Renderer r) => r.transform == avatar.transform ? "（角色根）" : AnimationUtility.CalculateTransformPath(r.transform, avatar.transform);
            var labels = renderers.GroupBy(Label).SelectMany(group => group.Select(part => new {
                part, label = group.Count()==1 ? group.Key : group.Key + " · " + AuthorToeCoverageVariant.SelectionSlot(avatar.transform,part)
            })).ToDictionary(entry=>entry.part,entry=>entry.label);
            rendererNames = new[]{"请选择"}.Concat(renderers.Select(part=>labels[part])).ToArray();
            skinNames = new[]{"请选择"}.Concat(skins.Select(part=>labels[part])).ToArray();
        }

        static T Pick<T>(string caption, T selected, T[] options, string[] labels) where T : Renderer
        {
            int index = EditorGUILayout.Popup(caption, Array.IndexOf(options, selected) + 1, labels);
            return index > 0 ? options[index-1] : null;
        }

        void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            var next = (GameObject)EditorGUILayout.ObjectField("完整角色候选", avatar, typeof(GameObject), false);
            if (next != avatar) SetAvatar(next);
            EditorGUILayout.HelpBox("选择闭合鞋面、本体脚所在的网格及要同穿的袜层或短腿套。止于鞋头之前的短腿套会保留原形。镂空或露趾鞋请保留原状。", MessageType.Info);
            EditorGUI.BeginChangeCheck();
            var nextShoe = Pick("鞋面", shoe, renderers, rendererNames);
            if (shoe != nextShoe) refineHeel = false;
            shoe = nextShoe;
            var nextBody = Pick("身体", body, skins, skinNames);
            if (body != nextBody) { body = nextBody; native = null; nativeIndex = 0; }
            for (int i = 0; i < socks.Count; i++)
                using (new EditorGUILayout.HorizontalScope())
                {
                    socks[i] = Pick("袜层 " + (i + 1), socks[i], skins, skinNames);
                    if (GUILayout.Button("移除", GUILayout.Width(48))) { socks.RemoveAt(i); GUI.changed = true; break; }
                }
            if (GUILayout.Button("添加需要检查的袜层")) { socks.Add(null); GUI.changed = true; }
            closed = EditorGUILayout.ToggleLeft("我已确认是闭合鞋头", closed);
            int method = EditorGUILayout.Popup("修正方式", useCurrentForefoot ? 2 : useNative ? 0 : 1,
                new[] { "使用本体已有脚型", "按鞋腔合成局部脚型", "沿用当前脚型试修前掌" });
            useNative = method == 0;
            useCurrentForefoot = method == 2;
            if (useCurrentForefoot)
            {
                refineHeel = closed && EditorGUILayout.ToggleLeft("鞋后跟也封闭，同时试修足弓、脚跟和脚背", refineHeel);
                EditorGUILayout.HelpBox("原版使用当前脚姿时，可在穿鞋状态下试修前掌。工作台会比较鞋面、鞋口、鞋底和邻层。", MessageType.Info);
            }
            else if (!useNative)
            {
                bias = EditorGUILayout.Slider("鞋口边界（足长 %）", bias*100f, -20f, 20f) / 100f;
                EditorGUILayout.LabelField("正值缩小形变范围，更靠近脚尖。", EditorStyles.miniLabel);
            }
            else if (native != null && native.Count > 0)
            {
                nativeIndex = EditorGUILayout.Popup("脚部形态帧",nativeIndex,native.Select(o=>
                    $"{o.Name} · {o.Weight:g4} · {(o.Left && o.Right ? "双脚" : o.Left ? "左脚" : "右脚")}").ToArray());
                strength = EditorGUILayout.Slider("所选帧强度（%）",strength,0,100);
                refineNative = EditorGUILayout.ToggleLeft("穿鞋后试修前掌并核对鞋底", refineNative);
                EditorGUILayout.LabelField($"穿鞋时设为 {NativeWeight:g4}，脱鞋时恢复本体原权重。", EditorStyles.miniLabel);
                if (socks.Count>0) EditorGUILayout.HelpBox("已有脚型仅作用于身体。所选袜层可叠加查看，继续沿用各自原样。",MessageType.Info);
            }
            if (EditorGUI.EndChangeCheck()) { ReleasePreview(); message = null; saved = null; }
            if (useNative)
            {
                using (new EditorGUI.DisabledScope(!avatar || !body))
                    if (GUILayout.Button("从实际网格查找已有脚型"))
                        try
                        {
                            ReleasePreview(); saved=null; message=null;
                            native=AuthorToeCoverageVariant.NativeOptions(avatar,body); nativeIndex=0;
                            if(native.Count==0) message="没有筛到合适的脚部形态。可沿用当前脚型试修前掌、按鞋腔合成，或建立手动副本。";
                        }
                        catch(Exception ex) { native=null; message=ex.GetBaseException().Message; }
                using (new EditorGUI.DisabledScope(!avatar || !body || !shoe || !closed || NativeOption == null || socks.Any(r=>!r)))
                    if (GUILayout.Button("原材质试穿并核对鞋底"))
                        try { AuthorFootwearReview.OpenExistingFootPose(avatar,body,shoe,socks.ToArray(),NativeOption.Name,NativeWeight); }
                        catch (Exception ex) { message=ex.GetBaseException().Message; }
            }
            bool ready = avatar && body && shoe && closed && socks.All(r => r) && (!useNative || NativeOption != null);
            using (new EditorGUI.DisabledScope(!ready))
            {
                if (useCurrentForefoot)
                {
                    if (GUILayout.Button("构建后预览当前脚型"))
                        GetWindow<AuthorFootwearReview>("衣装复核").Open(avatar, null, "当前脚型");
                }
                else if (GUILayout.Button("预览穿鞋脚型"))
                    try { ShowGeometry(); message = null; }
                    catch (Exception ex) { ReleasePreview(); message = ex.GetBaseException().Message; }
            }
            if (overview != null) DrawArea();
            folder = (DefaultAsset)EditorGUILayout.ObjectField("输出文件夹（可选）", folder, typeof(DefaultAsset), false);
            bool previewReady = overview != null && string.IsNullOrEmpty(overview.SwitchNotice);
            using (new EditorGUI.DisabledScope(!ready || (!useCurrentForefoot && !previewReady)))
                if (GUILayout.Button(useCurrentForefoot ? (refineHeel ? "试修鞋内脚型、核实穿脱并另存" : "试修前掌、核实穿脱并另存")
                    : "核实穿脱并另存完整角色候选"))
                    try
                    {
                        string dest = folder ? AssetDatabase.GetAssetPath(folder) : AuthorToeCoverageVariant.DefaultFolder;
                        if (folder && !AssetDatabase.IsValidFolder(dest)) throw new ArgumentException("请选择有效的输出文件夹。");
                        void Progress(string step, float value) {
                            if (EditorUtility.DisplayCancelableProgressBar("核实闭合鞋头穿脱", step, value)) throw new OperationCanceledException();
                        }
                        string path;
                        if (useCurrentForefoot)
                            path = refineHeel
                                ? AuthorToeCoverageVariant.BuildCurrentSoleInteractive(avatar, body, shoe, socks.ToArray(), closed, dest, Progress)
                                : AuthorToeCoverageVariant.BuildCurrentForefootInteractive(avatar, body, shoe, socks.ToArray(), closed, dest, Progress);
                        else if (!useNative)
                            path = AuthorToeCoverageVariant.BuildInteractive(avatar, body, shoe, socks.ToArray(), closed, bias, dest, Progress);
                        else if (refineNative)
                            path = AuthorToeCoverageVariant.BuildNativeRefinedInteractive(avatar, body, shoe, socks.ToArray(),
                                closed, NativeOption.Name, NativeWeight, dest, Progress);
                        else
                            path = AuthorToeCoverageVariant.BuildNativeInteractive(avatar, body, shoe, socks.ToArray(),
                                closed, NativeOption.Name, NativeWeight, dest, Progress);
                        saved = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                        LoadReceipt();
                        message = null; EditorGUIUtility.PingObject(saved);
                    }
                    catch (OperationCanceledException) { saved = null; message = "已取消。可以继续调整脚型或建立手动副本。"; }
                    catch (Exception ex) { saved = null; message = ex.GetBaseException().Message; }
                    finally { EditorUtility.ClearProgressBar(); }
            if (!string.IsNullOrEmpty(message)) EditorGUILayout.HelpBox(message, MessageType.Warning);
            if (saved)
            {
                EditorGUILayout.HelpBox("已验证穿鞋时有实际位移、脱鞋时恢复原权重。请用原材质对照站姿和抬腿姿势，检查鞋尖、鞋口和鞋底。", MessageType.Info);
                DrawLayerContacts();
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("构建后 · 原脚型")) GetWindow<AuthorFootwearReview>("衣装复核").Open(avatar, null, "原脚型");
                    if (GUILayout.Button("构建后 · 穿鞋脚型")) GetWindow<AuthorFootwearReview>("衣装复核").Open(saved, null, "穿鞋脚型");
                }
            }
            using (new EditorGUI.DisabledScope(!avatar || !shoe || !body))
                if (GUILayout.Button("创建独立手动副本并接手"))
                    try
                    {
                        string dest=folder ? AssetDatabase.GetAssetPath(folder) : AuthorToeCoverageVariant.DefaultFolder;
                        if (folder && !AssetDatabase.IsValidFolder(dest)) throw new ArgumentException("请选择有效的输出文件夹。");
                        string path=AuthorToeCoverageVariant.ManualCopy(avatar,shoe,body,socks.ToArray(),dest,
                            message ?? "手动调整鞋型。身体、鞋和已选袜层使用独立网格和材质，共用的材质槽仍然联动。");
                        PrefabStageUtility.OpenPrefab(path);
                    }
                    catch(Exception ex) { message=ex.GetBaseException().Message; }
            EditorGUILayout.EndScrollView();
        }

        void LoadReceipt()
        {
            receipt = null;
            if (!saved) return;
            var path = AssetDatabase.GetAssetPath(saved);
            if (string.IsNullOrEmpty(path)) return;
            var folderPath = Path.GetDirectoryName(path).Replace('\\', '/');
            var text = AssetDatabase.LoadAssetAtPath<TextAsset>(folderPath + "/" + AuthorToeCoverageVariant.Receipt);
            if (!text) return;
            try
            {
                var parsed = JsonUtility.FromJson<AuthorToeCoverageVariant.Record>(text.text);
                int poses = AuthorFitBuiltReview.PoseNames.Length;
                if (parsed?.layers != null && parsed.layers.All(layer => layer != null) &&
                    (string.IsNullOrEmpty(parsed.previewId) ? parsed.preview == path : parsed.previewId == AuthorAssets.ObjectId(saved)) &&
                    parsed.layerContacts?.All(pair => pair?.before?.Length == poses && pair.after?.Length == poses) == true)
                    receipt = parsed;
            }
            catch (ArgumentException) { message = "无法读取鞋袜交面记录，可手动打开候选复查。"; }
        }

        void DrawLayerContacts()
        {
            var contacts = receipt?.layerContacts;
            if (contacts == null || contacts.Length == 0) return;
            if (receipt.layeredFit)
                EditorGUILayout.LabelField("身体与袜层使用共同鞋腔，已核对穿脱与相邻交面。", EditorStyles.wordWrappedMiniLabel);
            else if (!string.IsNullOrEmpty(receipt.layeredIssue))
                EditorGUILayout.HelpBox(receipt.layeredIssue, MessageType.Info);
            var presets = receipt.layers.Where(layer => !layer.unchanged).Select(layer =>
                $"{Path.GetFileName(layer.path)} {layer.wornWeight:g4}%");
            EditorGUILayout.LabelField("穿鞋脚型 · " + string.Join("  /  ", presets), EditorStyles.wordWrappedLabel);
            var poses = AuthorFitBuiltReview.PoseNames;
            var increased = contacts.SelectMany(pair => pair.after.Select((count, pose) => new {
                pair.first, pair.second, Pose = poses[pose], Before = pair.before[pose], After = count
            })).OrderByDescending(row => row.After - row.Before).First();
            if (increased.After > increased.Before)
                EditorGUILayout.HelpBox($"{increased.Pose}时 {increased.first} 与 {increased.second} 交面 {increased.Before} → {increased.After}。可打开候选继续调整。",
                    MessageType.Warning);
            else
                EditorGUILayout.LabelField("四个构建姿势中，可见鞋袜与身体的所测交面均未增加。", EditorStyles.wordWrappedMiniLabel);
            showLayerContacts = EditorGUILayout.Foldout(showLayerContacts, "逐姿查看鞋袜交面", true);
            if (!showLayerContacts) return;
            EditorGUILayout.LabelField(string.Join(" / ", poses), EditorStyles.wordWrappedMiniLabel);
            foreach (var pair in contacts)
                EditorGUILayout.LabelField($"{pair.first} 与 {pair.second}\n{string.Join(" / ", pair.before)} → {string.Join(" / ", pair.after)}",
                    EditorStyles.wordWrappedMiniLabel);
        }

        AuthorNativeFootPose.Option NativeOption => native != null && nativeIndex >= 0 && nativeIndex < native.Count ? native[nativeIndex] : null;
        float NativeWeight => NativeOption.Weight * strength / 100f;

        void ShowGeometry()
        {
            ReleasePreview();
            overview = useNative ? AuthorToeCoverageVariant.PreviewNative(avatar,body,shoe,socks.ToArray(),closed,NativeOption.Name,NativeWeight)
                : AuthorToeCoverageVariant.Preview(avatar, body, shoe, socks.ToArray(), closed, bias);
            var surface = NewMaterial(new Color(.61f,.64f,.67f));
            var highlight = NewMaterial(new Color(1f,.29f,.035f));
            var shoeColor = NewMaterial(new Color(.19f,.34f,.55f));
            var root = EditorUtility.CreateGameObjectWithHideFlags("鞋头区域", HideFlags.HideAndDontSave);
            owned.Add(root);
            shown = new GameObject[overview.Layers.Count];
            Bounds bounds = default;
            bool first = true;
            for (int i=0; i<shown.Length; i++)
            {
                var l = overview.Layers[i];
                var go = new GameObject(l.Name);
                go.transform.SetParent(root.transform, false);
                var mesh = new Mesh { indexFormat = l.Points.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
                owned.Add(mesh);
                mesh.vertices=fitted && l.Fitted!=null ? l.Fitted : l.Points; mesh.subMeshCount=2;
                mesh.SetTriangles(l.Surface,0); mesh.SetTriangles(l.Coverage,1); mesh.RecalculateNormals(); mesh.RecalculateBounds();
                go.AddComponent<MeshFilter>().sharedMesh=mesh;
                go.AddComponent<MeshRenderer>().sharedMaterials=new[]{i==0?shoeColor:surface, highlight};
                shown[i]=go;
                foreach (int index in l.Coverage)
                {
                    if (first) {bounds = new Bounds(l.Points[index], Vector3.zero); first=false;}
                    else bounds.Encapsulate(l.Points[index]);
                }
            }
            layer=1;
            cameraView = new AuthorFootwearCamera{ Pivot=bounds.center, Distance=Mathf.Max(.02f,bounds.size.magnitude*2.2f), Yaw=yaw, Pitch=20f };
            cameraView.Open(root);
            cameraView.Dirty=true;
            drawnFitted=fitted;
        }

        Material NewMaterial(Color color)
        {
            var shader = Shader.Find("Standard") ?? Shader.Find("Unlit/Color");
            var mat = new Material(shader){ color=color, hideFlags=HideFlags.HideAndDontSave };
            owned.Add(mat); return mat;
        }

        void DrawArea()
        {
            EditorGUILayout.LabelField("橙色标出穿鞋时发生形变的面。", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            layer = EditorGUILayout.Popup("查看部件", layer-1, overview.Layers.Skip(1).Select(l=>l.Name).ToArray()) + 1;
            showShoe = EditorGUILayout.ToggleLeft("叠加鞋面（蓝色）", showShoe);
            fitted = EditorGUILayout.ToggleLeft("显示穿鞋后的脚趾形态", fitted);
            yaw = EditorGUILayout.Slider("观察角度",yaw,-180f,180f);
            if (EditorGUI.EndChangeCheck()) cameraView.Dirty = true;
            if (drawnFitted != fitted)
            {
                for (int i=1;i<shown.Length;i++)
                {
                    var mesh = shown[i].GetComponent<MeshFilter>().sharedMesh;
                    var l = overview.Layers[i];
                    mesh.vertices = fitted && l.Fitted != null ? l.Fitted : l.Points;
                    mesh.RecalculateNormals(); mesh.RecalculateBounds();
                }
                drawnFitted=fitted;
            }
            for(int i=0;i<shown.Length;i++) shown[i].SetActive(i==layer || (i==0 && showShoe));
            cameraView.Yaw=yaw;
            var rect = GUILayoutUtility.GetRect(1f, 232f, GUILayout.ExpandWidth(true));
            if(Event.current.type==EventType.Repaint) {var tex=cameraView.Render(rect); if(tex) GUI.DrawTexture(rect,tex,ScaleMode.ScaleToFit);}
            EditorGUILayout.LabelField(overview.Summary, EditorStyles.wordWrappedLabel);
            if (overview.ShapeRisk) EditorGUILayout.HelpBox("形变途中有翻折或塌面风险。保存的候选需要手动调整或缩小作用区域。", MessageType.Warning);
            if (!string.IsNullOrEmpty(overview.SwitchNotice)) EditorGUILayout.HelpBox(overview.SwitchNotice, MessageType.Warning);
        }

        void ReleasePreview()
        {
            cameraView?.Dispose(); cameraView=null; overview=null;
            for (int i=owned.Count-1;i>=0;i--) if (owned[i]) DestroyImmediate(owned[i]);
            owned.Clear();
        }
    }
}
