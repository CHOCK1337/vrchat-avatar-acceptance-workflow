using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace AvatarWorkbench
{
    public sealed partial class WorkbenchWindow : EditorWindow
    {
        [SerializeField] GameObject target;
        string taskPath = "", manifestPath = "", sourceKind = "editing_state", message = "", selectedId = "";
        JObject task = new JObject(), stableContext, draft;
        readonly List<ResourceCard> resources = new List<ResourceCard>();
        readonly List<ResourceCard> localResources = new List<ResourceCard>();
        readonly List<JObject> images = new List<JObject>();
        readonly Dictionary<string, Texture2D> thumbnails = new Dictionary<string, Texture2D>();
        WorkbenchPreview preview;
        int previewTargetId;
        Texture2D frozen, historical, before;
        JObject historicalInfo, beforeInfo;
        Rect annotation;
        Vector2 dragStart;
        bool drawing, comparing, busy, restoring, disposed;
        string toast = "选择角色后显示真实画面。", sourceNotice = "暂无预览", receiptSignature = "";
        string toastFeedbackId = "";
        bool toastIsReceipt;
        DateTime taskTime;
        int historyIndex = -1, addressedSeen = -1;
        ObjectField targetField;
        Label projectLabel, candidateLabel, connectionLabel, previewLabel, detailLabel, taskLabel, noticeLabel, emptyResources;
        VisualElement feedbackPanel, previewPanel;
        IMGUIContainer canvas;
        ListView cards;
        TextField input;
        Button refreshButton, freezeButton, compareButton, candidateButton;
        IVisualElementScheduledItem poll, saveJob;
        EventCallback<GeometryChangedEvent> sizeCallback;

        public string BindingPath => string.IsNullOrEmpty(taskPath) ? WorkbenchData.SelectionBinding : taskPath;

        [MenuItem("Tools/改模工作台（Avatar Workbench）")]
        public static void Open() { var w = GetWindow<WorkbenchWindow>(); w.titleContent = new GUIContent("改模工作台"); w.Show(); w.Focus(); }
        [MenuItem("Window/改模工作台（Avatar Workbench）")]
        public static void OpenWindow() => Open();

        void OnEnable()
        {
            disposed = false; minSize = new Vector2(560, 360); wantsMouseMove = true;
            AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
            EditorApplication.quitting += BeforeReload;
            EditorApplication.playModeStateChanged += PreviewPlayModeChanged;
            RestoreState();
            StartSceneSync();
        }
        void OnDisable()
        {
            ReleaseVisualUi();
            SaveState(); disposed = true; poll?.Pause(); saveJob?.Pause();
            StopCodexConnection();
            StopSceneSync();
            AssemblyReloadEvents.beforeAssemblyReload -= BeforeReload;
            EditorApplication.quitting -= BeforeReload;
            EditorApplication.playModeStateChanged -= PreviewPlayModeChanged;
            if (sizeCallback != null) rootVisualElement.UnregisterCallback(sizeCallback);
            ReleaseGraphics();
        }
        void BeforeReload() { SaveState(); poll?.Pause(); StopSceneSync(); StopCodexConnection(); ReleaseGraphics(); }
        void OnBecameInvisible() { windowVisible = false; CancelSourceRead(); StopPreviewCamera(); CloseRadialMenu(); poll?.Pause(); sceneRefreshJob?.Pause(); StopBoothRequests(true); }
        void OnLostFocus() { StopPreviewCamera(); CloseRadialMenu(); }
        void OnBecameVisible() { windowVisible = true; poll?.Resume(); if (followScene && preview == null) sceneBindingPending = true; if (refreshPending || sceneBindingPending) QueueSceneRefresh(); canvas?.MarkDirtyRepaint(); }
        void ReleaseGraphics()
        {
            StopPreviewCamera(); CloseRadialMenu();
            StopBoothRequests(true);
            preview?.Dispose(); preview = null;
            DestroyTexture(ref frozen); DestroyTexture(ref historical); DestroyTexture(ref before);
            foreach (var texture in thumbnails.Values) if (texture) Object.DestroyImmediate(texture);
            thumbnails.Clear();
        }
        static void DestroyTexture(ref Texture2D texture) { if (texture) Object.DestroyImmediate(texture); texture = null; }

        public void CreateGUI()
        {
            poll?.Pause(); saveJob?.Pause();
            if (sizeCallback != null) rootVisualElement.UnregisterCallback(sizeCallback);
            // Rebuilding only replaces visual controls; no Unity project mutation.
            ReleaseGraphics();
            busy = IsBusy(); BuildInterface();
            TryAction(ReadTask);
            BindSceneIfAvailable();
            TryAction(LoadManifest);
            TryAction(LoadPreview);
            TryAction(RestoreDraftTexture);
            if (target && toast == "选择角色后显示真实画面。")
                Toast(draft != null ? "已恢复上次未提交的圈选。写好需求后保存即可。" : "先看模型，再在下方写一句你想修改的内容。");
            UpdateLabels(); RenderFeedback();
            poll = null; nextLocalPollAt = EditorApplication.timeSinceStartup + .25;
            if (WorkbenchCodex.Link() != null && !sendingCodex) ReconnectCodex();
        }

        static VisualElement Row() { var e = new VisualElement(); e.style.flexDirection = FlexDirection.Row; e.style.alignItems = Align.Center; e.style.flexShrink = 0; e.style.minWidth = 0; return e; }
        static VisualElement Pane(float width) { var e = new VisualElement(); e.AddToClassList("aw-pane"); if (width > 0) { e.style.width = width; e.style.flexShrink = 0; } return e; }
        static Label Heading(string text) { var l = new Label(text) { enableRichText = false }; l.AddToClassList("aw-heading"); return l; }
        static Label Wrapped(string text) { var l = new Label(text) { enableRichText = false }; l.style.whiteSpace = WhiteSpace.Normal; l.style.flexShrink = 0; l.style.minWidth = 0; return l; }
        Button MakeButton(string text, Action action, string name) { return new Button(() => TryAction(action)) { text = text, name = name }; }
        void TryAction(Action action) { try { action(); } catch (Exception e) { Toast("这一步没有完成：" + e.Message); } }
        void Toast(string text) { toast = text; toastIsReceipt = false; PublishToast(); }
        // A receipt toast stays tied to one request so a later status change can refresh it.
        void ToastReceipt(string text, string feedbackId) { toast = text; toastFeedbackId = feedbackId; toastIsReceipt = true; PublishToast(); }
        void PublishToast() { if (noticeLabel != null) { noticeLabel.text = toast.Replace("“需求与回复”", "“看回复”"); noticeLabel.tooltip = noticeLabel.text; } }
        static string KindName(string kind) { switch (kind) { case "base": case "body": case "avatar": return "素体"; case "outfit": return "衣服"; case "hair": return "发型"; case "makeup": return "妆容"; case "accessory": return "饰品"; case "plugin": return "插件"; default: return "素材"; } }

        public void UseSelection()
        {
            var go = Selection.activeGameObject;
            if (!go) throw new InvalidOperationException("请在 Hierarchy 或 Project 中选中角色。");
            var root = go.transform;
            for (var t = go.transform; t; t = t.parent)
                if (t.GetComponents<Component>().Any(c => c && c.GetType().Name == "VRCAvatarDescriptor")) { root = t; break; }
            if (!root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any()) root = go.transform.root;
            SetTarget(root.gameObject);
        }
        public void SetTarget(GameObject go) => SetTargetSource(go, "editing_state");
        void SetTargetSource(GameObject go, string kind)
        {
            if (IsBusy()) { Toast("AI 正在修改模型，先保留当前画面。稍后刷新目标。"); targetField?.SetValueWithoutNotify(target); return; }
            if (go && !go.GetComponentsInChildren<Renderer>(true).Any()) throw new InvalidOperationException("所选对象没有模型网格，请选择 Avatar 根对象。");
            sceneBindingNotice = "";
            target = go; sourceKind = go && EditorUtility.IsPersistent(go) ? "candidate_prefab" : kind;
            if (kind == "candidate_prefab") followScene = false;
            else
            {
                followScene = true; sceneBindingPending = true;
                if (go && EditorUtility.IsPersistent(go))
                {
                    var linked = SceneTargetFor(go);
                    if (linked) { target = linked; sourceKind = "editing_state"; }
                    else { followScene = false; sourceKind = "candidate_prefab"; }
                }
                else { pendingSelection = go; BindSceneIfAvailable(); }
            }
            targetField?.SetValueWithoutNotify(target); ClearHistory(); LoadPreview(); SaveState(); UpdateLabels();
        }
        void PickTask()
        {
            var menu = new GenericMenu(); string directory = Path.Combine(WorkbenchData.Project, ".avatar-assembly");
            int count = 0;
            if (Directory.Exists(directory))
                foreach (var path in Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories).Where(p => new[] { "quicktask.json", "assemblytask.json", "task.json" }.Contains(Path.GetFileName(p).ToLowerInvariant())).Take(80))
                {
                    try { var data = WorkbenchData.Read(path); string title = WorkbenchData.Text(data["title"] ?? data["avatar"]);
                        if (string.IsNullOrEmpty(title)) title = Path.GetFileNameWithoutExtension(WorkbenchData.Text((data["candidate"] as JObject)?["path"] ?? (data["candidate"] as JObject)?["id"] ?? data["candidate"] ?? data["new_prefab"]));
                        if (string.IsNullOrEmpty(title)) title = "已有改模任务";
                        string selectedPath = path; menu.AddItem(new GUIContent(title.Replace('/', '／') + " · " + Path.GetFileName(Path.GetDirectoryName(path))), path == taskPath, () => TryAction(() => BindTask(selectedPath))); count++; }
                    catch (IOException) { } catch (Newtonsoft.Json.JsonException) { }
                }
            if (count == 0) menu.AddDisabledItem(new GUIContent("当前工程没有已有任务"));
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("不绑定任务 · 仅提交本次修改请求"), string.IsNullOrEmpty(taskPath), () => TryAction(UnbindTask));
            menu.AddItem(new GUIContent("从其他位置选择已有任务…"), false, () => TryAction(() => { string p = EditorUtility.OpenFilePanel("选择本次改模任务（只读）", WorkbenchData.Project, "json"); if (!string.IsNullOrEmpty(p)) BindTask(p); }));
            menu.ShowAsContext();
        }
        public void UnbindTask()
        {
            taskPath = ""; manifestPath = ""; task = new JObject(); ReadTask(); LoadManifest(); ClearHistory();
            if (target) LoadPreview(); SaveState(); UpdateLabels(); RenderFeedback(); Toast("本次请求不绑定已有任务；目标和选择会自动附上。");
        }
        public void BindTask(string path)
        {
            var data = WorkbenchData.Read(path);
            string project = WorkbenchData.Text(data["project_path"] ?? data["project"]);
            if (!string.IsNullOrEmpty(project) && !string.Equals(Path.GetFullPath(project).TrimEnd('\\', '/'), Path.GetFullPath(WorkbenchData.Project).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("这个任务属于其他 Unity 工程，请选择当前工程的任务。");
            if (data["format"] == null && data["candidate"] == null && data["new_prefab"] == null && data["task_id"] == null)
                throw new InvalidOperationException("这个文件没有任务或候选信息；请选择已有任务记录。");
            taskPath = Path.GetFullPath(path); taskTime = DateTime.MinValue;
            ReadTask(); manifestPath = WorkbenchData.Text(data["screenshot_manifest"] ?? data["image_manifest"]);
            if (!string.IsNullOrEmpty(manifestPath)) manifestPath = WorkbenchData.Resolve(manifestPath, Path.GetDirectoryName(taskPath));
            LoadManifest(); RestoreDraftTexture(); if (followScene) BindSceneIfAvailable(); LoadPreview(); SaveState(); UpdateLabels(); RenderFeedback(); Toast("已绑定已有任务，画面自动跟随当前角色。");
        }
        void ReadTask()
        {
            if (string.IsNullOrEmpty(taskPath)) task = new JObject();
            else { var next = WorkbenchData.Read(taskPath); task = next; taskTime = File.GetLastWriteTimeUtc(taskPath); }
            resources.Clear(); resources.AddRange(WorkbenchData.Resources(task));
            foreach (var local in localResources)
            {
                int existing = resources.FindIndex(x => string.Equals(x.path, local.path, StringComparison.OrdinalIgnoreCase));
                if (existing < 0) resources.Add(local);
                else if (local.productReference != null) resources[existing] = local;
            }
            UpdateResourceList(); UpdateLabels();
        }
        string TaskId => WorkbenchData.Text(task["task_id"], string.IsNullOrEmpty(taskPath) ? "selection-" + Path.GetFileName(Path.GetDirectoryName(WorkbenchData.WindowFile)) : Path.GetFileName(Path.GetDirectoryName(taskPath)));
        string CandidatePath => WorkbenchData.Text((task["candidate"] as JObject)?["path"] ?? (task["candidate"] as JObject)?["asset_path"] ?? (task["candidate"] as JObject)?["id"] ?? task["candidate"] ?? task["new_prefab"]);
        void UseTaskCandidate()
        {
            var go = AssetDatabase.LoadAssetAtPath<GameObject>(CandidatePath);
            if (!go) throw new IOException("任务未指向当前工程中可读取的候选 Prefab。");
            SetTargetSource(go, "candidate_prefab");
        }
        void LoadPreview()
        {
            StopPreviewCamera(); CloseRadialMenu();
            if (IsBusy()) { UpdateLabels(); return; }
            if (!target) { preview?.Dispose(); preview = null; previewTargetId = 0; stableContext = null; watchedObjects.Clear(); watchedAssets.Clear(); sourceNotice = sceneBindingNotice; refreshPending = false; ReadPreviewControls(); UpdateLabels(); canvas?.MarkDirtyRepaint(); return; }
            refreshingPreview = true;
            var next = new WorkbenchPreview();
            try
            {
                next.Load(target);
                if (preview != null && previewTargetId == target.GetInstanceID()) next.KeepCameraFrom(preview);
                var nextContext = Context(next);
                WatchPreviewSource();
                preview?.Dispose(); preview = next;
                previewTargetId = target.GetInstanceID();
                sourceKind = EditorUtility.IsPersistent(target) ? "candidate_prefab" : IsPrefabEditingTarget(target) ? "prefab_stage" : "editing_state";
                sourceNotice = !string.IsNullOrEmpty(preview.SourceNotice) ? preview.SourceNotice : sourceKind == "candidate_prefab" ? "磁盘候选 Prefab · 独立于场景，尚未运行 MA/NDMF" : sourceKind == "prefab_stage" ? "同一 Prefab 编辑对象 · 当前编辑网格，非最终构建" : "同一场景角色 · 原始编辑网格，非最终构建";
                if (!string.IsNullOrEmpty(sceneBindingNotice)) sourceNotice = sceneBindingNotice;
                stableContext = nextContext; refreshPending = false; ReadPreviewControls();
            }
            catch { next.Dispose(); throw; }
            finally { refreshingPreview = false; }
            canvas?.MarkDirtyRepaint(); UpdateLabels();
        }
        JObject Context(WorkbenchPreview sourcePreview = null)
        {
            var c = WorkbenchData.Candidate(task); var t = target ? WorkbenchData.Target(target, sourceKind) : new JObject();
            string assetPath = WorkbenchData.Text(t["asset_path"]);
            if (target)
            {
                if (string.IsNullOrEmpty(assetPath) || !string.Equals(assetPath, CandidatePath, StringComparison.Ordinal)) c = new JObject { ["id"] = string.IsNullOrEmpty(assetPath) ? WorkbenchData.Text(t["global_id"]) : assetPath, ["name"] = target.name };
                if (t["asset_sha256"] != null) c["sha256"] = t["asset_sha256"].DeepClone();
                t["scene_dirty"] = target.scene.IsValid() && target.scene.isDirty;
                if (target.scene.IsValid())
                {
                    string sceneFile = string.IsNullOrEmpty(target.scene.path) ? "" : Path.Combine(WorkbenchData.Project, target.scene.path);
                    t["scene_sha256"] = File.Exists(sceneFile) ? WorkbenchData.FileHash(sceneFile) : null;
                    t["scene_unsaved"] = string.IsNullOrEmpty(target.scene.path);
                    if (target.scene.path == WorkbenchData.Text(task["new_scene"])) t["task_candidate_asset_path"] = CandidatePath;
                    c["scene_sha256"] = t["scene_sha256"]?.DeepClone();
                }
            }
            return new JObject { ["task_id"] = TaskId, ["task_path"] = taskPath, ["binding"] = BindingPath, ["project_path"] = WorkbenchData.Project,
                ["task_revision"] = task["task_revision"]?.DeepClone(), ["candidate"] = c, ["target"] = t, ["snapshot_id"] = Guid.NewGuid().ToString("N"), ["resource_id"] = selectedId,
                ["selected_resources"] = new JArray(resources.Where(ResourceRequested).Select(x => x.Json())),
                ["selected_product_references"] = new JArray(boothReferences.Select(x => x.DeepClone())),
                ["selected_source_references"] = SourceReferences(),
                ["known_controls"] = (sourcePreview ?? preview)?.RenderedControls?.DeepClone() ?? new JObject { ["status"] = "unknown", ["preview_output"] = (sourcePreview ?? preview)?.SceneProxyCount > 0 ? "existing_ndmf_scene_preview" : "source_meshes", ["note"] = "可复用已有场景功能预览；未读取开关数值，不推断最终构建。" } };
        }
        void RefreshAll()
        {
            ReadTask(); LoadManifest(); if (followScene) BindSceneIfAvailable(); if (!historical) LoadPreview(); RenderFeedback(); UpdateLabels();
            Toast(IsBusy() ? "AI 正在修改模型，显示上一份稳定预览。" : "已刷新本次任务与目标；没有运行构建。");
        }

        public void AddDroppedPaths(string[] paths)
        {
            int added = 0, ignored = 0; bool truncated = false;
            foreach (string original in paths ?? Array.Empty<string>())
            {
                string path = original.Replace('\\', '/');
                if (AssetDatabase.IsValidFolder(path))
                {
                    var prefabs = AssetDatabase.FindAssets("t:Prefab", new[] { path });
                    foreach (string guid in prefabs.Take(300)) if (AddResource(AssetDatabase.GUIDToAssetPath(guid))) added++;
                    if (prefabs.Length == 0) { if (AssetDatabase.FindAssets("t:MonoScript", new[] { path }).Length > 0 && AddResource(path, "plugin")) added++; else ignored++; }
                    if (prefabs.Length > 300) truncated = true;
                }
                else if (Directory.Exists(path))
                {
                    // Only the chosen folder's top level is read. A pictures-only folder is not an installation resource.
                    string full = Path.GetFullPath(path).TrimEnd('\\', '/');
                    if (full == Path.GetPathRoot(full).TrimEnd('\\', '/')) { ignored++; continue; }
                    bool usable = Directory.EnumerateFiles(full, "*", SearchOption.TopDirectoryOnly).Take(1000).Any(f => new[] { ".prefab", ".unitypackage", ".cs", ".asmdef" }.Contains(Path.GetExtension(f).ToLowerInvariant()) || Path.GetFileName(f) == "package.json");
                    if (usable && AddResource(full, "directory")) added++; else ignored++;
                }
                else if (new[] { ".prefab", ".unitypackage" }.Contains(Path.GetExtension(path).ToLowerInvariant())) { if (AddResource(path)) added++; }
                else ignored++;
            }
            ReadTask(); SaveState(); Toast("已加入 " + added + " 项选择；点击卡片只查看。" + (ignored > 0 ? " 已忽略贴图、色卡、封面或不支持的文件。" : "") + (truncated ? " 目录过大，本次只读取前 300 项，请缩小目录。" : ""));
        }
        bool AddResource(string path, string kind = "other")
        {
            if (localResources.Count >= 300) throw new IOException("本次选择最多 300 项，请缩小素材范围。");
            if (resources.Any(x => x.path == path) || localResources.Any(x => x.path == path)) return false;
            var card = new ResourceCard { id = "ui-" + WorkbenchData.Hash(Encoding.UTF8.GetBytes(path)).Substring(0, 16), name = Path.GetFileNameWithoutExtension(path), path = path, kind = kind, state = "selected", note = "本地选择，尚未交给原工作流处理。" };
            localResources.Add(card); requestedResourceIds?.Add(card.id); return true;
        }
        void RemoveLocalSelection() { localResources.RemoveAll(r => r.id == selectedId); selectedId = ""; ReadTask(); SaveState(); }
        Texture Thumbnail(ResourceCard r)
        {
            if (!string.IsNullOrEmpty(r.thumbnail))
            {
                string path = WorkbenchData.Resolve(r.thumbnail, string.IsNullOrEmpty(taskPath) ? WorkbenchData.Project : Path.GetDirectoryName(taskPath));
                string key = WorkbenchCoverImage.Fingerprint(path);
                if (thumbnails.TryGetValue(key, out var texture)) return texture;
                if (thumbnails.Count >= 32) {
                    var visible = rootVisualElement.Query<Image>().ToList().Select(i => i.image).ToArray();
                    string evict = thumbnails.Keys.FirstOrDefault(k => !thumbnails[k] || !visible.Contains(thumbnails[k]));
                    if (evict == null) return null; Object.DestroyImmediate(thumbnails[evict]); thumbnails.Remove(evict);
                }
                try { texture = WorkbenchCoverImage.Load(path, 600); thumbnails[key] = texture; return texture; } catch (IOException) { thumbnails[key] = null; return null; } catch (UnauthorizedAccessException) { thumbnails[key] = null; return null; }
            }
            return string.IsNullOrEmpty(r.path) ? EditorGUIUtility.IconContent("Prefab Icon").image : AssetDatabase.GetCachedIcon(r.path);
        }

        void PickManifest()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("选择已有 PNG / JPEG 图片…"), false, () => TryAction(() =>
            {
                string path = EditorUtility.OpenFilePanelWithFilters("选择已有原图", WorkbenchData.Project, new[] { "原图", "png,jpg,jpeg" }); if (string.IsNullOrEmpty(path)) return;
                var texture = WorkbenchData.LoadImage(path); Object.DestroyImmediate(texture);
                string file = Path.Combine(Path.GetDirectoryName(WorkbenchData.WindowFile), "selected-image-manifest.json");
                WorkbenchData.Write(file, new JObject { ["items"] = new JArray(new JObject { ["path"] = path, ["title"] = Path.GetFileName(path), ["view"] = "视角未记录",
                    ["state"] = "原图状态未记录", ["capture_kind"] = "unknown", ["candidate"] = new JObject(), ["sha256"] = WorkbenchData.FileHash(path) }) });
                BindImages(file); ShowHistory(0); Toast("显示已有图片；未提供候选身份，按参考/历史图处理。");
            }));
            menu.AddItem(new GUIContent("选择已有截图清单…"), false, () => TryAction(() => { string path = EditorUtility.OpenFilePanel("选择已有原图清单", string.IsNullOrEmpty(taskPath) ? WorkbenchData.Project : Path.GetDirectoryName(taskPath), "json"); if (!string.IsNullOrEmpty(path)) BindImages(path); }));
            menu.ShowAsContext();
        }
        public void BindImages(string path)
        {
            if (!(WorkbenchData.Read(path)["items"] is JArray)) throw new IOException("截图清单需要包含 items。");
            manifestPath = Path.GetFullPath(path); ClearHistory(); LoadManifest(); SaveState();
        }
        void LoadManifest()
        {
            images.Clear();
            if (!string.IsNullOrEmpty(manifestPath))
            {
                var data = WorkbenchData.Read(manifestPath);
                if (!(data["items"] is JArray items)) throw new IOException("请选择包含 items 的已有截图清单。不会根据文件名推断视角或候选。");
                if (items.Count > 80) throw new IOException("本次截图清单最多 80 张，请只列相关原图。");
                foreach (var item in items.OfType<JObject>()) images.Add((JObject)item.DeepClone());
            }
            UpdateLabels();
        }
        void ShowHistory(int index)
        {
            var info = images[index]; string path = WorkbenchData.Resolve(WorkbenchData.Text(info["path"]), Path.GetDirectoryName(manifestPath));
            var texture = WorkbenchData.LoadImage(path);
            string actualHash = WorkbenchData.FileHash(path);
            if (info["sha256"] != null && WorkbenchData.Text(info["sha256"]) != actualHash) { Object.DestroyImmediate(texture); throw new IOException("原图与清单哈希不一致，拒绝将新图当作旧图。"); }
            DestroyTexture(ref historical); historical = texture; historicalInfo = (JObject)info.DeepClone(); historicalInfo["path"] = path; historicalInfo["sha256"] = actualHash; historyIndex = index;
            sourceNotice = "历史原图 · " + WorkbenchData.Identity(info["candidate"] as JObject) + " · " + WorkbenchData.Text(info["capture_kind"], "处理层级未知");
            comparing = false; UpdateLabels(); canvas.MarkDirtyRepaint();
        }
        void ClearHistory() { DestroyTexture(ref historical); historicalInfo = null; historyIndex = -1; comparing = false; }
        void SetBeforeImage()
        {
            if (!historical || historicalInfo == null) { Toast("请先选择一张真实的已有原图，再设为前图。"); return; }
            var next = WorkbenchData.LoadImage(WorkbenchData.Text(historicalInfo["path"])); DestroyTexture(ref before); before = next; beforeInfo = (JObject)historicalInfo.DeepClone();
            SaveState(); UpdateLabels(); Toast("已将这张原图指定为修改前；前图身份保持原记录。");
        }

        void DrawPreview()
        {
            if (canvas == null) return;
            var area = new Rect(0, 0, canvas.contentRect.width, canvas.contentRect.height);
            if (area.width < 2 || area.height < 2) return;
            EditorGUI.DrawRect(area, new Color(.08f, .095f, .13f));
            Texture texture = frozen ? frozen : historical ? historical : preview?.Frame;
            if (!frozen && !historical && !busy && Event.current.type == EventType.Repaint && preview != null)
            {
                try { bool wasEmpty = preview.Frame == null; texture = preview.Render(comparing ? new Rect(0, 0, area.width * .5f - 2, area.height) : area); if (wasEmpty && texture != null) rootVisualElement.schedule.Execute(UpdateLabels); }
                catch (Exception e) { Toast("预览未完成：" + e.Message); }
            }
            if (!texture) { GUI.Label(new Rect(14, 22, area.width - 28, 80), busy ? "AI 正在修改模型。暂无可复用的稳定画面。" : sceneBindingPending ? "正在读取当前场景角色…" : sceneBindingNotice, EditorStyles.wordWrappedLabel); return; }
            Rect currentArea = area;
            if (comparing && before && !frozen)
            {
                var first = new Rect(0, 0, area.width * .5f - 2, area.height); DrawImage(first, before);
                currentArea = new Rect(area.width * .5f + 2, 0, area.width * .5f - 2, area.height);
                GUI.Label(new Rect(8, 8, first.width - 16, 40), "指定前图（历史）\n" + WorkbenchData.Identity(beforeInfo?["candidate"] as JObject));
            }
            Rect imageRect = DrawImage(currentArea, texture);
            if (historical && !frozen)
                GUI.Label(new Rect(currentArea.x + 8, 8, currentArea.width - 16, 24), "已有截图 · 不是实时模型");
            if (frozen)
            {
                GUI.Label(new Rect(8, 8, area.width - 16, 20), "冻结画面 · 拖动框选 · " + WorkbenchData.Identity(draft?["candidate"] as JObject));
                var e = Event.current;
                if (e.type == EventType.MouseDown && e.button == 0 && imageRect.Contains(e.mousePosition)) { drawing = true; dragStart = Normalize(e.mousePosition, imageRect); annotation = new Rect(dragStart, Vector2.zero); e.Use(); }
                if (drawing && (e.type == EventType.MouseDrag || e.type == EventType.MouseUp))
                {
                    var end = Normalize(e.mousePosition, imageRect); annotation = Rect.MinMaxRect(Mathf.Min(dragStart.x, end.x), Mathf.Min(dragStart.y, end.y), Mathf.Max(dragStart.x, end.x), Mathf.Max(dragStart.y, end.y));
                    if (e.type == EventType.MouseUp) { drawing = false; SaveState(); } e.Use(); canvas.MarkDirtyRepaint();
                }
                if (annotation.width > 0 && annotation.height > 0)
                {
                    Rect selected = new Rect(imageRect.x + annotation.x * imageRect.width, imageRect.y + annotation.y * imageRect.height, annotation.width * imageRect.width, annotation.height * imageRect.height);
                    EditorGUI.DrawRect(selected, new Color(.25f, .85f, 1, .12f));
                    EditorGUI.DrawRect(new Rect(selected.x, selected.y, selected.width, 2), Color.cyan); EditorGUI.DrawRect(new Rect(selected.x, selected.yMax - 2, selected.width, 2), Color.cyan);
                    EditorGUI.DrawRect(new Rect(selected.x, selected.y, 2, selected.height), Color.cyan); EditorGUI.DrawRect(new Rect(selected.xMax - 2, selected.y, 2, selected.height), Color.cyan);
                }
            }
            else if (!historical && !busy && preview != null)
            {
                HandlePreviewCamera(area);
            }
        }
        static Vector2 Normalize(Vector2 p, Rect r) => new Vector2(Mathf.Clamp01((p.x - r.x) / r.width), Mathf.Clamp01((p.y - r.y) / r.height));
        static Rect DrawImage(Rect area, Texture image)
        {
            float scale = Mathf.Min(area.width / image.width, area.height / image.height); var r = new Rect(area.center.x - image.width * scale * .5f, area.center.y - image.height * scale * .5f, image.width * scale, image.height * scale);
            GUI.DrawTexture(r, image, ScaleMode.StretchToFill, false); return r;
        }

        public void BeginFeedback()
        {
            StopPreviewCamera(); CloseRadialMenu();
            SelectPanel("preview");
            if (draft != null && frozen) { Toast("正在圈选这份冻结画面；其候选身份保持不变。"); return; }
            if (draft != null) { RestoreDraftTexture(); Toast("已恢复尚未提交的冻结画面。提交或保留后可继续预览。"); UpdateLabels(); canvas.MarkDirtyRepaint(); return; }
            JObject context, image;
            if (historical && historicalInfo != null)
            {
                frozen = WorkbenchData.LoadImage(WorkbenchData.Text(historicalInfo["path"]));
                context = Context(); context["candidate"] = historicalInfo["candidate"]?.DeepClone() ?? new JObject();
                context["target"] = historicalInfo["source"]?.DeepClone() ?? historicalInfo["target"]?.DeepClone() ?? new JObject { ["status"] = "unknown", ["note"] = "历史图未提供原目标，不绑定当前角色。" };
                if (historicalInfo["task_id"] != null) { context["task_id"] = historicalInfo["task_id"].DeepClone(); context["image_task_id"] = historicalInfo["task_id"].DeepClone(); }
                foreach (string field in new[] { "binding", "task_path", "task_revision", "snapshot_id" }) if (historicalInfo[field] != null) context[field] = historicalInfo[field].DeepClone();
                image = (JObject)historicalInfo.DeepClone(); image["source_path"] = image["path"]?.DeepClone(); image["source_sha256"] = image["sha256"]?.DeepClone();
                if (historicalInfo["known_controls"] != null) context["known_controls"] = historicalInfo["known_controls"].DeepClone();
            }
            else
            {
                if (preview == null || stableContext == null) throw new InvalidOperationException("暂无真实画面，可直接输入自然语言请求。");
                frozen = preview.Capture(); context = (JObject)stableContext.DeepClone();
                if (preview.RenderedControls != null) context["known_controls"] = preview.RenderedControls.DeepClone();
                image = new JObject { ["view"] = preview.RenderedView?.DeepClone(), ["state"] = preview.RenderedControls != null ? ((bool?)preview.RenderedControls["physics_simulated"] == true ? "Unity 原生动画与 PhysBone 预览；实际帧状态随原图保存" : "Unity 原生动画预览；该帧尚未模拟 PhysBone") : "编辑态快照；功能开关未知", ["capture_kind"] = preview.RenderedControls != null ? "unity_native_gpu_skinning" : WorkbenchData.Text(context["target"]?["preview_kind"], sourceKind),
                    ["candidate"] = context["candidate"]?.DeepClone(), ["source"] = context["target"]?.DeepClone() };
            }
            // Resource selection belongs to this feedback, while target/image belong to the frozen frame.
            var selection = Context();
            string frozenTarget = WorkbenchData.Text((context["target"] as JObject)?["global_id"]);
            bool sameTarget = frozenTarget.Length > 0 && frozenTarget == (string)selection["target"]?["global_id"]
                && (string)context["binding"] == BindingPath && WorkbenchData.SameCandidate(context["candidate"] as JObject, selection["candidate"] as JObject);
            context["compatibility"] = sameTarget ? CompatibilityRecord()?.DeepClone() : null;
            context["selected_resources"] = selection["selected_resources"]?.DeepClone(); context["resource_id"] = selectedId;
            context["selected_product_references"] = new JArray(boothReferences.Select(x => x.DeepClone()));
            context["selected_source_references"] = SourceReferences();
            byte[] bytes = frozen.EncodeToPNG(); string folder = Path.Combine(WorkbenchData.Space(WorkbenchData.Text(context["binding"])), "drafts"); Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".png"); File.WriteAllBytes(file, bytes);
            image["path"] = file; image["sha256"] = WorkbenchData.Hash(bytes); image["width"] = frozen.width; image["height"] = frozen.height;
            context["image"] = image; context["frozen_at"] = WorkbenchData.Now; draft = context; annotation = new Rect(); comparing = false;
            SaveState(); UpdateLabels(); Toast("已截图。在图上拖出问题区域，下面写一句说明，再发送。"); canvas.MarkDirtyRepaint();
        }
        void LeaveAnnotation() { DestroyTexture(ref frozen); ClearHistory(); UpdateLabels(); canvas.MarkDirtyRepaint(); Toast(draft != null ? "未提交的圈选与原图已保留；“指出问题”可继续。" : "返回模型预览。"); }
        void DiscardDraft() { draft = null; annotation = new Rect(); DestroyTexture(ref frozen); SaveState(); UpdateLabels(); canvas.MarkDirtyRepaint(); Toast("已放弃本条未提交圈选；原图和已保存反馈保留。"); }
        public void SubmitFeedback() { SaveFeedback(); }
        JObject SaveFeedback()
        {
            if (string.IsNullOrWhiteSpace(message) || message.Length > 5000) throw new InvalidOperationException("请输入 1–5000 字的修改意见。");
            JObject context = draft != null ? (JObject)draft.DeepClone() : Context();
            string binding = WorkbenchData.Text(context["binding"]); string request = Guid.NewGuid().ToString("N");
            string id = WorkbenchData.Hash(Encoding.UTF8.GetBytes(Path.GetFileName(WorkbenchData.Space(binding)) + "|" + request)).Substring(0, 32);
            JObject image = context["image"] as JObject;
            if (image != null && WorkbenchData.FileHash(WorkbenchData.Text(image["path"])) != WorkbenchData.Text(image["sha256"])) throw new IOException("冻结原图已变化，反馈未保存。");
            var entry = new JObject { ["format"] = "avatar-ui-feedback-v1", ["id"] = id, ["request_id"] = request,
                ["created_at"] = WorkbenchData.Now, ["task_id"] = context["task_id"]?.DeepClone(), ["task_revision"] = context["task_revision"]?.DeepClone(),
                ["task_path"] = context["task_path"]?.DeepClone(), ["project_path"] = context["project_path"]?.DeepClone(),
                ["candidate"] = context["candidate"]?.DeepClone(), ["snapshot_id"] = context["snapshot_id"]?.DeepClone(),
                ["target"] = context["target"]?.DeepClone(), ["selected_resources"] = context["selected_resources"]?.DeepClone(),
                ["selected_product_references"] = context["selected_product_references"]?.DeepClone() ?? new JArray(),
                ["selected_source_references"] = context["selected_source_references"]?.DeepClone() ?? new JArray(),
                ["compatibility"] = draft != null ? context["compatibility"]?.DeepClone() : CompatibilityRecord()?.DeepClone(),
                ["resource_id"] = context["resource_id"]?.DeepClone(), ["image"] = image?.DeepClone(), ["known_controls"] = context["known_controls"]?.DeepClone(),
                ["rect"] = image != null && annotation.width > .001f && annotation.height > .001f ? new JObject { ["x"] = annotation.x, ["y"] = annotation.y, ["w"] = annotation.width, ["h"] = annotation.height } : null,
                ["category"] = image == null ? "change" : "visual", ["message"] = message, ["status"] = "received", ["execution_started"] = false,
                ["model_route"] = WorkbenchModels.Route(),
                ["stale_relative_to_current"] = !WorkbenchData.SameCandidate(context["candidate"] as JObject, Context()["candidate"] as JObject),
                ["notice"] = "图片坐标不是网格坐标。已发送不代表已读；已回应不代表修复通过；没有上传授权。" };
            if (entry["rect"] is JObject rect) entry["pixel_rect"] = new JObject { ["x"] = Mathf.RoundToInt((float)rect["x"] * (int)image["width"]), ["y"] = Mathf.RoundToInt((float)rect["y"] * (int)image["height"]), ["w"] = Mathf.RoundToInt((float)rect["w"] * (int)image["width"]), ["h"] = Mathf.RoundToInt((float)rect["h"] * (int)image["height"]) };
            WorkbenchData.Write(Path.Combine(WorkbenchData.Inbox(binding), id + ".json"), entry);
            draft = null; annotation = new Rect(); DestroyTexture(ref frozen); message = ""; input?.SetValueWithoutNotify("");
            compatKey = null; fitDecision = "from_request"; fitDecisionFor = "";
            SaveState(); RenderFeedback(); UpdateLabels(); ToastReceipt("已保存，等待 " + WorkbenchModels.RouteName(entry["model_route"] as JObject) + " 读取" + (binding != BindingPath ? "（原图所属任务的收件箱）" : "") + "。", id); canvas?.MarkDirtyRepaint();
            return entry;
        }

        [NonSerialized] bool takeoverWaiting;
        bool IsBusy() => IsBusy(WorkbenchData.Consumer(BindingPath));
        static bool IsBusy(JObject consumer) => (bool?)consumer?["busy"] == true || EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode;
        void PollLocalReceipts()
        {
            if (disposed || !windowVisible || rootVisualElement.panel == null) return;
            PollSceneSync();
            // During a takeover the label counts down, so it refreshes on every poll.
            bool next = IsBusy(); if (busy != next || (busy && WorkbenchData.UserEditing(BindingPath))) { busy = next; UpdateLabels(); canvas?.MarkDirtyRepaint(); }
            TryAction(() =>
            {
                if (!string.IsNullOrEmpty(taskPath) && File.Exists(taskPath) && File.GetLastWriteTimeUtc(taskPath) != taskTime)
                {
                    string candidateBefore = CandidatePath, sceneBefore = WorkbenchData.Text(task["new_scene"]);
                    ReadTask();
                    // Hosts append validation notes to the task often. Only a changed candidate
                    // or task scene replaces an active try-on; source edits still reach the watchers.
                    bool candidateChanged = CandidatePath != candidateBefore || WorkbenchData.Text(task["new_scene"]) != sceneBefore;
                    bool keepTrial = !candidateChanged && preview?.Gesture != null;
                    if (!keepTrial) QueueSceneRefresh();
                    else if (target && !frozen && !historical) stableContext = Context(preview);
                    Toast(keepTrial ? "任务有新进展；正在试穿的画面保持不变。" : candidateChanged ? "任务换了新的修改版本，空闲时自动刷新画面；圈选截图保留原版本。" : "任务有新进展，空闲时自动刷新画面；圈选截图保留原版本。");
                }
                string signature = WorkbenchData.FeedbackSignature(BindingPath);
                if (signature != receiptSignature)
                {
                    receiptSignature = signature;
                    var entries = WorkbenchData.Feedback(BindingPath); RenderFeedback(entries);
                    // Saving a request or a seen/processing receipt is not a model change. Refresh
                    // the static view once when a host finishes a reply; keep any trial pose.
                    int addressed = entries.Count(x => WorkbenchData.Text(x["status"]) == "addressed");
                    if (addressedSeen >= 0 && addressed > addressedSeen && preview?.Gesture == null) QueueSceneRefresh();
                    addressedSeen = addressed;
                }
                UpdateLabels();
            });
        }
        void UpdateLabels()
        {
            if (projectLabel == null) return;
            var consumer = WorkbenchData.Consumer(BindingPath);
            busy = IsBusy(consumer);
            bool manual = WorkbenchData.UserEditing(BindingPath);
            if (manualControlButton != null)
            {
                manualControlButton.text = manual ? "交回 AI" : "我来操作";
                manualControlButton.tooltip = manual ? "允许 AI 响应后续需求。发送需求时也会自动交回。"
                    : "保留当前候选，暂停 AI 的新写入，自己修改。AI 正在写入时，最多等 " + WorkbenchData.TakeoverGraceSeconds + " 秒。";
            }
            string mcpStatus = McpStatus();
            projectLabel.text = "工程：" + WorkbenchData.Project + "\nUnity：" + Application.unityVersion + "\n任务：" + BindingPath + "\n" + mcpStatus;
            if (connectingCodex)
            {
                connectionLabel.text = "正在连接 Codex…"; connectionHelp.text = "核对已绑定的现有会话，不调用模型。";
            }
            else if (codexLink != null)
            {
                connectionLabel.text = "Codex 已连接";
                connectionHelp.text = "下方输入后点“发送给 Codex”，原话、角色、候选和素材自动附上。";
            }
            else if (consumer == null)
            {
                connectionLabel.text = busy ? "Unity 忙碌 · 暂不刷新画面" : "Codex 未连接";
                connectionHelp.text = string.IsNullOrEmpty(codexError) ? "首次绑定会话后可在这里直接发送；未连接时请求仍会保存。" : codexError;
            }
            else
            {
                connectionLabel.text = (bool?)consumer["busy"] == true ? "Codex 正在处理 · 先保留当前画面" : busy ? "Unity 忙碌 · 暂不刷新画面" : "Codex 接收会话已登记";
                connectionHelp.text = "请求会在该会话下次读取时处理；收到真实答复后显示在右侧。";
            }
            helpButton.text = WorkbenchCodex.Link() == null ? "连接 Codex" : "重新连接";
            helpButton.SetEnabled(!connectingCodex && !sendingCodex);
            ApplyModelLabels();
            string connectionTip = (codexLink != null && WorkbenchModels.Active == WorkbenchModels.CodexHost ? WorkbenchData.Text(codexLink["title"]) + "\n" : "") + connectionHelp.text + "\n" + mcpStatus;
            // The title is cut with an ellipsis in the narrow rail, so both tooltips start with its full text.
            if (manual)
            {
                bool writing = (bool?)consumer?["busy"] == true;
                // Several paths refresh these labels, so the end of the wait is announced here.
                if (takeoverWaiting && !writing) Toast("现在可以操作了。改好后直接发送复查需求，操作权会一起交回 AI。");
                takeoverWaiting = writing;
                connectionLabel.text = writing ? "接管中 · 约 " + WorkbenchData.LeaseSecondsLeft(consumer) + " 秒后可操作" : "由你操作";
                connectionHelp.text = writing ? "AI 不能再续租；这次写入结束或倒计时走完，控件自动恢复。AI 已经停了的话，在“更多”里点“立即接管”。"
                    : "改好后直接发送复查需求，操作权会一起交回 AI。";
                connectionTip = connectionHelp.text;
            }
            else takeoverWaiting = false;
            connectionLabel.tooltip = connectionBox.tooltip = connectionLabel.text + "\n" + connectionTip;
            var shown = (frozen ? draft?["candidate"] : historical ? historicalInfo?["candidate"] : stableContext?["candidate"]) as JObject;
            candidateLabel.text = "画面版本：" + WorkbenchData.Identity(shown ?? WorkbenchData.Candidate(task)) + "\n" + sourceNotice;
            previewLabel.text = frozen ? "截图圈问题中" : historical ? "历史截图" : busy ? "AI 修改中 · 显示上一帧" : preview?.Gesture?.PhysicsRunning == true ? "动态预览中" : preview?.Gesture?.Moving == true ? "正在切换…" : preview?.Gesture != null ? "试穿中 · 不改动模型" : "当前模型";
            previewLabel.tooltip = candidateLabel.text;
            if (sceneSourceLabel != null)
            {
                bool showingPreviousTarget = preview != null && target && previewTargetId != target.GetInstanceID();
                sceneSourceLabel.text = frozen ? "圈选截图 · 保留当时的版本" : historical ? "历史截图 · 不跟随现场" : busy ? "AI 正在修改 · 先显示上一帧" : showingPreviousTarget ? "旧画面 · " + WorkbenchData.Text(stableContext?["target"]?["name"]) : !target ? sceneBindingNotice : preview?.Gesture != null ? "试穿 · " + target.name + " · 不改动模型" : !EditorUtility.IsPersistent(target) ? (IsPrefabEditingTarget(target) ? "Prefab 编辑中 · " : "当前模型 · ") + target.name + (preview?.SceneProxyCount > 0 ? " · 含 MA 效果" : "") : "保存的版本 · " + target.name;
                sceneSourceLabel.tooltip = candidateLabel.text;
            }
            compareButton?.SetEnabled(before && !frozen);
            if (compareButton != null) { compareButton.text = comparing ? "退出对比" : "前后对比"; compareButton.tooltip = before ? "与已选择的修改前原图对照" : "没有修改前原图；可从来源菜单打开历史图并设为对照。"; }
            freezeButton?.SetEnabled(frozen || historical || preview?.Frame != null || draft != null);
            if (freezeButton != null) freezeButton.text = frozen ? "圈选中" : draft != null ? "继续圈选" : "截图圈问题";
            bool canMoveCamera = preview != null && !historical && !frozen && !busy;
            cameraViewButton?.SetEnabled(canMoveCamera);
            foreach (string name in new[] { "view-正面", "view-侧面", "view-背面", "focus-全身", "focus-头部", "focus-上身", "focus-鞋子" }) rootVisualElement.Q<Button>(name)?.SetEnabled(canMoveCamera);
            var returnButton = rootVisualElement.Q<Button>("return-preview"); if (returnButton != null) { returnButton.SetEnabled(frozen || historical); returnButton.style.display = frozen || historical ? DisplayStyle.Flex : DisplayStyle.None; }
            UpdatePreviewControls();
            rootVisualElement.Q<Button>("discard-feedback")?.SetEnabled(draft != null);
            refreshButton?.SetEnabled(!busy); candidateButton?.SetEnabled(!string.IsNullOrEmpty(CandidatePath) && !busy);
            targetField?.SetEnabled(!busy); rootVisualElement.Q<Button>("use-selection")?.SetEnabled(!busy);
            var req = task["explicit_requirements"] as JArray;
            string phase = WorkbenchData.Text(task["phase"] ?? task["status"]);
            if (!string.IsNullOrEmpty(taskPath)) activityLabel.text = WorkbenchUiRules.PhaseLabel(phase);
            activityLabel.style.display = string.IsNullOrEmpty(taskPath) ? DisplayStyle.None : DisplayStyle.Flex;
            var parts = new List<string>();
            if (req != null && req.Count > 0) parts.Add(string.Join("\n", req.Take(3).Select(x => "• " + WorkbenchData.Text(x))));
            if (req != null && req.Count > 3) parts.Add("另有 " + (req.Count - 3) + " 项要求，见技术详情。");
            string nextAction = WorkbenchData.Text(task["next_action"]);
            if (!string.IsNullOrWhiteSpace(nextAction)) parts.Add("接下来：" + WorkbenchUiRules.Short(nextAction, 160));
            if (task["known_issues"] is JArray issues && issues.Count > 0) parts.Add("需要注意：" + WorkbenchUiRules.Short(WorkbenchData.Text(issues[0]), 160));
            taskLabel.text = parts.Count > 0 ? string.Join("\n\n", parts) : "想安装素材就先选择素材；只想调整外观，可以直接写需求。";
            taskDetails.text = "原任务阶段：" + phase + "\n原任务要求：\n" + (req == null ? "未记录" : string.Join("\n", req.Select(x => WorkbenchData.Text(x))));
            taskLabel.tooltip = string.IsNullOrEmpty(taskPath) ? "" : "显示来自原任务的记录，不等于当前画面已经通过验收。";
            UpdateComposer();
        }
        // Assemblies only change on a domain reload, which also resets these statics.
        static bool mcpSearched;
        static Type mcpConnection;
        static string McpStatus()
        {
            if (!mcpSearched)
            {
                mcpSearched = true;
                mcpConnection = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("UnityMCP.Editor.UnityMCPConnection")).FirstOrDefault(t => t != null);
            }
            if (mcpConnection == null) return "当前工程未发现 UnityMCP";
            return (bool?)mcpConnection.GetProperty("IsListening")?.GetValue(null) == true ? "UnityMCP 已监听" : "UnityMCP 未监听";
        }
        void RenderFeedback(List<JObject> entries = null)
        {
            if (feedbackPanel == null) return;
            feedbackPanel.Clear(); entries = entries ?? WorkbenchData.Feedback(BindingPath);
            var sentEntry = string.IsNullOrEmpty(toastFeedbackId) ? null : entries.FirstOrDefault(x => WorkbenchData.Text(x["id"]) == toastFeedbackId);
            bool receiptToast = toastIsReceipt && sentEntry != null;
            if (receiptToast)
            {
                string latestStatus = WorkbenchData.Text(sentEntry["status"]);
                string routeName = WorkbenchModels.RouteName(sentEntry["model_route"] as JObject);
                if (latestStatus == "addressed") ToastReceipt(routeName + " 已回复：去“看回复”查看，再在预览里确认效果。", toastFeedbackId);
                else if (latestStatus == "waiting_user") ToastReceipt("轮到你操作。去“看回复”查看候选和手动步骤。", toastFeedbackId);
                else if (latestStatus == "seen") ToastReceipt(routeName + " 已实际读取，等待后续回应。", toastFeedbackId);
                else if (latestStatus == "processing_feedback") ToastReceipt(routeName + " 已确认正在处理，请查看实际回应与模型。", toastFeedbackId);
            }
            int waiting = entries.Count(WorkbenchData.AwaitingAgent);
            guideHandoff = (string)entries.FirstOrDefault()?["status"] == "waiting_user";
            guideRequests = entries.Count; guideWaiting = waiting; UpdateStepGuide();
            feedbackTab.text = "看回复";
            feedbackTab.tooltip = waiting > 0 ? "修改进度与回复 · " + waiting + " 条等待处理" : "修改进度与真实回复";
            if (entries.Count == 0)
            {
                var empty = new VisualElement(); empty.AddToClassList("aw-feedback-card"); empty.AddToClassList("aw-empty-card");
                empty.Add(Heading("还没有请求"));
                foreach (string line in new[] { "1  在下方输入框写一句话，比如“把头发改成黑色”", "2  点“" + WorkbenchModels.SendLabel(WorkbenchModels.Active) + "”", "3  进度和回复会显示在这里，回复后在预览里试穿确认" })
                { var step = Wrapped(line); step.AddToClassList("aw-feedback-reply"); empty.Add(step); }
                feedbackPanel.Add(empty); return;
            }
            feedbackPanel.Add(Heading("我的请求"));
            foreach (var entry in entries.Take(showAllFeedback ? 30 : 5))
            {
                var card = new VisualElement(); card.AddToClassList("aw-feedback-card");
                var delivery = WorkbenchCodex.Delivery(BindingPath, WorkbenchData.Text(entry["id"]));
                string deliveryState = WorkbenchData.Text(delivery?["state"]), status = WorkbenchData.Text(entry["status"]);
                string routeType = (string)entry["model_route"]?["type"] ?? "";
                string stateText = ReceiptState(status, deliveryState);
                var state = new Label(stateText) { enableRichText = false }; state.AddToClassList("aw-feedback-state"); card.Add(state);
                var text = Wrapped(WorkbenchUiRules.Short(WorkbenchData.Text(entry["message"]), 110)); text.AddToClassList("aw-feedback-text"); card.Add(text);
                string reply = WorkbenchData.Text(entry["reply"]);
                if (!string.IsNullOrEmpty(reply)) { var r = Wrapped(WorkbenchModels.ReplyPrefix(entry["model_route"] as JObject) + WorkbenchUiRules.Short(reply, 135)); r.AddToClassList("aw-feedback-reply"); card.Add(r); }
                else
                {
                    string host = WorkbenchModels.RouteName(entry["model_route"] as JObject);
                    bool waitingInbox = WorkbenchModels.IsInboxHost(routeType) && status == "received";
                    var r = Wrapped(waitingInbox ? "已保存。请在 " + host + " 粘贴接手指令。"
                        : "等 " + host + " 更新状态，回复会显示在这里。");
                    r.AddToClassList("aw-muted"); card.Add(r);
                    if (waitingInbox)
                    {
                        string feedbackId = WorkbenchData.Text(entry["id"]);
                        card.Add(MakeButton("复制给 " + host, () => {
                            if (routeType == WorkbenchModels.AntigravityHost) CopyAntigravityInstruction(BindingPath, feedbackId);
                            else CopyDshInstruction(BindingPath);
                            Toast("接手指令已复制。");
                        }, "copy-" + routeType + "-" + feedbackId));
                    }
                }
                if (status == "waiting_user")
                {
                    card.Add(Wrapped("现在可以在 Unity 修改指定候选。改好后选中当前版本，再发送复查需求。"));
                    card.Add(MakeButton("准备复查需求", () => {
                        if (!string.IsNullOrWhiteSpace(message) || draft != null) { Toast("已有草稿。在下方补充本次手动修改后即可发送。"); input?.Focus(); return; }
                        message = "我已手动处理请求 " + (string)entry["id"] + "。请读取原记录，检查我当前选中的候选及受影响的动作和衣片，保留手动修改。";
                        input?.SetValueWithoutNotify(message); UpdateComposer(); QueueSave(); input?.Focus();
                    }, "resume-" + (string)entry["id"]));
                }
                var detail = new Foldout { text = "查看完整内容", value = false };
                detail.Add(Wrapped(WorkbenchData.Text(entry["message"])));
                if (!string.IsNullOrEmpty(reply)) detail.Add(Wrapped("回复：" + reply));
                detail.Add(Wrapped("对应画面：" + WorkbenchData.Identity(entry["candidate"] as JObject)));
                detail.Add(Wrapped("发给：" + WorkbenchModels.RouteName(entry["model_route"] as JObject) + " · " + stateText));
                if (entry["api_review"] is JObject review) detail.Add(Wrapped("本条依据 API 建议新建；父请求：" + WorkbenchData.Text(review["parent_feedback_id"], "未记录")));
                detail.Add(Wrapped("有回复不等于已经改好，请在预览里确认。"));
                if (entry["model_response"] is JObject) { detail.Add(Wrapped("API 仅答复 / 提出步骤；正式模型未由 API 修改。")); detail.Add(MakeButton("继续交给原改模流程…", () => ContinueApiRequest(BindingPath, entry), "continue-workflow-" + WorkbenchData.Text(entry["id"]))); }
                if (entry["image"] is JObject recorded) detail.Add(MakeButton("查看这条请求的原图", () => ShowRecordedImage(recorded), "request-image-" + WorkbenchData.Text(entry["id"])));
                bool retryable = (status == "received" || (status == "seen" && routeType == "api"))
                    && deliveryState != "accepted" && deliveryState != "sending"
                    && deliveryState != "waiting_dsh" && deliveryState != "waiting_antigravity";
                if (retryable)
                    card.Add(MakeButton(WorkbenchModels.RetryLabel(entry["model_route"] as JObject), () => RetryRequest(BindingPath, entry), "retry-" + WorkbenchData.Text(entry["id"])));
                // The reply gate attaches the Unity hand-in check, so problems show even when a reply omits them.
                if (entry["finish_check"] is JObject check)
                {
                    string checkState = WorkbenchData.Text(check["status"]);
                    var checkErrors = (check["errors"] as JArray ?? new JArray()).OfType<JObject>().ToList();
                    var checkWarnings = (check["warnings"] as JArray ?? new JArray()).OfType<JObject>().ToList();
                    var checkLine = Wrapped(checkState == "PASS" ? "静态结构检查：通过" + (checkWarnings.Count > 0 ? "，有 " + checkWarnings.Count + " 条提醒" : "")
                        : checkState == "FAIL" ? "静态结构检查：还有 " + checkErrors.Count + " 个问题，展开“查看完整内容”"
                        : "静态结构检查：未运行（" + WorkbenchUiRules.Short(WorkbenchData.Text(check["reason"]), 60) + "）");
                    checkLine.AddToClassList(checkState == "PASS" && checkWarnings.Count == 0 ? "aw-muted" : "aw-feedback-state"); card.Add(checkLine);
                    foreach (var issue in checkErrors) detail.Add(Wrapped("问题：" + WorkbenchData.Text(issue["detail"]) + "（" + WorkbenchData.Text(issue["path"]) + "）"));
                    foreach (var issue in checkWarnings) detail.Add(Wrapped("提醒：" + WorkbenchData.Text(issue["detail"]) + "（" + WorkbenchData.Text(issue["path"]) + "）"));
                }
                if (status == "addressed" && routeType != "api")
                {
                    if (!(entry["finish_check"] is JObject)) card.Add(Wrapped("静态结构检查：未记录"));
                    var observations = entry["observations"] as JObject;
                    string menu = ObservationLabel(observations?["menu"] as JObject, "菜单实测", detail);
                    string appearance = ObservationLabel(observations?["appearance"] as JObject, "外观复查", detail);
                    var summary = Wrapped("操作者记录 · " + menu + "　" + appearance);
                    summary.AddToClassList("aw-feedback-reply"); card.Add(summary);
                }
                card.Add(detail); feedbackPanel.Add(card);
            }
            if (entries.Count > 5) feedbackPanel.Add(MakeButton(showAllFeedback ? "只看最近 5 条" : "显示最近 30 条", () => { showAllFeedback = !showAllFeedback; RenderFeedback(); }, "toggle-feedback-history"));
        }
        static string ObservationLabel(JObject report, string label, Foldout detail)
        {
            string state = WorkbenchData.Text(report?["status"]);
            string note = WorkbenchData.Text(report?["note"]);
            if (string.IsNullOrWhiteSpace(note)) return label + "：未记录";
            string result;
            switch (state)
            {
                case "PASS": result = "通过"; break;
                case "FAIL": result = "发现问题"; break;
                case "NOT_RUN": result = "未测"; break;
                default: return label + "：未记录";
            }
            detail.Add(Wrapped(label + "（操作者记录）：" + result + " · " + note));
            return label + "：" + result;
        }

        // Delivery receipt and consumer status are separate facts and stay separate words.
        static string ReceiptState(string status, string deliveryState)
        {
            if (status == "received" && deliveryState == "waiting_dsh") return "已发出 · 等 DSH 读取";
            if (status == "received" && deliveryState == "waiting_antigravity") return "已保存 · 等 Antigravity 读取";
            if (status == "received" && deliveryState == "accepted") return "已发送 · 等待读取";
            if (status == "received" && deliveryState == "sending") return "正在发送";
            if (status == "received" && deliveryState == "failed") return "已保存 · 发送未完成";
            if (status == "received" && deliveryState == "unknown") return "已保存 · 发送回执未知";
            return WorkbenchUiRules.ReceiptLabel(status);
        }
        void CopyInstruction()
        {
            CopyInstructionFor(BindingPath);
            string host = WorkbenchModels.HostName(WorkbenchModels.Active);
            Toast("指令已复制。请粘贴到当前 " + host + " 会话并发送。");
        }
        void CopyInstructionFor(string binding)
        {
            if (WorkbenchModels.Active == WorkbenchModels.DshHost) { CopyDshInstruction(binding); return; }
            if (WorkbenchModels.Active == WorkbenchModels.AntigravityHost) { CopyAntigravityInstruction(binding); return; }
            string workflow = "现有改模工作流";
            EditorGUIUtility.systemCopyBuffer = "请读取并处理改模工作台中尚未回应的请求。继续使用" + workflow + "和已连接的 UnityMCP，只读取一次相关收件箱，按每条请求的原话处理（需要改角色时在候选副本上改）；不更改 AI 模型、账号或权限设置，也不扩大测试范围。体型适配以本次要求和 compatibility 决定为准；缺字段也可在聊天指定。遇到手动接管先读下方工程模板的“用户接管与复查”，回写 waiting_user 交还编辑权，等用户发起复查。回复 addressed 前在 Unity 运行 WorkbenchFinishCheck 收尾检查（模板见下面的收尾检查模板路径），没修好的项在回复里写明。\n工程：" + WorkbenchData.Project + "\n绑定路径：" + binding + "\n反馈目录：" + WorkbenchData.Inbox(binding) + "\nSkill：" + WorkbenchModels.CodexSkillPath + "\n收尾检查模板：" + WorkbenchFinishCheck.GuidePath + "\n在实际安装的 AvatarWorkbench/Tools/codex_feedback.py 执行 inbox --task <以上绑定路径>。实际读取后回写 seen，处理中回写 processing_feedback，有答复后回写 addressed；这些状态都不等于修复通过。执行宿主：当前 Codex。此条接手指令本身不授予上传权限，也不会自动唤醒任何会话。";
        }
        void CopyAntigravityInstruction(string binding, string feedbackId = null)
        {
            EditorGUIUtility.systemCopyBuffer = "使用 " + WorkbenchModels.AntigravitySkillName
                + " Skill 接手本工程的工作台请求。先调用 awb_workbench 的 workbench_status 和 awb_unity 的 list_unity_instances，匹配完整的工程路径。"
                + "用 context_select 绑定下面的任务，再读取 task_read 和 feedback_read。使用 workbench_status 返回的 consumer_session 回执和租用编辑权。"
                + "保留冻结候选与原图；经反馈读取验证后可用 feedback_image 看图。未测菜单或外观就分别记录未测。"
                + "按请求原话和体型决定处理。如需人工，回写 waiting_user 交接。修改后先跑收尾检查再回复。"
                + "在完成、交接或失败时释放自己的租约。本条指令只交接工作台请求。"
                + "\n工程：" + WorkbenchData.Project + "\n绑定：" + binding + "\nSkill：" + WorkbenchModels.AntigravitySkillPath
                + "\n收尾检查模板：" + WorkbenchFinishCheck.GuidePath
                + (string.IsNullOrEmpty(feedbackId) ? "" : "\n反馈 ID（只处理这条）：" + feedbackId);
        }
        void CopyDshInstruction(string binding)
        {
            EditorGUIUtility.systemCopyBuffer = "使用 DSH 包内的 assemble-vrchat-avatar Skill 处理本工程的 DSH 请求。先 workbench_status 和 list_unity_instances，使用 context_select 选择下方精确工程、绑定和 storage_root，再 task_read / feedback_read。只处理 model_route.type=dsh 且未回应的请求，遵守每条请求原话、候选和图片身份。读取冻结图用 feedback_image；不能实际看图就标记视觉 NOT_RUN。写入前取得 consumer_lease，实际读取后 ack seen，开始处理后 processing_feedback，回复后 addressed；这些都不表示模型验收通过。完成后释放租约。体型适配以本次要求和 compatibility 决定为准；缺字段也可在聊天指定。遇到手动接管先读下方工程模板的“用户接管与复查”，回写 waiting_user 交还编辑权，等用户发起复查。回复 addressed 前在 Unity 运行 WorkbenchFinishCheck 收尾检查（模板见下面的收尾检查模板路径），没修好的项在回复里写明。\n工程：" + WorkbenchData.Project + "\n绑定：" + binding + "\nstorage_root：" + WorkbenchData.DataRoot + "\nSkill：" + WorkbenchModels.DshSkillPath + "\n收尾检查模板：" + WorkbenchFinishCheck.GuidePath + "\n本条指令不授予上传权限。";
        }
        void ExportFeedback()
        {
            string path = EditorUtility.SaveFilePanel("导出本任务反馈（含原图路径）", Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "AvatarWorkbench_Feedback", "json");
            if (string.IsNullOrEmpty(path)) return;
            WorkbenchData.Write(path, new JObject { ["format"] = "avatar-feedback-export-v1", ["binding"] = BindingPath, ["feedback"] = new JArray(WorkbenchData.Feedback(BindingPath)) });
            Toast("已导出反馈记录；随文件共享时请附上对应原图，或使用接入文档的 ZIP 导出命令。");
        }
        void QueueSave() { saveJob?.Pause(); saveJob = rootVisualElement.schedule.Execute(SaveState).StartingIn(400); }
        void SaveState()
        {
            if (restoring) return;
            try
            {
                if (draft != null) { draft["rect"] = new JObject { ["x"] = annotation.x, ["y"] = annotation.y, ["w"] = annotation.width, ["h"] = annotation.height }; }
                var state = new JObject { ["task_path"] = taskPath, ["manifest_path"] = manifestPath, ["message"] = message, ["selected_id"] = selectedId,
                    ["panel_mode"] = activePanel, ["source_kind"] = sourceKind, ["follow_scene"] = followScene, ["target_global_id"] = target ? GlobalObjectId.GetGlobalObjectIdSlow(target).ToString() : "", ["target_asset_path"] = target ? AssetDatabase.GetAssetPath(target) : "",
                    ["local_resources"] = new JArray(localResources.Select(x => x.Json())), ["selected_resource_ids"] = requestedResourceIds == null ? null : new JArray(requestedResourceIds), ["draft"] = draft?.DeepClone(), ["before"] = beforeInfo?.DeepClone(),
                    ["booth"] = BoothState(), ["booth_references"] = new JArray(boothReferences.Select(x => x.DeepClone())),
                    ["fit_decision"] = fitDecision, ["fit_decision_for"] = fitDecisionFor };
                WorkbenchData.Write(WorkbenchData.WindowFile, state);
                if (string.IsNullOrEmpty(taskPath)) WorkbenchData.Write(WorkbenchData.SelectionBinding, new JObject { ["format"] = "avatar-workbench-selection-v1", ["project_path"] = WorkbenchData.Project, ["task_id"] = TaskId, ["target"] = target ? new JObject { ["name"] = target.name, ["global_id"] = GlobalObjectId.GetGlobalObjectIdSlow(target).ToString(), ["asset_path"] = AssetDatabase.GetAssetPath(target), ["preview_kind"] = sourceKind } : new JObject() });
            }
            catch (Exception e) { Toast("界面草稿未保存：" + e.Message); }
        }
        void RestoreState()
        {
            if (!File.Exists(WorkbenchData.WindowFile)) return;
            restoring = true;
            try
            {
                var state = WorkbenchData.Read(WorkbenchData.WindowFile); taskPath = WorkbenchData.Text(state["task_path"]); manifestPath = WorkbenchData.Text(state["manifest_path"]);
                activePanel = WorkbenchData.Text(state["panel_mode"], "preview"); if (!new[] { "preview", "materials", "feedback" }.Contains(activePanel)) activePanel = "preview";
                message = WorkbenchData.Text(state["message"]); selectedId = WorkbenchData.Text(state["selected_id"]); sourceKind = WorkbenchData.Text(state["source_kind"], "editing_state");
                // Older releases saved a prefab source without recording a deliberate mode.
                // Migrate those records to automatic scene following; preserve explicit choices.
                followScene = (bool?)state["follow_scene"] ?? true;
                if (GlobalObjectId.TryParse(WorkbenchData.Text(state["target_global_id"]), out var id)) target = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as GameObject;
                if (!target) target = AssetDatabase.LoadAssetAtPath<GameObject>(WorkbenchData.Text(state["target_asset_path"]));
                localResources.Clear(); foreach (var item in (state["local_resources"] as JArray ?? new JArray()).OfType<JObject>()) localResources.Add(new ResourceCard { id = WorkbenchData.Text(item["id"]), name = WorkbenchData.Text(item["name"]), path = WorkbenchData.Text(item["path"]), kind = WorkbenchData.Text(item["kind"]), state = WorkbenchData.Text(item["state"]), note = WorkbenchData.Text(item["note"]), thumbnail = WorkbenchData.Text(item["thumbnail"]), productReference = item["product_reference"] as JObject });
                requestedResourceIds = state["selected_resource_ids"] is JArray choices ? new HashSet<string>(choices.Values<string>()) : null;
                RestoreProductReferences(state["booth_references"] as JArray); RestoreBoothState(state["booth"] as JObject);
                draft = state["draft"] as JObject; beforeInfo = state["before"] as JObject;
                fitDecision = WorkbenchData.Text(state["fit_decision"], "from_request"); fitDecisionFor = WorkbenchData.Text(state["fit_decision_for"]);
                if (draft?["rect"] is JObject r) annotation = new Rect((float?)r["x"] ?? 0, (float?)r["y"] ?? 0, (float?)r["w"] ?? 0, (float?)r["h"] ?? 0);
            }
            catch (Exception e) { toast = "上次界面记录暂不可读：" + e.Message; }
            finally { restoring = false; }
        }
        void RestoreDraftTexture()
        {
            if (draft?["image"] is JObject image && !frozen)
            {
                string path = WorkbenchData.Text(image["path"]); if (WorkbenchData.FileHash(path) != WorkbenchData.Text(image["sha256"])) throw new IOException("草稿原图已变化。保留文字和身份，不替换原图。"); frozen = WorkbenchData.LoadImage(path);
            }
            if (beforeInfo != null && !before) { string path = WorkbenchData.Text(beforeInfo["path"]); if (File.Exists(path) && WorkbenchData.FileHash(path) == WorkbenchData.Text(beforeInfo["sha256"])) before = WorkbenchData.LoadImage(path); }
        }
    }
}
