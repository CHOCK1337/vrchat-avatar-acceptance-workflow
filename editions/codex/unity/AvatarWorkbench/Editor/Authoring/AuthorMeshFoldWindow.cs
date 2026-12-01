using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal sealed class AuthorMeshFoldWindow : EditorWindow
    {
        private Object source, target;
        private Mesh checkedMesh, baked;
        private Component checkedComponent;
        private int checkedDirty;
        private AuthorMeshFold.Snapshot reference;
        private AuthorMeshFold.Face? marker;
        private List<Vector3> posedVertices;
        private readonly Vector3[] outline = new Vector3[4];
        private double markerUntil, nextGeometryCheck;
        private Vector2 scroll;
        internal AuthorMeshFold.Report Result { get; private set; }
        internal string Message { get; private set; }

        [MenuItem("Tools/Avatar Workbench/作者/衣片折面复核")]
        private static void Open()
        {
            var window = GetWindow<AuthorMeshFoldWindow>("衣片折面复核");
            if (Selection.objects.Length == 1) window.UseInput(Selection.activeObject);
        }

        [MenuItem("CONTEXT/SkinnedMeshRenderer/Avatar Workbench/检查衣片折面")]
        [MenuItem("CONTEXT/MeshFilter/Avatar Workbench/检查衣片折面")]
        private static void OpenForComponent(MenuCommand command)
        {
            GetWindow<AuthorMeshFoldWindow>("衣片折面复核").UseInput(command.context);
        }

        private void UseInput(Object input)
        {
            if (reference == null) source = input;
            if (input != target) ClearResult();
            target = input;
            Repaint();
        }

        private static Mesh Resolve(Object input, out Component component)
        {
            component = null;
            if (input is Mesh mesh && mesh) return mesh;
            if (input is GameObject go && go)
            {
                var skin = go.GetComponents<SkinnedMeshRenderer>();
                var filter = go.GetComponents<MeshFilter>();
                if (skin.Length + filter.Length != 1)
                    throw new InvalidOperationException("请选择包含单个衣片网格的节点，或从具体组件的菜单打开检查。");
                input = skin.Length == 1 ? (Component)skin[0] : filter[0];
            }
            if (input is MeshRenderer renderer && renderer) input = renderer.GetComponent<MeshFilter>();
            if (input is SkinnedMeshRenderer s && s && s.sharedMesh)
            {
                component = s;
                return s.sharedMesh;
            }
            if (input is MeshFilter f && f && f.sharedMesh)
            {
                component = f;
                return f.sharedMesh;
            }
            throw new InvalidOperationException("请指定一个 Mesh、带网格的组件或单个衣片节点。");
        }

        internal void CaptureReference(Object input)
        {
            ClearResult();
            reference = null;
            source = input;
            try
            {
                reference = AuthorMeshFold.Capture(Resolve(input, out _));
                target = input;
            }
            catch (Exception ex) when (IsInputError(ex)) { Message = ex.Message; }
            Repaint();
        }

        internal void CompareTarget(Object input)
        {
            ClearResult();
            target = input;
            try
            {
                var mesh = Resolve(input, out var component);
                Result = AuthorMeshFold.Compare(reference, mesh);
                checkedMesh = mesh;
                checkedComponent = component;
                checkedDirty = EditorUtility.GetDirtyCount(mesh);
            }
            catch (Exception ex) when (IsInputError(ex)) { Message = ex.Message; }
            Repaint();
        }

        private static bool IsInputError(Exception ex) =>
            ex is InvalidOperationException || ex is ArgumentException || ex is UnityException;

        private void ClearResult()
        {
            Result = null;
            Message = null;
            checkedMesh = null;
            checkedComponent = null;
            ClearMarker();
        }

        private void ClearMarker()
        {
            marker = null;
            if (baked) DestroyImmediate(baked);
            baked = null;
            posedVertices = null;
            SceneView.RepaintAll();
        }

        private void Invalidate(string reason)
        {
            ClearResult();
            Message = reason;
            Repaint();
        }

        private void OnEnable() { SceneView.duringSceneGui += DrawMarker; }
        private void OnDisable()
        {
            SceneView.duringSceneGui -= DrawMarker;
            ClearResult();
            reference = null;
        }

        private bool Current(bool compareGeometry, out Component component)
        {
            component = null;
            if (Result == null) return false;
            try
            {
                component = checkedComponent;
                var mesh = target as Mesh;
                if (component is SkinnedMeshRenderer skin && skin) mesh = skin.sharedMesh;
                if (component is MeshFilter filter && filter) mesh = filter.sharedMesh;
                if (target && mesh && mesh == checkedMesh && EditorUtility.GetDirtyCount(mesh) == checkedDirty &&
                    (!compareGeometry || AuthorMeshFold.SameGeometry(Result.Candidate, mesh)))
                    return true;
                Invalidate("修正后网格已改变。请重新检查后定位。");
            }
            catch (Exception ex) when (IsInputError(ex)) { Invalidate(ex.Message); }
            return false;
        }

        private void OnInspectorUpdate()
        {
            if (Result == null) return;
            var now = EditorApplication.timeSinceStartup;
            if (marker.HasValue && now >= markerUntil) ClearMarker();
            var verify = marker.HasValue && now >= nextGeometryCheck;
            if (verify) nextGeometryCheck = now + 1d;
            Current(verify, out _);
        }

        private static bool SceneInstance(Component component) =>
            component && !EditorUtility.IsPersistent(component) && StageUtility.GetCurrentStageHandle().Contains(component.gameObject);

        internal bool FocusFace(AuthorMeshFold.Face face)
        {
            if (!Current(true, out var component)) return false;
            if (!SceneInstance(component))
            {
                ClearMarker();
                Message = "需要在 Scene 定位时，请将场景或当前 Prefab 编辑视图中的衣片组件作为修正后网格，重新检查。";
                Repaint();
                return false;
            }
            var candidate = Result.Candidate;
            if ((uint)face.Submesh >= (uint)candidate.Indices.Length ||
                (uint)face.Triangle >= (uint)(candidate.Indices[face.Submesh].Length / 3)) return false;
            Message = null;
            marker = face;
            var now = EditorApplication.timeSinceStartup;
            markerUntil = now + 5d;
            nextGeometryCheck = now + 1d;
            if (!FillOutline(component, face, outline)) return false;
            var bounds = new Bounds(outline[0], Vector3.zero);
            bounds.Encapsulate(outline[1]);
            bounds.Encapsulate(outline[2]);
            var size = Mathf.Max(.02f, bounds.size.magnitude * 2f);
            var view = SceneView.lastActiveSceneView ?? GetWindow<SceneView>();
            view.Show();
            view.Frame(new Bounds(bounds.center, Vector3.one * size), false);
            SceneView.RepaintAll();
            return true;
        }

        internal bool FillOutline(Component component, AuthorMeshFold.Face face, Vector3[] corners)
        {
            var candidate = Result.Candidate;
            var indices = candidate.Indices[face.Submesh];
            IList<Vector3> vertices = candidate.Positions;
            if (component is SkinnedMeshRenderer skin)
            {
                if (!baked) baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                if (posedVertices == null) posedVertices = new List<Vector3>(vertices.Count);
                skin.BakeMesh(baked, true);
                baked.GetVertices(posedVertices);
                if (posedVertices.Count != candidate.Positions.Length)
                {
                    Invalidate("当下姿势的顶点数已改变，请重新检查该衣片。");
                    return false;
                }
                vertices = posedVertices;
            }
            for (var j = 0; j < 3; j++)
                corners[j] = component.transform.TransformPoint(vertices[indices[face.Triangle * 3 + j]]);
            corners[3] = corners[0];
            return true;
        }

        private void DrawMarker(SceneView view)
        {
            if (!marker.HasValue || Event.current.type != EventType.Repaint || !Current(false, out var component)) return;
            if (!SceneInstance(component)) { ClearMarker(); return; }
            var face = marker.Value;
            if (!FillOutline(component, face, outline)) return;
            var previous = Handles.zTest;
            using (new Handles.DrawingScope(new Color(1f, .5f, .1f)))
            {
                try
                {
                    Handles.zTest = CompareFunction.Always;
                    Handles.DrawAAPolyLine(4f, outline);
                    var center = (outline[0] + outline[1] + outline[2]) / 3f;
                    Handles.DrawWireDisc(center, view.rotation * Vector3.forward, HandleUtility.GetHandleSize(center) * .04f);
                    Handles.Label(center, $"子网格 {face.Submesh} · 面 {face.Triangle}");
                }
                finally { Handles.zTest = previous; }
            }
        }

        private void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.HelpBox("先记住修正前的衣片，再检查同一局部坐标系、顶点顺序一致的修正副本。比较静止网格的面面积与朝向。", MessageType.Info);
            using (new EditorGUI.DisabledScope(reference != null))
                source = EditorGUILayout.ObjectField("修正前网格或组件", source, typeof(Object), true);
            if (reference == null)
            {
                using (new EditorGUI.DisabledScope(!source))
                    if (GUILayout.Button("记住修正前网格")) CaptureReference(source);
            }
            else
            {
                EditorGUILayout.LabelField("已记住的网格", $"{reference.Name} · {reference.Positions.Length:N0} 个顶点");
                var next = EditorGUILayout.ObjectField("修正后网格或组件", target, typeof(Object), true);
                if (next != target) { ClearResult(); target = next; }
                using (new EditorGUI.DisabledScope(!target))
                    if (GUILayout.Button("检查修正后网格")) CompareTarget(target);
                if (Result != null) DrawResult();
                if (GUILayout.Button("清除记录，改选衣片"))
                {
                    ClearResult();
                    reference = null;
                    source = target = null;
                }
            }
            if (!string.IsNullOrEmpty(Message)) EditorGUILayout.HelpBox(Message, MessageType.Warning);
            EditorGUILayout.EndScrollView();
        }

        private void DrawResult()
        {
            var r = Result;
            EditorGUILayout.LabelField("三角面", $"{r.Triangles:N0}　（修正前已退化 {r.OriginalDegenerate:N0}）");
            EditorGUILayout.LabelField("新增塌陷（剩余面积 ≤ 0.01%）", r.Collapsed.ToString("N0"));
            EditorGUILayout.LabelField("朝向转过 90°（需复看）", r.Turned.ToString("N0"));
            if (r.Triangles == r.OriginalDegenerate)
                EditorGUILayout.HelpBox("修正前所有三角面面积均为零，缺少可比较的面。", MessageType.Warning);
            if (r.WorstCollapse.HasValue)
            {
                var f = r.WorstCollapse.Value;
                if (GUILayout.Button($"定位最小剩余面积 · 子网格 {f.Submesh} / 面 {f.Triangle} · {f.AreaRatio:P4}"))
                    FocusFace(f);
            }
            if (r.WorstTurn.HasValue)
            {
                var f = r.WorstTurn.Value;
                var angle = Math.Acos(f.Cosine) * 180d / Math.PI;
                if (GUILayout.Button($"定位最大转角 · 子网格 {f.Submesh} / 面 {f.Triangle} · {angle:F1}°"))
                    FocusFace(f);
            }
            if (r.Collapsed + r.Turned > 0)
                EditorGUILayout.HelpBox("转身或有意弯折也会改变面朝向。可直接在编辑器调整衣片并再次检查。", MessageType.Info);
        }
    }
}
