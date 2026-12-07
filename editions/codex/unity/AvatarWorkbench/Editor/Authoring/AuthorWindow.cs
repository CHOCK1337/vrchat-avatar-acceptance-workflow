using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace AvatarWorkbench
{
    public sealed partial class WorkbenchWindow : IHasCustomMenu
    {
        public void AddItemsToMenu(GenericMenu menu){menu.AddItem(new GUIContent("作者工具"),false,Authoring.AuthorWindow.Open);}
    }
}
namespace AvatarWorkbench.Authoring
{
    public sealed partial class AuthorWindow : EditorWindow
    {
        [SerializeField] AuthorProject project;
        [SerializeField] string targetId;
        GameObject source,body,extra,manual;
        string product="",message="",manualWaitId;
        Vector2 scroll;int pose;
        AuthorPreview preview;BuildJob job;bool openAfter;
        readonly string[] poses={"Neutral","Reach","Raise"};
        [MenuItem("Tools/Avatar Workbench/作者工具")]
        public static void Open(){var w=GetWindow<AuthorWindow>("衣装作者工具");w.minSize=new Vector2(700,410);w.Show();}
        public void SelectProject(AuthorProject p){ClosePreview();job=null;launchOfficialFor=null;openAfter=false;manual=null;project=p;targetId=p&&p.targets.Count>0?p.targets[0].id:null;Repaint();}
        void OnEnable(){EditorApplication.update+=Watch;}
        void OnDisable(){EditorApplication.update-=Watch;ClosePreview();ClearReviewImage();}
        void ClosePreview(){preview?.Dispose();preview=null;lastCapture="";}
        BuildState? displayedState;
        void Watch()
        {
            OpenOfficialWhenReady();
            if(job==null || (displayedState==job.state && !openAfter))return;
            displayedState=job.state;Repaint();
            if(openAfter && job.progress==1){openAfter=false;if(job.Good)Act(()=>ShowPreview(job.target));}
        }
        [UnityEditor.Callbacks.OnOpenAsset]
        static bool OpenProjectAsset(int id,int line)
        {
            var selected=EditorUtility.InstanceIDToObject(id) as AuthorProject;
            if(!selected)return false;
            Open();GetWindow<AuthorWindow>().SelectProject(selected);return true;
        }
        public void OpenProjectPreview(AuthorProject selected,string id)
        {
            SelectProject(selected);targetId=id;
            var t=selected.targets.Single(x=>x.id==id);ShowPreview(t);Repaint();
        }
        void Act(Action a){try{a();}catch(Exception e){message=e.GetBaseException().Message;Debug.LogException(e);} Repaint();}
        void ShowPreview(AuthorTarget t){compareUpdate=false;ClosePreview();preview=new AuthorPreview();preview.Open(project,t);pose=0;}
        void OnGUI()
        {
            var selected=(AuthorProject)EditorGUILayout.ObjectField("作者项目",project,typeof(AuthorProject),false);
            if(selected!=project)SelectProject(selected);
            if(!project){
                product=EditorGUILayout.TextField("衣装名称",product);
                source=(GameObject)EditorGUILayout.ObjectField("原始衣装 Prefab",source,typeof(GameObject),false);
                body=(GameObject)EditorGUILayout.ObjectField("原生对应本体",body,typeof(GameObject),false);
                if(GUILayout.Button("建立衣装项目"))Act(()=>SelectProject(AuthorService.Create(product,source,body)));
                if(GUILayout.Button("用无 MochiFitter 方式适配")) AuthorGarmentFitWindow.OpenWithInputs(body,null,source);
                if(!string.IsNullOrEmpty(message))EditorGUILayout.HelpBox(message,MessageType.Info);return;
            }
            if (project.targets.Count == 0)
            {
                EditorGUILayout.HelpBox("项目缺少目标本体。选择本体即可继续。", MessageType.Warning);
                var first = (GameObject)EditorGUILayout.ObjectField("添加目标本体", null, typeof(GameObject), false);
                if (first) Act(() => targetId = AuthorService.AddTarget(project, first).id);
                if (!string.IsNullOrEmpty(message)) EditorGUILayout.HelpBox(message, MessageType.Info);
                return;
            }
            EditorGUILayout.BeginHorizontal();
            scroll=EditorGUILayout.BeginScrollView(scroll,GUILayout.Width(Mathf.Min(410,position.width*.49f)));
            EditorGUILayout.LabelField(project.productName,EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            var outfit=(GameObject)EditorGUILayout.ObjectField("源衣装",project.sourceOutfit,typeof(GameObject),false);
            var origin=(GameObject)EditorGUILayout.ObjectField("来源本体",project.sourceBody,typeof(GameObject),false);
            var toggle=EditorGUILayout.Toggle("生成衣装菜单开关",project.managedToggle);
            if(EditorGUI.EndChangeCheck()){project.sourceOutfit=outfit;project.sourceBody=origin;project.managedToggle=toggle;AuthorAssets.Save(project);ClosePreview();}
            var targets=project.targets;int idx=Math.Max(0,targets.FindIndex(x=>x.id==targetId));
            int next=EditorGUILayout.Popup("当前目标",idx,targets.Select(x=>x.body?x.body.name:"缺本体").ToArray());
            var t=targets[next];if(t.id!=targetId){targetId=t.id;ClosePreview();job=null;openAfter=false;manual=null;}
            extra=(GameObject)EditorGUILayout.ObjectField("增加本体",extra,typeof(GameObject),false);
            if(extra&&GUILayout.Button("加入目标列表"))Act(()=>{targetId=AuthorService.AddTarget(project,extra).id;extra=null;ClosePreview();});
            if (!t.body)
            {
                var restored = (GameObject)EditorGUILayout.ObjectField("重新关联目标本体", null, typeof(GameObject), false);
                if (restored) Act(() => { AuthorService.ReconnectBody(project,t,restored); ClosePreview(); });
            }
            string validation=AuthorService.Validate(project,t);
            DrawFitRoutes(t,validation);
            bool idle = (job == null || job.progress == 1) && string.IsNullOrEmpty(t.waitingJob);
            bool cross = t.body && t.body != project.sourceBody;
            if (cross && OfficialFitEntry() != null)
            {
                using (new EditorGUI.DisabledScope(!idle || !project.sourceBody || !project.sourceOutfit))
                    if (GUILayout.Button("准备官方转换并查看候选")) Act(() => StartOfficialFit(t));
            }
            using(new EditorGUI.DisabledScope(validation.Length>0 || !idle)){
                if(!cross&&GUILayout.Button("生成候选并查看更新"))Act(()=>PrepareUpdate(t));
                if(targets.Count>1&&GUILayout.Button("依次预览全部目标的更新"))Act(()=>{ClosePreview();foreach(var target in targets){var queued=AuthorUpdateReview.Prepare(project,target);if(target==t)job=queued;}openAfter=true;compareUpdate=true;});
            }
            DrawFastMaterialTrial(t,validation.Length==0);
            if(targets.Count>1)foreach(var target in targets){var last=AuthorService.LastFor(target);if(last!=null)EditorGUILayout.LabelField(target.body ? target.body.name : "缺本体",last.state.ToString());}
            if(job!=null){EditorGUILayout.LabelField(job.state+"  "+job.issue,EditorStyles.wordWrappedLabel);if(job.progress<1&&GUILayout.Button("取消生成"))AuthorService.Cancel(job);}
            if(AuthorService.RecoveryPending && GUILayout.Button("恢复上次有效衣装"))Act(AuthorService.Recover);
            DrawConversionWait(t,validation.Length==0);
            DrawUpdateReview(t);
            ExtraControls(t);
            if(!string.IsNullOrEmpty(message))EditorGUILayout.HelpBox(message,MessageType.Info);
            EditorGUILayout.EndScrollView();
            EditorGUILayout.BeginVertical();
            DrawReviewImagePane(t);
            var saved=AuthorService.Output(project,t);
            using(new EditorGUI.DisabledScope(!saved||!t.body))
            {
                if(GUILayout.Button("可视化编辑当前目标"))Act(()=>AuthorVisualWindow.Open(project,t.id));
                if(GUILayout.Button("打开已保存衣装预览"))Act(()=>OpenSavedOutfitPreview(t));
            }
            using(new EditorGUI.DisabledScope(!saved))
                if(GUILayout.Button("在 Project 中定位衣装"))Act(()=>LocateSavedOutfit(t));
            if(preview!=null&&!compareUpdate){
                var n=GUILayout.Toolbar(pose,new[]{"自然站姿","双臂前伸","举臂"});if(n!=pose)Act(()=>{preview.SetPose(poses[n]);pose=n;});
                var rect=GUILayoutUtility.GetRect(100,360,GUILayout.ExpandWidth(true),GUILayout.ExpandHeight(true));
                var ev=Event.current;
                if(ev.type==EventType.Repaint){var tex=preview.Render(rect);if(tex)GUI.DrawTexture(rect,tex,ScaleMode.ScaleToFit);}
                if(rect.Contains(ev.mousePosition)){if(ev.type==EventType.MouseDrag){preview.Orbit(ev.delta);ev.Use();Repaint();}else if(ev.type==EventType.ScrollWheel){preview.Zoom(ev.delta.y);ev.Use();Repaint();}}
            }
            EditorGUILayout.EndVertical();EditorGUILayout.EndHorizontal();
        }
        void DrawConversionWait(AuthorTarget target,bool valid)
        {
            if(string.IsNullOrEmpty(target.waitingJob))return;
            if(manualWaitId!=target.waitingJob){manualWaitId=target.waitingJob;manual=null;}
            AuthorUpdateReview.ObserveOfficial(project,target);
            EditorGUILayout.LabelField("等待官方转换    "+(project.sourceBody ? project.sourceBody.name : "缺本体")+" → "+(target.body ? target.body.name : "缺本体"),EditorStyles.boldLabel);
            EditorGUILayout.SelectableLabel("作业 "+target.waitingJob,EditorStyles.miniLabel,GUILayout.Height(17));
            if(valid)
            {
                EditorGUILayout.LabelField("在官方窗口选源衣装和已核对的两端配置，再接收本次转换输出。",EditorStyles.wordWrappedLabel);
                EditorGUILayout.SelectableLabel(AuthorAssets.AssetPath(project.sourceOutfit),EditorStyles.miniLabel,GUILayout.Height(17));
                EditorGUILayout.LabelField("转换路线",target.sourceProfileName+" → Template → "+target.targetProfileName);
                if(!string.IsNullOrWhiteSpace(target.conversionOptions))
                    EditorGUILayout.LabelField(target.conversionOptions,EditorStyles.wordWrappedMiniLabel);
            }
            using(new EditorGUI.DisabledScope(!valid||OfficialFitEntry()==null))
                if(GUILayout.Button("打开官方 MochiFitter"))Act(()=>OpenOfficialFit(target));
            using(new EditorGUI.DisabledScope(!valid))
            {
                manual=(GameObject)EditorGUILayout.ObjectField("本次转换结果",manual,typeof(GameObject),false);
                if(manual&&GUILayout.Button("接收选定结果并预览候选"))Act(()=>AcceptUpdate(target,manual));
            }
            if(GUILayout.Button("停止等待结果"))Act(()=>StopConversionWait(target));
            using(new EditorGUI.DisabledScope(!target.body||!project.sourceOutfit))
                if(GUILayout.Button("停止等待，转到手动适配"))Act(()=>OpenManualFit(target,true));
        }
        internal void StopConversionWait(AuthorTarget target)
        {
            job=AuthorService.StopWaitingForConversion(project,target,target.waitingJob);
            manual=null;manualWaitId=null;openAfter=false;message="";
        }
        internal void OpenSavedOutfitPreview(AuthorTarget target)
        {
            if(AuthorService.IsCurrent(project,target)){ShowPreview(target);return;}
            AuthorVisualWindow.OpenSaved(project,target.id);
            message="已打开上次衣装的只读预览。";
        }
        internal void LocateSavedOutfit(AuthorTarget target)
        {
            var outfit=AuthorService.Output(project,target);
            if(!outfit)throw new InvalidOperationException("此目标还没有保存的衣装。");
            Selection.activeObject=outfit;
            EditorGUIUtility.PingObject(outfit);
        }
        partial void ExtraControls(AuthorTarget t);
        void DrawProfiles(AuthorTarget t)
        {
            if(GUILayout.Button("按本体匹配转换配置"))Act(()=>{
                AuthorBridge.MatchProfiles(project,t);
                ClosePreview();
                message="已匹配 "+t.sourceProfileName+" → "+t.targetProfileName+" 的转换配置。";
            });
            EditorGUI.BeginChangeCheck();t.sourceProfileName=EditorGUILayout.TextField("来源 Profile 本体名",t.sourceProfileName);
            t.targetProfileName=EditorGUILayout.TextField("目标 Profile 本体名",t.targetProfileName);
            t.reverseProfile=(TextAsset)EditorGUILayout.ObjectField("来源反向 Profile",t.reverseProfile,typeof(TextAsset),false);
            t.forwardProfile=(TextAsset)EditorGUILayout.ObjectField("目标正向 Profile",t.forwardProfile,typeof(TextAsset),false);
            t.conversionOptions=EditorGUILayout.TextField("官方转换选项记录",t.conversionOptions);
            if(EditorGUI.EndChangeCheck()){AuthorAssets.Save(project);ClosePreview();}
        }
    }
}
