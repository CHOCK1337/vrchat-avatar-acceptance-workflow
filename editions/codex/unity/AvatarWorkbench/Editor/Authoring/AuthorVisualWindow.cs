using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    public sealed partial class AuthorVisualWindow : EditorWindow
    {
        [SerializeField] AuthorProject project;
        [SerializeField] string targetId,partPath="", colorProp="", query="";
        [SerializeField] int slot;
        [SerializeField] bool savedOnly;
        AuthorVisualSession draft;
        AuthorVisualCanvas canvas;
        BuildJob saving;
        bool needsOpen;
        string notice="";
        Vector2 scroll;
        string[] properties=Array.Empty<string>(), slotNames=Array.Empty<string>();
        internal bool HasDraft => draft!=null;
        public string PartPath=>partPath;
        public Rect PreviewRect=>canvas?.Rect??default;
        public Rect SaveButtonRect{get;private set;}
        public Rect ColorButtonRect{get;private set;}
        public Rect ColorFieldRect=>ColorButtonRect;
        public Vector2 HandleOrigin=>canvas.Origin;
        public Vector2 HandlePoint(int axis)=>canvas.HandlePoint(axis);
        public Vector3 PositionValue=>draft.Node(partPath).localPosition;
        public Color ColorValue=>draft.Node(partPath).GetComponent<Renderer>().sharedMaterials[slot].GetColor(colorProp);
        public string MenuValue=>draft.Read(AuthorBridge.MenuNode,PatchKind.MenuLabel,"");
        public int PendingCount=>draft?.ChangeCount??0;

        public static AuthorVisualWindow Open(AuthorProject project,string targetId) =>
            OpenWindow(project,targetId,false);

        internal static AuthorVisualWindow OpenSaved(AuthorProject project,string targetId) =>
            OpenWindow(project,targetId,true);

        static AuthorVisualWindow OpenWindow(AuthorProject project,string targetId,bool savedOnly)
        {
            var window=Resources.FindObjectsOfTypeAll<AuthorVisualWindow>()
                .FirstOrDefault(w=>w.project==project && w.targetId==targetId && w.savedOnly==savedOnly);
            bool created=!window;
            if(created)window=CreateInstance<AuthorVisualWindow>();
            try
            {
                if(window.draft==null || (window.saving==null && window.draft.ChangeCount==0))
                    window.OpenTarget(project,targetId,savedOnly);
                window.minSize=new Vector2(700,450);
                window.Show();
                window.Focus();
                return window;
            }
            catch
            {
                if(created)DestroyImmediate(window);
                throw;
            }
        }

        void OpenTarget(AuthorProject p,string id,bool inspectSaved)
        {
            FlushDraftRecovery();
            var selected=p.targets.Single(t=>t.id==id);
            var fresh=new AuthorVisualSession(p,selected,inspectSaved);
            draft?.Dispose();draft=fresh;project=p;targetId=id;savedOnly=inspectSaved;needsOpen=false;
            canvas=new AuthorVisualCanvas(draft);saving=null;
            titleContent=new GUIContent(selected.body.name+" · "+(savedOnly?"已保存衣装":"衣装修正"),p.productName);
            notice=savedOnly?"已保存衣装的只读预览。":
                draft.ReadOnly?"上次有效衣装。请回到作者工具处理当前更新，再继续编辑。":"";
            LoadDraftRecovery();
            SelectPart(draft.Parts.Contains(partPath)?partPath:draft.Parts[0]);
            Repaint();
        }
        void OnEnable(){needsOpen=true;EditorApplication.update+=Watch;}
        void OnDisable()
        {
            EditorApplication.update-=Watch;
            if(!FlushDraftRecovery())Debug.LogWarning(recoveryWriteIssue);
            draft?.Dispose();draft=null;canvas=null;
        }
        void Watch()
        {
            if(recoveryPending&&EditorApplication.timeSinceStartup>=writeDraftAt)FlushDraftRecovery();
            if(needsOpen&&project&&saving==null){
                needsOpen=false;Run(()=>OpenTarget(project,targetId,savedOnly));return;
            }
            if(saving==null||saving.progress<1)return;
            var finished=saving;saving=null;
            if(finished.Good)Run(()=>{OpenTarget(project,targetId,savedOnly);notice="已保存并生成本目标的衣装。";});
            else notice=finished.issue;
            Repaint();
        }
        void Run(Action action){try{action();}catch(Exception e){notice=e.GetBaseException().Message;}Repaint();}
        public void SelectPart(string path)
        {
            var node=draft.Node(path);partPath=path;
            var renderer=node.GetComponent<Renderer>();
            slotNames=renderer?renderer.sharedMaterials.Select((m,i)=>(i+1)+" · "+(m?m.name:"空材质")).ToArray():Array.Empty<string>();
            var current=draft.Target.patches.entries.FirstOrDefault(p=>p.path==path && p.kind==PatchKind.MaterialColor);
            slot=0; colorProp="";
            if(current!=null){var position=current.field.IndexOf(':');if(position>0&&int.TryParse(current.field.Substring(0,position),out int existing)){slot=Mathf.Clamp(existing,0,Mathf.Max(0,slotNames.Length-1));colorProp=current.field.Substring(position+1);}}
            SetSlot(slot);
        }
        void SetSlot(int index)
        {
            slot=index;var node=draft.Node(partPath);
            properties=slotNames.Length==0?Array.Empty<string>():AuthorVisualSession.ColorProperties(node.GetComponent<Renderer>().sharedMaterials[slot]).ToArray();
            if(!properties.Contains(colorProp))colorProp=properties.Contains("_Color")?"_Color":properties.Contains("_BaseColor")?"_BaseColor":properties.FirstOrDefault()??"";
            canvas.Select(node,slot);Repaint();
        }
        public void ChooseColor(int materialSlot,string property)
        {
            if(materialSlot<0||materialSlot>=slotNames.Length)throw new ArgumentOutOfRangeException(nameof(materialSlot));
            SetSlot(materialSlot);if(!properties.Contains(property))throw new ArgumentException("衣片缺少该颜色属性。");
            colorProp=property;Repaint();
        }
        public void SetPosition(Vector3 absoluteLocal)=>Move(absoluteLocal,true);
        void Move(Vector3 absoluteLocal,bool record)
        {
            if(draft.Set(partPath,PatchKind.Position,"",AuthorPatches.Numbers(absoluteLocal.x,absoluteLocal.y,absoluteLocal.z),record))ScheduleDraftRecovery();
            Repaint();
        }
        public void SetColor(Color color)
        {
            if(draft.Set(partPath,PatchKind.MaterialColor,slot+":"+colorProp,AuthorPatches.Numbers(color.r,color.g,color.b,color.a)))ScheduleDraftRecovery();Repaint();
        }
        public void SetMenuLabel(string value)
        {
            if(draft.Set(AuthorBridge.MenuNode,PatchKind.MenuLabel,"",value))ScheduleDraftRecovery();
            Repaint();
        }
        public void UndoDraft()
        {
            if(draft.Undo())ScheduleDraftRecovery();
            Repaint();
        }
        public void CancelDraft()
        {
            if(draft.ChangeCount==0)return;
            if(ForgetDraft(draft.Revision))
            {
                draft.Cancel();recoveryPending=false;notice="已取消草稿。";
            }
            Repaint();
        }
        public BuildJob SaveDraft()
        {
            saving=draft.Save();
            ScheduleDraftRecovery();
            FlushDraftRecovery();
            notice="正在生成已保存的修正。";Repaint();return saving;
        }
        public void FocusPart(){canvas.Focus();Repaint();}
        public string CapturePreview(string pngPath)=>canvas.Capture(pngPath);

        static string Leaf(string path)
        {
            if(string.IsNullOrEmpty(path))return "衣装根部";
            string leaf=path.Substring(path.LastIndexOf('/')+1);
            if(leaf=="Hand.L")return "左手 · "+leaf;
            if(leaf=="Hand.R")return "右手 · "+leaf;
            if(leaf==AuthorBridge.MenuNode)return "衣装菜单";
            return leaf;
        }
        void Parts()
        {
            EditorGUILayout.LabelField("衣装部件",EditorStyles.boldLabel);
            query=EditorGUILayout.TextField("查找部件",query);
            var list=draft.Parts.Where(p=>string.IsNullOrEmpty(query)||Leaf(p).IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0||p.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
            if(list.Length==0){EditorGUILayout.LabelField("没有匹配的部件");return;}
            int index=Array.IndexOf(list,partPath);
            var labels=list.Select(p=>new GUIContent((Leaf(p)+(p.Contains("/")?"    ·    "+p.Substring(0,p.LastIndexOf('/')).Replace('/','›'):"")).Replace('/','›'),p)).ToArray();
            int next=EditorGUILayout.Popup(new GUIContent("选择部件"),index,labels);
            if(next>=0&&next!=index)SelectPart(list[next]);
        }
        void Properties()
        {
            EditorGUILayout.LabelField(Leaf(partPath),EditorStyles.boldLabel);
            EditorGUILayout.LabelField(partPath,EditorStyles.wordWrappedMiniLabel);
            EditorGUI.BeginChangeCheck();
            var pos=EditorGUILayout.Vector3Field("局部位置",PositionValue);
            if(EditorGUI.EndChangeCheck())SetPosition(pos);
            if(slotNames.Length>0){
                var i=EditorGUILayout.Popup("衣片材质",slot,slotNames);
                if(i!=slot){colorProp="";SetSlot(i);}
                if(properties.Length>0) {
                    var shader=draft.Node(partPath).GetComponent<Renderer>().sharedMaterials[slot].shader;
                    var labels=properties.Select(p=>shader.GetPropertyDescription(shader.FindPropertyIndex(p))).ToArray();
                    int existing=Array.IndexOf(properties,colorProp);
                    var next=EditorGUILayout.Popup("颜色通道",existing,labels);
                    if(next>=0&&next!=existing)colorProp=properties[next];
                    EditorGUI.BeginChangeCheck();
                    var c=EditorGUILayout.ColorField(new GUIContent("衣片颜色"),ColorValue,true,true,
                        (shader.GetPropertyFlags(shader.FindPropertyIndex(colorProp))&UnityEngine.Rendering.ShaderPropertyFlags.HDR)!=0);
                    if(Event.current.type==EventType.Repaint)ColorButtonRect=GUILayoutUtility.GetLastRect();
                    if(EditorGUI.EndChangeCheck())SetColor(c);
                }
            }
            if(project.managedToggle && draft.Parts.Contains(AuthorBridge.MenuNode) && draft.Node(AuthorBridge.MenuNode).GetComponent(AuthorBridge.Ma("ModularAvatarMenuItem"))){
                EditorGUI.BeginChangeCheck();var name=EditorGUILayout.TextField("换装菜单名称",MenuValue);
                if(EditorGUI.EndChangeCheck())SetMenuLabel(name);
            }
        }
        void DrawDraftButtons()
        {
            EditorGUILayout.Space();
            EditorGUILayout.BeginHorizontal();
            using(new EditorGUI.DisabledScope(!draft.CanUndo)){if(GUILayout.Button("撤销上一步"))UndoDraft();}
            using(new EditorGUI.DisabledScope(draft.ChangeCount==0)){if(GUILayout.Button("取消草稿"))CancelDraft();}
            EditorGUILayout.EndHorizontal();
            using(new EditorGUI.DisabledScope(draft.ChangeCount==0)){
                if(GUILayout.Button("保存为 "+draft.Target.body.name+" 专属修正",GUILayout.Height(30)))Run(()=>SaveDraft());
                if(Event.current.type==EventType.Repaint)SaveButtonRect=GUILayoutUtility.GetLastRect();
            }
            if(draft.ChangeCount>0)EditorGUILayout.LabelField(draft.ChangeCount+" 项待保存",EditorStyles.miniLabel);
        }

        void OnGUI()
        {
            if(draft==null){EditorGUILayout.HelpBox(string.IsNullOrEmpty(notice)?"从作者工具打开一个已生成的目标。":notice,MessageType.Info);return;}
            if(!draft.ReadOnly&&Event.current.type==EventType.KeyDown&&(Event.current.control||Event.current.command)&&Event.current.keyCode==KeyCode.Z&&!EditorGUIUtility.editingTextField){
                UndoDraft();Event.current.Use();
            }
            EditorGUILayout.BeginHorizontal();
            scroll=EditorGUILayout.BeginScrollView(scroll,GUILayout.Width(Mathf.Min(320,position.width*.44f)));
            EditorGUILayout.LabelField(draft.Target.body.name,EditorStyles.boldLabel);
            using(new EditorGUI.DisabledScope(saving!=null)){
                Parts();EditorGUILayout.Space();
                using(new EditorGUI.DisabledScope(draft.ReadOnly))Properties();
                EditorGUILayout.Space();
                EditorGUILayout.BeginHorizontal();
                if(GUILayout.Button("聚焦部件"))FocusPart();
                if(GUILayout.Button("查看全身")){canvas.FrameAll();Repaint();}
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.LabelField(draft.ReadOnly?"右键旋转，滚轮缩放。":"拖动彩色轴调整位置。右键旋转，滚轮缩放。",EditorStyles.wordWrappedMiniLabel);
                if(!draft.ReadOnly)DrawDraftButtons();
            }
            if(!string.IsNullOrEmpty(notice))EditorGUILayout.HelpBox(notice,MessageType.Info);
            DrawDraftRecovery();
            EditorGUILayout.EndScrollView();
            var rect=GUILayoutUtility.GetRect(100,100,GUILayout.ExpandWidth(true),GUILayout.ExpandHeight(true));
            canvas.Draw(rect,Move,saving==null&&!draft.ReadOnly);
            if(Event.current.type==EventType.Used)Repaint();
            EditorGUILayout.EndHorizontal();
        }
    }
}
