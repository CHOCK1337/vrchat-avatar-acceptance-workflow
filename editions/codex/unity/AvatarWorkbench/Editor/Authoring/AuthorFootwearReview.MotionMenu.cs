using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorFootwearReview
    {
        AuthorShapeLinks shapeLinks;

        void OpenSurfaceReview()
        {
            if (fittingGuide && mode != 0) { mode = 0; RefreshFrame(); }
            var check = AuthorSurfaceIntersectionWindow.OpenPreview(copy, parts, FocusIntersection);
            check.ShapeLinks = shapeLinks;
            check.FrameMotionSurface = FrameMotionSurface;
            check.ShowContactArea = PreviewContactArea;
            if (fittingGuide)
            {
                var cloth = System.Array.IndexOf(roles, 2);
                var layer = System.Array.IndexOf(roles, 1);
                if (cloth >= 0 && layer >= 0 && Shown(parts[cloth]) && Shown(parts[layer]))
                    check.BeginFocused(parts[cloth], parts[layer]);
            }
        }

        void PreviewContactArea(Renderer renderer, (int Slot, int Triangle)[] faces)
        {
            if (!copy) return;
            InvalidateComparison(true);
            preview.MarkContacts(renderer, faces);
            Repaint();
        }

        void FrameMotionSurface(Bounds bounds)
        {
            if (!copy) return;
            surfaceMarker = null;
            center = bounds.center;
            distance = Mathf.Max(.09f, bounds.size.magnitude * 2.5f);
            zoom = 1f;
            SetCamera();
            Repaint();
        }

        [MenuItem("Tools/Avatar Workbench/作者/动态穿插复核")]
        static void OpenMotionReview()
        {
            var window = GetWindow<AuthorFootwearReview>();
            var selected = Selection.activeGameObject;
            var type = AuthorBridge.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor");
            var descriptor = selected && type != null ? selected.GetComponentInParent(type, true) : null;
            if (descriptor && (EditorUtility.IsPersistent(descriptor) ||
                !EditorSceneManager.IsPreviewScene(descriptor.gameObject.scene)))
            {
                window.titleContent = new GUIContent("衣装构建预览");
                window.Open(descriptor.gameObject, null, "动态穿插复核 · " + descriptor.name);
                if (!window.copy) return;
            }
            else if (selected || !window.copy)
            {
                const string help = "请在 Hierarchy 或 Project 选中装好衣装的 Avatar，再打开动态穿插复核。";
                window.ShowNotification(new GUIContent(help));
                if (!window.copy) { window.error = help; window.Repaint(); }
                return;
            }
            var animator = window.copy.GetComponent<Animator>();
            if (animator && animator.isHuman)
            {
                var head = animator.GetBoneTransform(HumanBodyBones.Head);
                var foot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
                if (head && foot)
                {
                    var avatarBounds = new Bounds(foot.position, Vector3.zero);
                    avatarBounds.Encapsulate(head.position);
                    window.FrameMotionSurface(avatarBounds);
                }
            }
            window.OpenSurfaceReview();
        }
    }
}
