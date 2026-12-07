using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview : EditorWindow
    {
        static AuthorFootwearReview requested;
        BuildJob waiting;
        AuthorUpdateReport expected;
        readonly List<Object> owned = new List<Object>();
        readonly AuthorFootwearCamera preview = new AuthorFootwearCamera();
        Scene sandbox;
        GameObject copy;
        Renderer[] parts = Array.Empty<Renderer>();
        bool[] enabledAtBuild;
        int[] roles;
        string[] paths;
        Transform[] feet;
        Quaternion[] rest;
        Vector3 center;
        AuthorSurfaceIntersection.Sample surfaceMarker;
        float distance, zoom = 1f;
        int mode, angle;
        bool flex;
        string sourceLabel, error, search = "";
        Vector2 scroll;
        static readonly string[] Modes = { "完整穿搭", "隐藏所选脚／袜", "只看所选鞋靴" };
        static readonly string[] Roles = { "不隔离", "脚／袜", "鞋靴" };
        static readonly string[] Views = { "正面", "斜侧", "鞋底" };

        internal static void OpenSaved(GameObject body, GameObject outfit)
        {
            var window = GetWindow<AuthorFootwearReview>("鞋尖复核");
            window.Open(body, outfit, "已保存衣装 · " + AssetDatabase.GetAssetPath(outfit));
        }

        internal static BuildJob RequestCandidate(AuthorProject project, AuthorTarget target, AuthorUpdateReport report)
        {
            if (report?.pending != true || string.IsNullOrEmpty(report.candidateId) ||
                !AuthorUpdateReview.Matches(project, target, report))
                throw new InvalidOperationException("请先比较当前输入并生成可核对的候选。");
            if (!report.fastMaterial && target.body != project.sourceBody && !AuthorUpdateReview.ValidDraft(project, target) &&
                (!target.converted || target.convertedFor != AuthorAssets.SourceKey(project, target)))
                throw new InvalidOperationException("本次官方转换输出已失效，请先在工作台接收对应的转换结果。");
            var window = GetWindow<AuthorFootwearReview>("鞋尖复核");
            window.Clear();
            window.expected = report;
            window.waiting = report.fastMaterial ? AuthorUpdateReview.PrepareFastMaterial(project,target) : AuthorUpdateReview.Prepare(project,target);
            window.sourceLabel = "正在生成本次候选的鞋尖对照";
            requested = window;
            return window.waiting;
        }

        internal static void SupplyCandidate(BuildJob job, AuthorUpdateReport report, GameObject candidate)
        {
            if (!requested || requested.waiting != job) return;
            var window = requested;
            var previous = window.expected;
            bool fitting = window.requestedFitGuide;
            window.Clear();
            if (previous.input != report.input || previous.outputStamp != report.outputStamp || previous.fastMaterial != report.fastMaterial)
            {
                window.error = "输入或生成路线已改变，请在工作台核对新的候选。";
                return;
            }
            window.Open(job.target.body, candidate, "本次候选 · " + job.project.productName + " / " + job.target.body.name +
                " · " + report.candidateId.Substring(0,8), true);
            if (fitting) window.EnableFittingGuide(job.target.body);
        }

        void Update()
        {
            UpdateOriginalLayers();
            UpdateFramedLayerScan();
            UpdateLayerToggle();
            UpdateLocalPatch();
            UpdateLiningFit();
            UpdateDrivenNeighbor();
            if (waiting == null || waiting.progress < 1) return;
            string message = waiting.issue;
            Clear();
            error = "本次没有可显示的候选。 " + message;
            Repaint();
        }

        [MenuItem("GameObject/Avatar Workbench/复核所选角色的鞋尖", false, 49)]
        static void OpenSelection()
        {
            var window = GetWindow<AuthorFootwearReview>("鞋尖复核");
            var selected = Selection.activeGameObject;
            var type = AuthorBridge.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor");
            var descriptor = selected && type != null ? selected.GetComponentInParent(type, true) : null;
            if (!descriptor || EditorUtility.IsPersistent(descriptor) || EditorSceneManager.IsPreviewScene(descriptor.gameObject.scene))
            {
                window.Clear();
                window.error = "请在 Hierarchy 中选择已装好衣装的 Avatar 或它的子对象。";
                return;
            }
            window.Open(descriptor.gameObject, null, "场景穿搭 · " + descriptor.gameObject.scene.name + " / " + descriptor.name);
        }

        internal void Open(GameObject body, GameObject outfit, string label, bool temporary = false)
        {
            Clear();
            sourceLabel = label;
            zoom = 1f; flex = false; angle = mode = 0; search = "";
            try
            {
                if (!body) throw new InvalidOperationException("本体引用已失效。");
                sandbox = EditorSceneManager.NewPreviewScene();
                if (EditorUtility.IsPersistent(body))
                    copy = (GameObject)PrefabUtility.InstantiatePrefab(body, sandbox);
                else
                {
                    var holder = EditorUtility.CreateGameObjectWithHideFlags("Footwear preview", HideFlags.HideAndDontSave);
                    SceneManager.MoveGameObjectToScene(holder, sandbox);
                    copy = Instantiate(body, holder.transform);
                    copy.transform.SetParent(null, true);
                    DestroyImmediate(holder);
                }
                if (!EditorUtility.IsPersistent(body)) copy.transform.localScale = body.transform.lossyScale;
                copy.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                Unpack(copy);
                if (outfit)
                {
                    var garment = (GameObject)PrefabUtility.InstantiatePrefab(outfit, copy.transform);
                    garment.name = "Outfit";
                    Unpack(garment);
                }
                string stage = temporary ? System.IO.Path.GetDirectoryName(AssetDatabase.GetAssetPath(outfit)).Replace((char)92,'/') + "/" : null;
                if (temporary)
                {
                    parts = copy.GetComponentsInChildren<Renderer>(true);
                    KeepStagedGeometry(stage);
                }
                shapeLinks = AuthorShapeLinks.Capture(copy);
                AuthorPreview.Process(copy);
                parts = copy.GetComponentsInChildren<Renderer>(true)
                    .Where(r => r is SkinnedMeshRenderer || r is MeshRenderer).ToArray();
                if (temporary) KeepStagedGeometry(stage);
                preview.Open(copy);
                ConnectFx();
                enabledAtBuild = parts.Select(r => r.enabled).ToArray();
                roles = new int[parts.Length];
                paths = parts.Select(r => AnimationUtility.CalculateTransformPath(r.transform, copy.transform)).ToArray();
                var animator = copy.GetComponent<Animator>();
                feet = animator && animator.isHuman ? new[] { animator.GetBoneTransform(HumanBodyBones.LeftFoot),
                    animator.GetBoneTransform(HumanBodyBones.RightFoot) }.Where(b => b).ToArray() : Array.Empty<Transform>();
                rest = feet.Select(f => f.rotation).ToArray();
                if (feet.Length != 0)
                {
                    var toes = new[] { animator.GetBoneTransform(HumanBodyBones.LeftToes), animator.GetBoneTransform(HumanBodyBones.RightToes) };
                    var points = feet.Concat(toes.Where(t => t)).Select(t => t.position).ToArray();
                    var bounds = new Bounds(points[0], Vector3.zero);
                    foreach (var point in points) bounds.Encapsulate(point);
                    var shin = animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
                    var foot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
                    float leg = shin && foot ? Vector3.Distance(shin.position, foot.position) : bounds.size.magnitude;
                    center = bounds.center;
                    distance = Mathf.Max(bounds.size.magnitude * 3.2f, leg * 1.4f, .08f);
                }
                RefreshFrame();
            }
            catch (Exception e) { Clear(); sourceLabel = label; error = e.GetBaseException().Message; }
            Repaint();
        }

        // The transaction deletes Final.prefab and any author-tinted materials when review completes.
        // Retain only staged objects used by the preview. Source asset materials and geometry stay shared.
        void KeepStagedGeometry(string folder)
        {
            bool Staged(Object o) => o && AssetDatabase.GetAssetPath(o).StartsWith(folder, StringComparison.Ordinal);
            var copies = new Dictionary<Object,Object>();
            T Own<T>(T o) where T : Object
            {
                if (!copies.TryGetValue(o, out var value))
                {
                    value = Instantiate(o);
                    value.hideFlags = HideFlags.HideAndDontSave;
                    copies[o] = value; owned.Add(value);
                }
                return (T)value;
            }
            foreach (var renderer in parts)
            {
                if (renderer is SkinnedMeshRenderer skin && Staged(skin.sharedMesh)) skin.sharedMesh = Own(skin.sharedMesh);
                var filter = renderer.GetComponent<MeshFilter>();
                if (filter && Staged(filter.sharedMesh)) filter.sharedMesh = Own(filter.sharedMesh);
                renderer.sharedMaterials = renderer.sharedMaterials.Select(m => {
                    if (!m) return m;
                    var stagedTextures = m.GetTexturePropertyNames().Where(n => Staged(m.GetTexture(n))).ToArray();
                    if (Staged(m.shader)) throw new InvalidOperationException("临时 Shader 随候选清理，请先使用已安装的 Shader 核对。");
                    if (!Staged(m) && stagedTextures.Length == 0) return m;
                    var result = Own(m);
                    foreach (var name in stagedTextures) result.SetTexture(name, Own(m.GetTexture(name)));
                    return result;
                }).ToArray();
            }
        }

        static void Unpack(GameObject root)
        {
            if (PrefabUtility.IsPartOfPrefabInstance(root))
                PrefabUtility.UnpackPrefabInstance(root, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            foreach (var child in root.GetComponentsInChildren<Transform>(true))
                if (PrefabUtility.IsOutermostPrefabInstanceRoot(child.gameObject))
                    PrefabUtility.UnpackPrefabInstance(child.gameObject, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        }

        internal static bool Visible(bool enabled, int role, int comparison) =>
            enabled && (comparison == 0 || (comparison == 1 ? role != 1 : role == 2));

        internal void RefreshFrame()
        {
            if (layerScan != null) StopOriginalLayerScan("显示组合已改变。可在完整穿搭下重新检查。");
            AuthorSurfaceIntersectionWindow.PreviewChanging(copy);
            surfaceMarker = null;
            InvalidateComparison(false);
            if (!copy) return;
            error = null;
            if (!ReviewingReport && mode != 0 && !roles.Contains(mode))
            {
                error = "请先把对应部件标为「" + (fittingGuide ? FitRoles : Roles)[mode] + "」。";
                return;
            }
            for (int i = 0; i < parts.Length; i++)
                parts[i].enabled = mode == 3 ? enabledAtBuild[i] && roles[i] != 0 : Visible(enabledAtBuild[i], roles[i], mode);
            for (int i = 0; i < feet.Length; i++)
                feet[i].rotation = flex ? Quaternion.AngleAxis(-24f, copy.transform.right) * rest[i] : rest[i];
            if (!parts.Any(r=>r.enabled && r.gameObject.activeInHierarchy))
            {
                error = "这个显示组合没有可见部件。可以切换菜单，或重新选择鞋靴。";
                return;
            }
            if (!ReviewingReport && !fittingGuide && feet.Length == 0)
            {
                var chosen = parts.Where((r,i) => roles[i] == 2).ToArray();
                if (chosen.Length == 0) { error = "本体缺少足部骨骼映射。请在部件列表中指定鞋靴以确定机位。"; return; }
                var bounds = chosen[0].bounds;
                foreach (var r in chosen) bounds.Encapsulate(r.bounds);
                center = bounds.center; distance = Mathf.Max(.05f, bounds.size.magnitude * 2.4f);
            }
            SetCamera();
        }

        void SetCamera()
        {
            if (surfaceMarker != null && surfaceMarker.WorldPoint != center) surfaceMarker = null;
            bool bodyView = ReviewingReport || fittingGuide;
            float yaw = angle == 0 ? 0 : angle == 1 ? 58f : bodyView ? (angle == 2 ? -58f : 180f) : 22f;
            float pitch = !bodyView && angle == 2 ? 56f : -7f;
            if (preview.Pivot != center || !Mathf.Approximately(preview.Distance,distance*zoom) || !Mathf.Approximately(preview.Yaw,yaw) || !Mathf.Approximately(preview.Pitch,pitch))
                InvalidateComparison(true);
            preview.Pivot = center;
            preview.Distance = distance * zoom;
            preview.Yaw = yaw;
            preview.Pitch = pitch;
            preview.Dirty = true;
        }

        internal void FocusIntersection(AuthorSurfaceIntersection.Sample sample)
        {
            if (!this || !copy) return;
            if (sample == null) { surfaceMarker = null; preview.Dirty = true; Repaint(); return; }
            center = sample.WorldPoint;
            zoom = 1f;
            distance = Mathf.Max(.09f, Vector3.Distance(sample.WorldStart, sample.WorldEnd) * 3f);
            SetCamera();
            surfaceMarker = sample;
            Focus();
            Repaint();
        }

        void DrawSurfaceMarker(Rect viewport)
        {
            if (surfaceMarker == null || Event.current.type != EventType.Repaint || !preview.ReadyAt(viewport)) return;
            // The review camera orbits its pivot. The selected segment midpoint is at screen centre.
            var mid = viewport.center;
            var color = new Color(1f, .43f, .08f);
            var pixels = preview.PixelSize;
            var image = FitImage(viewport, pixels.x, pixels.y);
            var a = preview.Project(surfaceMarker.WorldStart);
            var b = preview.Project(surfaceMarker.WorldEnd);
            if (a.z > 0 && b.z > 0)
            {
                Vector3 Point(Vector3 p) => new Vector3(image.x + p.x * image.width, image.y + (1f - p.y) * image.height);
                GUI.BeginGroup(viewport);
                Handles.BeginGUI();
                try
                {
                    var offset = (Vector3)viewport.position;
                    using (new Handles.DrawingScope(color)) Handles.DrawAAPolyLine(3f, Point(a) - offset, Point(b) - offset);
                }
                finally { Handles.EndGUI(); GUI.EndGroup(); }
            }
            EditorGUI.DrawRect(new Rect(mid.x - 7f, mid.y - 1f, 14f, 2f), color);
            EditorGUI.DrawRect(new Rect(mid.x - 1f, mid.y - 7f, 2f, 14f), color);
        }

        void OnGUI()
        {
            EditorGUILayout.LabelField(sourceLabel ?? "鞋尖复核", EditorStyles.wordWrappedLabel);
            if (!copy)
            {
                if (!string.IsNullOrEmpty(error)) EditorGUILayout.HelpBox(error, MessageType.Info);
                if (waiting == null && GUILayout.Button("读取 Hierarchy 所选角色")) OpenSelection();
                return;
            }
            EditorGUILayout.LabelField("NDMF 原生蒙皮 · " + fxInfo, EditorStyles.miniLabel);
            if (!ReviewingReport && toggles.Length > 0)
            {
                showMenu = EditorGUILayout.Foldout(showMenu, "试切换实际菜单", true);
                if (showMenu)
                {
                    int index = EditorGUILayout.Popup("开关", selectedToggle, toggleNames);
                    int value = GUILayout.Toolbar(selectedValue, new[]{"菜单默认","关","开"});
                    if (index != selectedToggle || value != selectedValue)
                    {
                        int sample = index != selectedToggle ? 0 : value;
                        if (fittingGuide) SampleFittingToggle(index, sample);
                        else SampleToggle(index, sample);
                    }
                }
            }
            if (ReviewingReport) DrawReportControls();
            else
            {
                if (fittingGuide) DrawFittingGuide();
                EditorGUI.BeginChangeCheck();
                if (!fittingGuide) DrawTrialState();
                mode = GUILayout.Toolbar(mode, fittingGuide ? FitModes : Modes);
                if (!fittingGuide)
                    using (new EditorGUI.DisabledScope(feet.Length == 0)) flex = EditorGUILayout.ToggleLeft("双踝上弯 24°", flex);
                if (EditorGUI.EndChangeCheck()) RefreshFrame();
            }
            EditorGUI.BeginChangeCheck();
            angle = GUILayout.Toolbar(angle, ReviewingReport || fittingGuide ? ReportViews : Views);
            zoom = EditorGUILayout.Slider("镜头距离", zoom, .45f, 2.5f);
            if (EditorGUI.EndChangeCheck()) SetCamera();
            if (!string.IsNullOrEmpty(error)) EditorGUILayout.HelpBox(error, MessageType.Info);
            var rect = GUILayoutUtility.GetRect(140, 200, GUILayout.ExpandWidth(true), GUILayout.Height(Mathf.Clamp(position.height * .43f, 110, 500)));
            DrawComparisonFrame(rect);
            DrawSurfaceMarker(rect);
            if (GUILayout.Button(ReviewingReport ? "定位两层之间的交线" : fittingGuide ? "打开穿模、形态和动骨复核" : "检查此预览的两层网格"))
            {
                if (ReviewingReport) OpenReportIntersection();
                else OpenSurfaceReview();
            }
            DrawComparisonPanel();
            if (ReviewingReport) return;
            search = EditorGUILayout.TextField("筛选构建后的部件", search);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            for (int i = 0; i < parts.Length; i++)
            {
                if (paths[i].IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0) continue;
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(string.IsNullOrEmpty(paths[i]) ? copy.name : paths[i], EditorStyles.wordWrappedMiniLabel);
                    int next = EditorGUILayout.Popup(roles[i], fittingGuide ? FitRoles : Roles, GUILayout.Width(85));
                    if (next != roles[i]) { roles[i] = next; fittedMenuCheck = null; RefreshFrame(); }
                }
            }
            EditorGUILayout.EndScrollView();
        }

        void OnDisable() => Clear();
        void Clear()
        {
            AuthorSurfaceIntersectionWindow.PreviewChanging(copy);
            InvalidateComparison(true);
            drawnPixels = default; drawnViewport = default;
            if (requested == this) requested = null;
            waiting = null; expected = null; surfaceMarker = null;
            ForgetTrial();
            ForgetReport();
            ClearFittingGuide();
            if (graph.IsValid()) graph.Destroy();
            toggles = Array.Empty<WorkbenchMenuControl>(); parameters = null; defaults = null;
            preview.Dispose();
            if (sandbox.IsValid()) EditorSceneManager.ClosePreviewScene(sandbox);
            foreach (var asset in owned) if (asset) DestroyImmediate(asset);
            owned.Clear();
            sandbox = default; copy = null; shapeLinks = null; sourceLabel = null; error = null;
            parts = Array.Empty<Renderer>();
        }
    }
}
