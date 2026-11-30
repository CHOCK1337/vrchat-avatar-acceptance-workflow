using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal sealed class AuthorVisualCanvas
    {
        readonly AuthorVisualSession session;
        internal Rect Rect {get;private set;}
        Vector3 pivot;
        float distance=2f,yaw=18,pitch=5;
        Transform selected;
        Vector3[] boundaries=Array.Empty<Vector3>();
        Vector2 startMouse, dragDirection;
        Vector3 startLocalPosition;
        float localPerPixel;
        Bounds localGeometry;
        bool hasGeometry;
        int dragging=-1, dragControl;
        bool undoRecorded;
        internal AuthorVisualCanvas(AuthorVisualSession session)
        {
            this.session=session;
            FrameAll();
        }
        internal void FrameAll()
        {
            var visible=session.Outfit.GetComponentsInChildren<Renderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy).ToArray();
            Bounds box=visible.Length==0?new Bounds(session.Outfit.transform.position,Vector3.one):visible[0].bounds;
            foreach(var r in visible)box.Encapsulate(r.bounds);
            pivot=box.center; distance=Mathf.Max(.3f,box.size.magnitude*1.9f);
        }
        internal void Select(Transform node,int slot)
        {
            UpdateSelection(node,slot);
            if(node==session.Outfit.transform)FrameAll();else Focus();
            if(Rect.width>1&&Rect.height>1)UpdateCamera(Rect);
        }
        void UpdateSelection(Transform node,int slot)
        {
            selected=node; dragging=-1; hasGeometry=false;
            boundaries=Array.Empty<Vector3>();
            var r=node.GetComponent<Renderer>();
            Mesh baked=null;
            try {
                Mesh mesh=null;
                if(r is SkinnedMeshRenderer skin && skin.sharedMesh) {baked=new Mesh();skin.BakeMesh(baked);mesh=baked;}
                else if(node.TryGetComponent<MeshFilter>(out var filter))mesh=filter.sharedMesh;
                if(!mesh||slot<0||slot>=mesh.subMeshCount||!mesh.isReadable)return;
                var verts=mesh.vertices; var indices=mesh.GetIndices(slot);
                if(indices.Length==0)return;
                localGeometry=new Bounds(verts[indices[0]],Vector3.zero);
                foreach(int index in indices)localGeometry.Encapsulate(verts[index]);
                hasGeometry=true;
                int step=Mathf.Max(1,indices.Length/384);
                boundaries=Enumerable.Range(0,(indices.Length+step-1)/step).Select(i=>verts[indices[i*step]]).ToArray();
            } finally {if(baked)Object.DestroyImmediate(baked);}
        }
        internal void Focus()
        {
            if(!selected)return;
            var renderer=selected.GetComponent<Renderer>();
            pivot=HandleAnchor;
            if(hasGeometry){
                var s=localGeometry.size;
                float diagonal=Vector3.Scale(s,selected.lossyScale).magnitude;
                distance=Mathf.Max(.22f,diagonal*2.2f/Mathf.Min(1f,Mathf.Max(.35f,Rect.width/Mathf.Max(1f,Rect.height))));
            } else distance=renderer?Mathf.Max(.22f,renderer.bounds.size.magnitude*2.2f):.7f;
        }
        Vector3 HandleAnchor {
            get {
                if(hasGeometry)return selected.TransformPoint(localGeometry.center);
                var renderer=selected.GetComponent<Renderer>();
                return renderer?renderer.bounds.center:selected.position;
            }
        }
        internal void UpdateCamera(Rect rect)
        {
            Rect=rect;
            var camera=session.Preview.camera;
            camera.aspect=rect.width/Mathf.Max(1,rect.height);
            var rotation=Quaternion.Euler(pitch,yaw,0);
            camera.transform.position=pivot+rotation*Vector3.forward*distance;
            camera.transform.rotation=Quaternion.LookRotation(pivot-camera.transform.position,Vector3.up);
            camera.nearClipPlane=Mathf.Max(.0005f,distance/2000);camera.farClipPlane=Mathf.Max(40,distance*10);
        }
        Texture Render(Rect rect)
        {
            UpdateCamera(rect);
            session.Preview.BeginPreview(new Rect(0,0,rect.width,rect.height),GUIStyle.none);
            Texture tex;
            try {session.Preview.Render(true);}
            finally {tex=session.Preview.EndPreview();}
            return tex;
        }
        Vector2 Project(Vector3 point)
        {
            var uv=session.Preview.camera.WorldToViewportPoint(point);
            return new Vector2(Rect.x+uv.x*Rect.width,Rect.y+(1-uv.y)*Rect.height);
        }
        internal Vector2 Origin => Project(HandleAnchor);
        Vector3 WorldAxis(int axis)
        {
            var dir=axis==0?Vector3.right:axis==1?Vector3.up:Vector3.forward;
            return selected.parent?selected.parent.TransformVector(dir):dir;
        }
        float AxisLength => Mathf.Max(.002f,session.Preview.camera.WorldToViewportPoint(HandleAnchor).z*
                Mathf.Tan(15*Mathf.Deg2Rad)*2f/Mathf.Max(1,Rect.height)*76);
        Vector2 Tip(int axis) => Project(HandleAnchor+WorldAxis(axis).normalized*AxisLength);
        internal Vector2 HandlePoint(int axis) => Vector2.Lerp(Origin,Tip(axis),.72f);
        static float Cross(Vector2 a,Vector2 b,Vector2 c)=>(b.x-a.x)*(c.y-a.y)-(b.y-a.y)*(c.x-a.x);
        void Highlight()
        {
            if(boundaries.Length<3)return;
            var points=boundaries.Select(p=>Project(selected.TransformPoint(p))).OrderBy(v=>v.x).ThenBy(v=>v.y).ToArray();
            var hull=new Vector2[points.Length*2];int n=0;
            foreach(var p in points){while(n>=2&&Cross(hull[n-2],hull[n-1],p)<=0)n--;hull[n++]=p;}
            int edge=n+1;
            for(int i=points.Length-2;i>=0;i--){var p=points[i];while(n>=edge&&Cross(hull[n-2],hull[n-1],p)<=0)n--;hull[n++]=p;}
            if(n<3)return;
            Handles.color=new Color(.98f,.76f,.19f,.95f);
            Handles.DrawAAPolyLine(2,hull.Take(n).Select(p=>(Vector3)p).ToArray());
        }
        internal void Draw(Rect rect,Action<Vector3,bool> setPosition, bool editable)
        {
            if(rect.width<2||rect.height<2)return;
            UpdateCamera(rect);
            var ev=Event.current;
            int control=GUIUtility.GetControlID(FocusType.Passive);
            if(ev.type==EventType.Repaint)
            {
                GUI.DrawTexture(rect,Render(rect),ScaleMode.StretchToFill,false);
                if(selected) {
                    GUI.BeginClip(rect);
                    var original=Rect;Rect=new Rect(0,0,rect.width,rect.height);
                    var color=Handles.color;
                    try {
                        Highlight();
                        var origin=Origin;
                        Handles.color=Color.yellow;
                        Handles.DrawWireDisc(origin,Vector3.forward,7);
                        if(editable)for(int i=0;i<3;i++){
                            var tip=Tip(i);
                            if((tip-origin).sqrMagnitude<36)continue;
                            Handles.color=i==0?new Color(1,.33f,.31f):i==1?new Color(.39f,1,.44f):new Color(.35f,.7f,1);
                            var dir=(tip-origin).normalized;
                            var side=new Vector2(-dir.y,dir.x);
                            Handles.DrawAAPolyLine(3,(Vector3)origin,(Vector3)tip);
                            Handles.DrawAAConvexPolygon(tip,tip-dir*10+side*4,tip-dir*10-side*4);
                        }
                    } finally { Handles.color=color;Rect=original;GUI.EndClip(); }
                }
            }
            if(selected&&editable&&ev.type==EventType.MouseDown&&ev.button==0&&rect.Contains(ev.mousePosition)){
                var origin=Origin;
                var hit=Enumerable.Range(0,3).Where(i=>(Tip(i)-origin).magnitude>=6)
                    .Select(i=>new {axis=i,distance=HandleUtility.DistancePointLine(ev.mousePosition,Vector2.Lerp(origin,Tip(i),.18f),Tip(i))})
                    .Where(h=>h.distance<9).OrderBy(h=>h.distance).FirstOrDefault();
                if(hit!=null){
                    dragging=hit.axis; startMouse=ev.mousePosition;startLocalPosition=selected.localPosition;
                    Vector2 projected=Tip(dragging)-origin;
                    localPerPixel=AxisLength/(projected.magnitude*WorldAxis(dragging).magnitude);dragDirection=projected.normalized;undoRecorded=false;
                    dragControl=control;GUIUtility.hotControl=dragControl;ev.Use();
                }
            }
            if(dragging>=0&&GUIUtility.hotControl==dragControl){
                if(ev.type==EventType.MouseDrag){
                    var local=startLocalPosition;
                    local[dragging]+=Vector2.Dot(ev.mousePosition-startMouse,dragDirection)*localPerPixel;
                    bool changed=(local-selected.localPosition).sqrMagnitude>AuthorPatches.Tolerance*AuthorPatches.Tolerance;
                    setPosition(local,!undoRecorded);undoRecorded|=changed;ev.Use();
                }else if(ev.type==EventType.MouseUp){dragging=-1;GUIUtility.hotControl=0;ev.Use();}
            }
            if(rect.Contains(ev.mousePosition)){
                if(ev.type==EventType.MouseDrag&&(ev.button==1||ev.alt)){yaw-=ev.delta.x*.45f;pitch=Mathf.Clamp(pitch+ev.delta.y*.3f,-85,85);ev.Use();}
                else if(ev.type==EventType.ScrollWheel){distance=Mathf.Clamp(distance*Mathf.Exp(ev.delta.y*.06f),.03f,20f);ev.Use();}
            }
        }
        internal string Capture(string path)
        {
            var previous=Rect;
            var image=Render(new Rect(0,0,720,800)) as RenderTexture;
            if(!image)throw new InvalidOperationException("预览尚未生成。");
            var active=RenderTexture.active;var tex=new Texture2D(image.width,image.height,TextureFormat.RGB24,false);
            try {
                RenderTexture.active=image;tex.ReadPixels(new Rect(0,0,image.width,image.height),0,0);tex.Apply();
                var file=Path.GetFullPath(path);Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllBytes(file,tex.EncodeToPNG());return file;
            } finally {RenderTexture.active=active;Object.DestroyImmediate(tex);if(previous.width>0)UpdateCamera(previous);}
        }
    }
}
