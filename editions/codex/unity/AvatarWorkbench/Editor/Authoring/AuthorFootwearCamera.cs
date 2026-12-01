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
        Vector2 size;
        public Vector3 Pivot;
        public float Yaw, Pitch, Distance;
        public bool Dirty;

        internal Vector3 Project(Vector3 point) => scene.camera.WorldToViewportPoint(point);

        internal Vector2Int PixelSize => frame ? new Vector2Int(frame.width,frame.height) : default;
        internal bool ReadyAt(Rect viewport) => scene != null && frame && !Dirty && size == viewport.size;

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
            try { scene.Render(true); }
            finally { frame=scene.EndPreview(); }
            size=rect.size; Dirty=false;
            return frame;
        }

        public void Dispose()
        {
            if (scene!=null) scene.Cleanup();
            scene=null; frame=null;
        }
    }
}
