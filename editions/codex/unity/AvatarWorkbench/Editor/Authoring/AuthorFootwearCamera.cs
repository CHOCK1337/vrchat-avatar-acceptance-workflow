using System;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    // The native SkinnedMeshRenderer must render the sampled bones directly:
    // MA's animated mesh cutter uses a non-finite bone scale to remove triangles.
    internal sealed class AuthorFootwearCamera : IDisposable
    {
        PreviewRenderUtility scene;
        Texture frame;
        Mesh contactArea;
        Material contactMaterial;
        Vector2 size;
        bool contrastBackdrop;
        public Vector3 Pivot;
        public float Yaw, Pitch, Distance;
        public bool Dirty;

        internal Vector3 Project(Vector3 point) => scene.camera.WorldToViewportPoint(point);
        internal Vector3 Unproject(Vector3 point) => scene.camera.ViewportToWorldPoint(point);
        internal Vector3 ViewOrigin => scene.camera.transform.position;

        internal Vector2Int PixelSize => frame ? new Vector2Int(frame.width,frame.height) : default;
        internal bool ReadyAt(Rect viewport) => scene != null && frame && !Dirty && size == viewport.size;
        internal bool ShowingContactArea => contactArea;

        internal void MarkContacts(Renderer renderer, (int Slot, int Triangle)[] faces)
        {
            if (contactArea) UnityEngine.Object.DestroyImmediate(contactArea);
            contactArea = null;
            Dirty = true;
            if (!renderer || faces.Length == 0) return;
            if (!contactMaterial)
            {
                var shader = Shader.Find("Unlit/Color");
                if (!shader) throw new InvalidOperationException("当前编辑器缺少预览标记使用的 Unlit/Color Shader。");
                contactMaterial = new Material(shader) { color = new Color(1f, .42f, .14f), hideFlags = HideFlags.HideAndDontSave };
            }
            contactArea = AuthorSurfaceIntersection.CaptureContactArea(renderer, faces);
        }

        internal void Open(GameObject processed)
        {
            scene = new PreviewRenderUtility();
            scene.AddSingleGO(processed);
            // A second draw in the same editor frame can follow a manual pose or BlendShape change.
            foreach (var skin in processed.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                skin.forceMatrixRecalculationPerRender = true;
            scene.camera.fieldOfView = 30;
            scene.camera.clearFlags = CameraClearFlags.SolidColor;
            scene.camera.backgroundColor = QualitySettings.activeColorSpace==ColorSpace.Linear
                ? new Color(.12f,.14f,.19f).linear : new Color(.12f,.14f,.19f);
            scene.camera.allowHDR = false;
            scene.lights[0].intensity = 1.15f;
            scene.lights[0].transform.rotation = Quaternion.Euler(35,-25,0);
            scene.lights[1].intensity = .6f;
            scene.lights[1].transform.rotation = Quaternion.Euler(345,150,0);
            scene.ambientColor = new Color(.65f,.65f,.65f);
            Dirty = true;
        }

        internal T WithContrastBackdrop<T>(Func<T> read)
        {
            contrastBackdrop = true;
            Dirty = true;
            try { return read(); }
            finally { contrastBackdrop = false; Dirty = true; }
        }

        internal Texture Render(Rect rect)
        {
            if (scene==null || rect.width<2 || rect.height<2) return null;
            if (!Dirty && rect.size==size) return frame;
            var orientation = Quaternion.Euler(Pitch,Yaw,0);
            var position = Pivot + orientation*Vector3.forward*Distance;
            scene.camera.transform.SetPositionAndRotation(position,Quaternion.LookRotation(Pivot-position,Vector3.up));
            scene.camera.nearClipPlane = Mathf.Max(.001f,Distance/1000);
            scene.camera.farClipPlane = Mathf.Max(10f,Distance*5);
            scene.BeginPreview(new Rect(0,0,rect.width,rect.height),GUIStyle.none);
            var previousClear = scene.camera.clearFlags;
            var previousColor = scene.camera.backgroundColor;
            try
            {
                if (contrastBackdrop)
                {
                    scene.camera.clearFlags = CameraClearFlags.Color;
                    var color = new Color(.64f, .7f, .78f);
                    scene.camera.backgroundColor = QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color;
                }
                if (contactArea) scene.DrawMesh(contactArea, Matrix4x4.identity, contactMaterial, 0);
                scene.Render(true);
            }
            finally
            {
                frame = scene.EndPreview();
                if (contrastBackdrop)
                {
                    scene.camera.clearFlags = previousClear;
                    scene.camera.backgroundColor = previousColor;
                }
            }
            size=rect.size; Dirty=false;
            return frame;
        }

        public void Dispose()
        {
            if (scene!=null) scene.Cleanup();
            if (contactArea) UnityEngine.Object.DestroyImmediate(contactArea);
            if (contactMaterial) UnityEngine.Object.DestroyImmediate(contactMaterial);
            contactArea = null; contactMaterial = null;
            scene=null; frame=null;
        }
    }
}
