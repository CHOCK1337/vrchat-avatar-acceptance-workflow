using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorSurfaceIntersectionWindow : EditorWindow
    {
        Renderer first, second;
        Renderer[] previewParts;
        string[] previewPaths;
        GameObject previewRoot;
        Action<AuthorSurfaceIntersection.Sample> focusPreview;
        int firstSlot = -1, secondSlot = -1, index;
        CancellationTokenSource cancel;
        Task<AuthorSurfaceIntersection.Result> pending;
        AuthorSurfaceIntersection.Result result;
        string message, capturedAt;
        PoseStamp leftPose, rightPose;
        double nextPoseCheck;
        bool poseChanged, focusFirst;

        // Ordinary matrices retain Unity's pose tolerance. Animated cut bones can contain
        // stable NaNs, which Unity's matrix equality otherwise reports as a change every tick.
        internal static bool SamePoseMatrix(Matrix4x4 a, Matrix4x4 b)
        {
            if (a == b) return true;
            for (int i = 0; i < 16; i++)
                if (!a[i].Equals(b[i])) return false;
            return true;
        }

        internal sealed class PoseStamp
        {
            readonly Renderer renderer;
            readonly Mesh mesh;
            readonly Matrix4x4 matrix;
            readonly Transform[] bones;
            readonly Matrix4x4[] boneMatrices;
            readonly float[] weights;
            readonly Transform rootBone;
            readonly Matrix4x4 rootMatrix;

            internal PoseStamp(Renderer renderer)
            {
                this.renderer = renderer;
                mesh = AuthorSurfaceIntersection.MeshOf(renderer);
                matrix = renderer.localToWorldMatrix;
                if (!(renderer is SkinnedMeshRenderer skin)) return;
                bones = skin.bones;
                boneMatrices = bones.Select(b => b ? b.localToWorldMatrix : default).ToArray();
                weights = Enumerable.Range(0, mesh.blendShapeCount).Select(skin.GetBlendShapeWeight).ToArray();
                rootBone = skin.rootBone;
                rootMatrix = rootBone ? rootBone.localToWorldMatrix : default;
            }

            internal bool Current()
            {
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy || renderer.forceRenderingOff ||
                    !mesh || AuthorSurfaceIntersection.MeshOf(renderer) != mesh || !SamePoseMatrix(renderer.localToWorldMatrix, matrix)) return false;
                if (!(renderer is SkinnedMeshRenderer skin)) return true;
                if (skin.rootBone != rootBone || (rootBone && !SamePoseMatrix(rootBone.localToWorldMatrix, rootMatrix)) ||
                    mesh.blendShapeCount != weights.Length) return false;
                var currentBones = skin.bones;
                if (bones.Length != currentBones.Length) return false;
                for (int i = 0; i < bones.Length; i++)
                    if (bones[i] != currentBones[i] || (bones[i] && !SamePoseMatrix(bones[i].localToWorldMatrix, boneMatrices[i]))) return false;
                for (int i = 0; i < weights.Length; i++)
                    if (weights[i] != skin.GetBlendShapeWeight(i)) return false;
                return true;
            }
        }

        [MenuItem("Tools/Avatar Workbench/作者/衣片穿插检查")]
        internal static void Open()
        {
            var window = GetWindow<AuthorSurfaceIntersectionWindow>("衣片穿插检查");
            if (window.previewParts != null) window.UseScene();
            var pair = Selection.gameObjects.Select(g => g.GetComponent<Renderer>())
                .Where(r => r && AuthorSurfaceIntersection.MeshOf(r) && !EditorUtility.IsPersistent(r)).ToArray();
            if (pair.Length == 2)
            {
                window.Clear();
                window.first = pair[0];
                window.second = pair[1];
                window.firstSlot = window.secondSlot = -1;
            }
        }

        internal static AuthorSurfaceIntersectionWindow OpenPreview(GameObject root, Renderer[] parts, Action<AuthorSurfaceIntersection.Sample> focus)
        {
            var window = GetWindow<AuthorSurfaceIntersectionWindow>("衣片穿插检查");
            window.Clear();
            window.fitColliderContext = null;
            window.ShapeLinks = null;
            window.FrameMotionSurface = null;
            window.ShowContactArea = null;
            window.previewRoot = root;
            window.previewParts = parts.Where(r => r && AuthorSurfaceIntersection.MeshOf(r)).ToArray();
            window.previewPaths = new string[window.previewParts.Length + 1];
            window.previewPaths[0] = "请选择部件";
            for (int i = 0; i < window.previewParts.Length; i++)
            {
                var r = window.previewParts[i];
                var path = AnimationUtility.CalculateTransformPath(r.transform, root.transform);
                window.previewPaths[i + 1] = string.IsNullOrEmpty(path) ? r.name : path;
            }
            window.focusPreview = focus;
            window.first = window.second = null;
            window.firstSlot = window.secondSlot = -1;
            window.Repaint();
            return window;
        }

        internal void ReleasePreview(GameObject root)
        {
            if (root && root == previewRoot) UseScene();
        }

        void UseScene()
        {
            Clear();
            fitColliderContext = null;
            previewParts = null; previewPaths = null; previewRoot = null; focusPreview = null;
            ShapeLinks = null;
            FrameMotionSurface = null;
            ShowContactArea = null;
            first = second = null; firstSlot = secondSlot = -1;
        }

        void OnEnable() { SceneView.duringSceneGui += DrawLine; }
        void OnDisable() { SceneView.duringSceneGui -= DrawLine; Clear(); }

        void Clear()
        {
            DisposeMotion();
            if (cancel != null) { cancel.Cancel(); cancel.Dispose(); cancel = null; }
            pending = null;
            focusPreview?.Invoke(null);
            leftPose = rightPose = null;
            result = null;
            message = null;
            poseChanged = focusFirst = false;
            index = 0;
            SceneView.RepaintAll();
        }

        void Pick(string label, ref Renderer renderer, ref int slot)
        {
            Renderer next;
            if (previewParts == null) next = (Renderer)EditorGUILayout.ObjectField(label, renderer, typeof(Renderer), true);
            else
            {
                int choice = EditorGUILayout.Popup(label, Array.IndexOf(previewParts, renderer) + 1, previewPaths);
                next = choice == 0 ? null : previewParts[choice - 1];
            }
            if (next != renderer) { renderer = next; slot = -1; }
            var mesh = AuthorSurfaceIntersection.MeshOf(renderer);
            if (!mesh) return;
            var materials = renderer.sharedMaterials;
            var names = new string[mesh.subMeshCount + 1];
            names[0] = "全部材质槽";
            for (int i = 0; i < mesh.subMeshCount; i++)
                names[i + 1] = i + " · " + (i < materials.Length && materials[i] ? materials[i].name : "未指定材质");
            slot = EditorGUILayout.Popup("材质槽", Mathf.Clamp(slot + 1, 0, names.Length - 1), names) - 1;
        }

        internal void Begin(Renderer a, int slotA, Renderer b, int slotB)
        {
            Clear();
            first = a; firstSlot = slotA;
            second = b; secondSlot = slotB;
            try
            {
                capturedAt = DateTime.Now.ToString("HH:mm:ss");
                cancel = new CancellationTokenSource();
                pending = AuthorSurfaceIntersection.CheckAsync(first, firstSlot, second, secondSlot, cancel.Token);
                leftPose = new PoseStamp(first);
                rightPose = new PoseStamp(second);
            }
            catch (Exception ex)
            {
                Clear();
                message = ex.Message;
            }
            Repaint();
        }

        internal void BeginFocused(Renderer garment, Renderer body)
        {
            Begin(garment, -1, body, -1);
            focusFirst = pending != null;
        }

        void Update()
        {
            if (motion != null) { UpdateMotion(); return; }
            if (pending != null && pending.IsCompleted)
            {
                var finished = pending;
                pending = null;
                cancel.Dispose(); cancel = null;
                if (finished.IsFaulted) message = finished.Exception.GetBaseException().Message;
                else if (!finished.IsCanceled)
                {
                    result = finished.Result;
                    if (focusFirst && result.Samples.Count != 0)
                    {
                        int best = Enumerable.Range(0, result.Samples.Count).OrderByDescending(i =>
                            (result.Samples[i].WorldEnd - result.Samples[i].WorldStart).sqrMagnitude).First();
                        FocusSample(best);
                    }
                }
                focusFirst = false;
                Repaint();
                SceneView.RepaintAll();
            }
            if (leftPose == null || poseChanged || EditorApplication.timeSinceStartup < nextPoseCheck) return;
            nextPoseCheck = EditorApplication.timeSinceStartup + .25;
            poseChanged = !leftPose.Current() || !rightPose.Current();
            if (poseChanged) { focusPreview?.Invoke(null); Repaint(); SceneView.RepaintAll(); }
        }

        void DrawLine(SceneView view)
        {
            if (focusPreview != null || result == null || result.Samples.Count == 0 || poseChanged || !first || !second ||
                !UnityEditor.SceneManagement.StageUtility.GetCurrentStageHandle().Contains(first.gameObject)) return;
            var sample = result.Samples[index];
            using (new Handles.DrawingScope(new Color(1f, .43f, .08f)))
            {
                var oldDepth = Handles.zTest;
                try
                {
                    Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
                    Handles.DrawAAPolyLine(4f, sample.WorldStart, sample.WorldEnd);
                    Handles.DrawWireDisc(sample.WorldPoint, view.camera.transform.forward, HandleUtility.GetHandleSize(sample.WorldPoint) * .035f);
                }
                finally { Handles.zTest = oldDepth; }
            }
        }

        internal bool TryMeasuredBounds(GameObject root, Renderer garment, Renderer body, out Bounds bounds)
        {
            bounds = default;
            if (previewRoot != root || first != garment || second != body || result == null || poseChanged ||
                firstSlot != -1 || secondSlot != -1 || !leftPose.Current() || !rightPose.Current()) return false;
            bounds = result.FirstWorldBounds;
            return bounds.size.sqrMagnitude > 0;
        }

        internal bool FocusSample(int sampleIndex)
        {
            if (result == null || sampleIndex < 0 || sampleIndex >= result.Samples.Count || poseChanged ||
                !leftPose.Current() || !rightPose.Current() || (motion != null && !motion.Current())) return false;
            index = sampleIndex;
            var sample = result.Samples[index];
            if (focusPreview != null)
            {
                if (!previewRoot) return false;
                focusPreview(sample);
            }
            else
            {
                var view = SceneView.lastActiveSceneView ?? GetWindow<SceneView>();
                view.Show();
                var size = Mathf.Max(.04f, (sample.WorldEnd - sample.WorldStart).magnitude * 2f);
                view.Frame(new Bounds(sample.WorldPoint, Vector3.one * size), false);
                view.Repaint();
            }
            return true;
        }

        internal string BoundsWarning()
        {
            if (result == null) return null;
            bool left = AuthorSkinnedBounds.OutsideRenderedBounds(first, result.FirstWorldBounds);
            bool right = result.OpposingFaces > 0 && AuthorSkinnedBounds.OutsideRenderedBounds(second, result.SecondWorldBounds);
            if (!left && !right) return null;
            string names = left && right && first != second ? first.name + "、" + second.name : (left ? first : second).name;
            return names + " 的取样面超出蒙皮包围盒，切近景或换角度时可能整片消失。在可编辑的衣装副本中，打开对应 Skinned Mesh Renderer 的组件菜单，选择 Avatar Workbench → 扩展包围盒以包含当前姿势。";
        }

        Vector2 scroll;
        void OnGUI()
        {
            using (var area = new EditorGUILayout.ScrollViewScope(scroll))
            {
                scroll = area.scrollPosition;
                DrawContents();
            }
        }

        void DrawContents()
        {
            if (previewParts != null)
            {
                EditorGUILayout.LabelField(previewRoot ? "取样对象 · 当前构建预览" : "原预览已关闭或重建。");
                if (GUILayout.Button("改选场景部件")) UseScene();
                if (previewParts != null && !previewRoot) return;
            }
            EditorGUI.BeginChangeCheck();
            Pick("第一层", ref first, ref firstSlot);
            Pick("第二层", ref second, ref secondSlot);
            if (EditorGUI.EndChangeCheck()) Clear();
            if (pending != null)
            {
                if (GUILayout.Button("取消此次检查")) { Clear(); message = "已取消，可继续修改。"; }
                else EditorGUILayout.LabelField("正在检查 " + capturedAt + " 的姿势…");
            }
            else if (motion == null) using (new EditorGUI.DisabledScope(!first || !second))
            {
                if (GUILayout.Button("检查当前姿势")) Begin(first, firstSlot, second, secondSlot);
            }
            if (pending == null) DrawMotion();
            if (!string.IsNullOrEmpty(message)) EditorGUILayout.HelpBox(message, MessageType.Info);
            if (poseChanged) EditorGUILayout.HelpBox("取样后部件或姿势已改变。重新检查可定位新姿势。", MessageType.Info);
            if (result == null)
            {
                if (pending == null && previewParts == null) EditorGUILayout.LabelField("从 Hierarchy 拖入两个网格部件，在需要的穿搭和姿势下取样。", EditorStyles.wordWrappedLabel);
                return;
            }
            string sampleLabel = motion == null ? capturedAt + " 的网格快照" :
                showingBeforeMotion ? "摆动前" : "动作第 " + (motion.Displayed + 1) + " 帧";
            EditorGUILayout.LabelField(sampleLabel + " · 相互穿过的三角面对 " + result.CrossingPairs, EditorStyles.boldLabel);
            EditorGUILayout.LabelField("按两个网格表面互相穿过计算，接触、共面、完全包在内部及材质透明度需结合穿搭画面查看。", EditorStyles.wordWrappedLabel);
            if (!poseChanged)
            {
                string escaped = BoundsWarning();
                if (escaped != null) EditorGUILayout.HelpBox(escaped, MessageType.Warning);
            }
            if (result.FirstExcluded + result.SecondExcluded != 0)
                EditorGUILayout.LabelField("跳过退化或隐藏后无有效坐标的三角面：" + result.FirstExcluded + " / " + result.SecondExcluded);
            if (result.Samples.Count == 0) return;
            if (result.RepresentativeRegionCount > 0)
                EditorGUILayout.LabelField("交线分布在 " + result.RepresentativeRegionCount + " 个空间区域，可定位 " +
                    result.Samples.Count + " 条。前 " + result.RepresentativeRegionCount + " 条是各区最长的交线。",
                    EditorStyles.wordWrappedLabel);
            EditorGUI.BeginChangeCheck();
            index = EditorGUILayout.IntSlider("交线样本", index + 1, 1, result.Samples.Count) - 1;
            if (EditorGUI.EndChangeCheck()) SceneView.RepaintAll();
            var sample = result.Samples[index];
            EditorGUILayout.LabelField("第一层槽 " + sample.FirstSlot + " / 三角面 " + sample.FirstTriangle +
                "    第二层槽 " + sample.SecondSlot + " / 三角面 " + sample.SecondTriangle);
            using (new EditorGUI.DisabledScope(poseChanged || !first || !second))
            {
                if (result.RepresentativeRegionCount > 0 && GUILayout.Button("定位下一个区域"))
                {
                    if (FocusSample(result.NextRegionIndex(index))) Repaint();
                }
                if (GUILayout.Button(focusPreview != null ? "在原预览定位交线" : "在 Scene 视图定位交线"))
                    FocusSample(index);
            }
        }
    }
}

