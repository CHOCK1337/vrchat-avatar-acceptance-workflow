using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    public sealed partial class AuthorWindow
    {
        bool compareUpdate,showUpdateDetails;
        readonly int[] reviewPages=new int[3];
        AuthorUpdateReport shownReport;
        int reviewImageTab=1;
        string focusPath,primedTarget;
        Texture2D reviewImage;
        string reviewImageFile;
        long reviewImageStamp;
        AuthorTarget baselineNoticeTarget;
        AuthorBaselineRecordResult lastBaselineRecord;

        // Acceptance and GUI share these exact commands.
        internal void PrepareUpdate(AuthorTarget t)
        {
            baselineNoticeTarget=null;
            ClosePreview();
            job=AuthorUpdateReview.Prepare(project,t);
            openAfter=true; compareUpdate=true; reviewImageTab=1; focusPath=null;
        }

        internal void AcceptUpdate(AuthorTarget t,GameObject explicitOutput)
        {
            ClosePreview();
            job=AuthorUpdateReview.Accept(project,t,t.waitingJob,explicitOutput);
            manual=null;openAfter=false;compareUpdate=true;reviewImageTab=1;focusPath=null;
        }

        internal void CommitUpdate(AuthorTarget t)
        {
            ClosePreview();
            job=AuthorUpdateReview.Commit(project,t);
            openAfter=false;compareUpdate=true;
        }

        void DrawFastMaterialTrial(AuthorTarget t,bool valid)
        {
            if(!AuthorFastMaterialGuard.SupportsTarget(project,t))return;
            EditorGUILayout.LabelField("快速材质更新 · 试用",EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Glitch／Salt，仅支持已验证的阴影强度。首次使用先记录有效转换，快速更新提交后会自动记录下一次的基线。",EditorStyles.wordWrappedMiniLabel);
            using(new EditorGUI.DisabledScope(!valid || (job!=null && job.progress<1)))
            {
                if(GUILayout.Button("记录当前有效转换"))Act(()=>RecordMaterialBaseline(t));
                if(GUILayout.Button("快速材质更新 · 试用"))Act(()=>PrepareMaterialUpdate(t,true));
                if(GUILayout.Button("重新执行完整转换"))Act(()=>PrepareMaterialUpdate(t,false));
            }
            if(baselineNoticeTarget==t)
                EditorGUILayout.HelpBox(lastBaselineRecord.Message,
                    lastBaselineRecord.Status==AuthorBaselineRecordStatus.Recorded?MessageType.Info:MessageType.Warning);
        }

        internal AuthorBaselineRecordResult RecordMaterialBaseline(AuthorTarget t)
        {
            baselineNoticeTarget=null;
            lastBaselineRecord=AuthorUpdateReview.RecordFastMaterialBaseline(project,t);
            baselineNoticeTarget=t;
            message="";
            return lastBaselineRecord;
        }

        internal void PrepareMaterialUpdate(AuthorTarget t,bool quick)
        {
            baselineNoticeTarget=null;
            ClosePreview();
            job=quick?AuthorUpdateReview.PrepareFastMaterial(project,t):AuthorUpdateReview.PrepareFullConversion(project,t);
            openAfter=false;compareUpdate=true;reviewImageTab=1;focusPath=null;message="";
        }

        void PrepareAfterConflict(AuthorTarget t)
        {
            if(AuthorUpdateReview.Get(project,t)?.fastMaterial==true)PrepareMaterialUpdate(t,true);
            else PrepareUpdate(t);
        }

        void DrawUpdateReview(AuthorTarget t)
        {
            var savedOutfit = AuthorService.Output(project,t);
            using (new EditorGUI.DisabledScope(!t.body || !savedOutfit))
            {
                if (GUILayout.Button("构建后穿搭复核 · 已保存衣装"))
                    Act(() => AuthorFootwearReview.OpenFitting(t.body,savedOutfit,"已保存衣装 · "+t.body.name));
                if (GUILayout.Button("鞋尖复核 · 已保存衣装")) AuthorFootwearReview.OpenSaved(t.body,savedOutfit);
                if (GUILayout.Button("制作封闭靴遮挡变体")) AuthorFootCoverageWindow.Open(t.body,savedOutfit);
            }
            var key=project.productId+"/"+t.id;
            if(primedTarget!=key)
            {
                primedTarget=key;focusPath=null;ClearReviewImage();
                var selectedProject=project;
                EditorApplication.delayCall+=()=>{
                    if(!this||project!=selectedProject||targetId!=t.id||AuthorUpdateReview.Get(project,t)!=null)return;
                    if(job!=null&&job.progress<1)return;
                    if(AuthorService.IsCurrent(project,t))Act(()=>{job=AuthorUpdateReview.Prepare(project,t);});
                };
            }

            var report=AuthorUpdateReview.Get(project,t);
            if(report?.pending==true && !string.IsNullOrEmpty(report.candidateId))
            {
                if (GUILayout.Button("构建后穿搭复核 · 本次候选"))
                    Act(() => { job=AuthorFootwearReview.RequestFitCandidate(project,t,report); openAfter=false; compareUpdate=true; });
                if (GUILayout.Button("鞋尖复核 · 本次候选"))
                    Act(() => { job=AuthorFootwearReview.RequestCandidate(project,t,report); openAfter=false; compareUpdate=true; });
            }
            var conflicts=AuthorService.Conflicts(t);
            if(shownReport!=report){Array.Clear(reviewPages,0,reviewPages.Length);shownReport=report;}
            if(report==null&&conflicts.Count==0)return;
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(report!=null&&report.pending?"提交前核对":"更新记录",EditorStyles.boldLabel);
            if(report!=null)
            {
                if(!string.IsNullOrEmpty(report.notice))EditorGUILayout.HelpBox(report.notice,MessageType.Info);
                if(!string.IsNullOrEmpty(report.shapeSyncNotice))EditorGUILayout.HelpBox(report.shapeSyncNotice,MessageType.Warning);
                if(report.rows!=null)
                    foreach(var category in new[]{"需要你处理","接收源更新","保留作者修正"})
                    {
                        var rows=report.rows.Where(row=>row.category==category).ToArray();
                        if(rows.Length==0)continue;
                        EditorGUILayout.LabelField(category+"（"+rows.Length+"）",EditorStyles.boldLabel);
                        int group=category=="需要你处理"?0:category=="接收源更新"?1:2;
                        int lastPage=(rows.Length-1)/6;
                        int page=Mathf.Clamp(reviewPages[group],0,lastPage);
                        if(lastPage>0)
                        {
                            EditorGUILayout.BeginHorizontal();
                            using(new EditorGUI.DisabledScope(page==0))
                                if(GUILayout.Button("上一页"))page--;
                            GUILayout.Label((page+1)+" / "+(lastPage+1),EditorStyles.centeredGreyMiniLabel);
                            using(new EditorGUI.DisabledScope(page==lastPage))
                                if(GUILayout.Button("下一页"))page++;
                            EditorGUILayout.EndHorizontal();
                            reviewPages[group]=page;
                        }
                        foreach(var row in rows.Skip(page*6).Take(6))
                        {
                            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                            var name=string.IsNullOrEmpty(row.path)?"":row.path.Split('/').Last()+" · ";
                            EditorGUILayout.LabelField(name+FriendlyField(row.field),EditorStyles.wordWrappedLabel);
                            string before=ReadableValue(row.before),after=ReadableValue(row.after);
                            var values=row.before==row.after?after:before+" → "+after;
                            if(row.before!=row.after&&before==after)values+="（引用已改变）";
                            if(!string.IsNullOrEmpty(values))EditorGUILayout.LabelField(values,EditorStyles.wordWrappedLabel);
                            EditorGUILayout.LabelField(row.reason,EditorStyles.wordWrappedMiniLabel);
                            if(showUpdateDetails)
                            {
                                EditorGUILayout.LabelField(row.path+"  "+row.field,EditorStyles.wordWrappedMiniLabel);
                                if(before!=row.before||after!=row.after)EditorGUILayout.LabelField(row.before+" → "+row.after,EditorStyles.wordWrappedMiniLabel);
                                if(!string.IsNullOrEmpty(row.detail))EditorGUILayout.LabelField(row.detail,EditorStyles.wordWrappedMiniLabel);
                            }
                            if(report.pending&&category=="需要你处理"&&row.path!=null&&GUILayout.Button("定位相关部件"))focusPath=row.path;
                            EditorGUILayout.EndVertical();
                        }
                    }
            }
            if(report!=null && report.pending && !report.canCommit && conflicts.Count==0)
            {
                EditorGUILayout.HelpBox(report.menuBindingConflict?"定位开关后，在输入 Prefab 的 MA Object Toggle 中指定目标，保存并重新比较。也可以直接丢弃候选。":
                    report.fastMaterial?"核对映射提示后重新执行快速材质检查。":"重新比较可恢复本次的冲突处理按钮。",MessageType.Info);
                if(GUILayout.Button("重新比较以处理问题"))Act(()=>{
                    if(report.fastMaterial)PrepareMaterialUpdate(t,true);else PrepareUpdate(t);
                });
            }
            foreach(var conflict in conflicts.ToArray())DrawBindingDecision(t,conflict);
            if(focusPath!=null)DrawReviewLocations(t,focusPath);
            if(report==null)return;
            showUpdateDetails=EditorGUILayout.Foldout(showUpdateDetails,"身份详情与阶段用时",true);
            if(showUpdateDetails)
            {
                if(report.candidateMs>0)EditorGUILayout.LabelField("从请求到候选可核对  "+Duration(report.candidateMs),EditorStyles.wordWrappedMiniLabel);
                if(report.commitMs>0)EditorGUILayout.LabelField("从确认到提交完成  "+Duration(report.commitMs),EditorStyles.wordWrappedMiniLabel);
                if(report.baselineRecordMs>0)EditorGUILayout.LabelField("记录快速材质基线  "+Duration(report.baselineRecordMs),EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.LabelField("输入检查  "+Duration(report.checkMs)+"    修正重放  "+Duration(report.replayMs),EditorStyles.wordWrappedMiniLabel);
                if(report.officialRunMs>0)EditorGUILayout.LabelField("官方工具实际运行约 "+Duration(report.officialRunMs),EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.LabelField("等待官方结果（含人工选择）  "+Duration(report.officialWaitMs)+"    提交保存  "+Duration(report.saveMs),EditorStyles.wordWrappedMiniLabel);
            }
            if(!report.pending)return;
            EditorGUILayout.BeginHorizontal();
            using(new EditorGUI.DisabledScope(!report.canCommit||conflicts.Count!=0||(job!=null&&job.progress<1)))
                if(GUILayout.Button("确认提交候选"))Act(()=>CommitUpdate(t));
            if(GUILayout.Button("丢弃候选"))Act(()=>{
                AuthorUpdateReview.Discard(project,t);
                compareUpdate=false;focusPath=null;job=null;openAfter=false;
                ClearReviewImage();message="已丢弃候选，可以继续使用上次有效衣装。";
            });
            EditorGUILayout.EndHorizontal();
        }

        static readonly Regex AssetIdentity=new Regex(@"(?<![0-9a-fA-F])[0-9a-fA-F]{32}:-?[0-9]+");
        static string ReadableValue(string value)
        {
            if(string.IsNullOrEmpty(value)||value.IndexOf(':')<0)return value;
            return AssetIdentity.Replace(value,m=>{
                var path=AssetDatabase.GUIDToAssetPath(m.Value.Substring(0,32));
                return string.IsNullOrEmpty(path)?"已缺失的资产":Path.GetFileNameWithoutExtension(path);
            });
        }

        static string FriendlyField(string field)
        {
            if(string.IsNullOrEmpty(field))return "";
            int colon=field.IndexOf(':');
            if(colon<1||!int.TryParse(field.Substring(0,colon),out int slot))return field;
            string name=field.Substring(colon+1);
            switch(name)
            {
                case "_Color":case "_BaseColor":name="颜色";break;
                case "_ShadowStrength":name="阴影强度";break;
            }
            return "槽 "+slot+" · "+name;
        }

        static string Duration(long ms)=>ms<1000?ms+" ms":(ms/1000d).ToString("0.0")+" 秒";

        void DrawBindingDecision(AuthorTarget t,PatchConflict c)
        {
            var patch=c.patch;
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField((string.IsNullOrEmpty(patch.path)?"衣装根":patch.path.Split('/').Last())+" · "+FriendlyPatch(patch.kind),EditorStyles.boldLabel);
            EditorGUILayout.LabelField(c.issue,EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField("原值 "+patch.oldValue+"    作者值 "+patch.authorValue,EditorStyles.wordWrappedMiniLabel);
            if(GUILayout.Button("查看所在层级"))focusPath=patch.path;
            if(c.CanRebind)
            {
                var proposed=c.proposedBinding;
                EditorGUILayout.LabelField("候选部件 "+proposed.path+"    当前源值 "+proposed.oldValue,EditorStyles.wordWrappedLabel);
                if(proposed.kind==PatchKind.MaterialColor)
                    EditorGUILayout.LabelField("源材质 "+MaterialName(patch.sourceMaterialId)+" → "+MaterialName(proposed.sourceMaterialId)+"    "+proposed.field,EditorStyles.wordWrappedLabel);
                if(showUpdateDetails)EditorGUILayout.LabelField(patch.identity+" → "+proposed.identity+"\n"+proposed.colorProperty,EditorStyles.wordWrappedMiniLabel);
                if(patch.oldValue!=proposed.oldValue)
                    EditorGUILayout.HelpBox("当前源值也已改变。确认后以当前源值为基线，保留上面列出的作者值。",MessageType.Info);
                if(GUILayout.Button("确认当前绑定并保留作者值"))Act(()=>{
                    AuthorService.Rebind(project,t,c);
                    if(AuthorService.Conflicts(t).Count==0)PrepareAfterConflict(t);
                });
            }
            if(c.incoming!=null)
            {
                EditorGUILayout.LabelField("当前源值 "+c.incoming,EditorStyles.wordWrappedMiniLabel);
                if(GUILayout.Button("保留作者值"))Act(()=>RebuildAfterConflict(t,c,true));
            }
            if(GUILayout.Button("采用源值并移除此项修正"))Act(()=>RebuildAfterConflict(t,c,false));
            EditorGUILayout.EndVertical();
        }

        static string FriendlyPatch(PatchKind kind)
        {
            switch(kind){
                case PatchKind.Position:return "局部位置";
                case PatchKind.Rotation:return "局部旋转";
                case PatchKind.Scale:return "局部缩放";
                case PatchKind.MaterialColor:return "衣装颜色";
                case PatchKind.MaterialSlot:return "材质槽";
                case PatchKind.BlendShape:return "形态键";
                case PatchKind.MenuLabel:return "菜单名称";
                case PatchKind.MenuDefault:return "菜单默认值";
                default:return kind.ToString();
            }
        }

        static string MaterialName(string id)
        {
            if(string.IsNullOrEmpty(id))return "旧项目未记录";
            var material=AuthorAssets.Resolve(id) as Material;
            return material?material.name:"材质已缺失";
        }

        void DrawReviewLocations(AuthorTarget t,string path)
        {
            var root=path==AuthorBridge.MenuNode?AuthorService.Baseline(project,t):AuthorUpdateReview.CandidateSource(project,t);
            if(!root){EditorGUILayout.HelpBox("衣装引用已丢失，请先重新指定衣装。",MessageType.Warning);return;}
            var locations=AuthorReviewLocations.Find(root.transform,path,out var match);
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField(root.name+" / "+path,EditorStyles.wordWrappedLabel);
            if(match==ReviewLocationMatch.Ambiguous)
                EditorGUILayout.HelpBox("此层级有 "+locations.Length+" 个同名对象。选择下方对象可在 Prefab 层级中定位，解除重名后再预览更新。",MessageType.Warning);
            if(match==ReviewLocationMatch.NearestParent)
                EditorGUILayout.HelpBox("路径已缺失。下面是仍存在的最近父级，可从这里寻找移动后的衣片。",MessageType.Info);
            foreach(var part in locations)
            {
                string label=part.name+(match==ReviewLocationMatch.Ambiguous?"（同级第 "+(part.GetSiblingIndex()+1)+" 项）":"");
                if(GUILayout.Button("定位 "+label))Act(()=>AuthorReviewLocations.Focus(root,part));
            }
            if(GUILayout.Button("收起定位"))focusPath=null;
            EditorGUILayout.EndVertical();
        }

        void DrawReviewImagePane(AuthorTarget t)
        {
            var report=AuthorUpdateReview.Get(project,t);
            if(report==null)return;
            if(!compareUpdate)
            {
                if((!string.IsNullOrEmpty(report.previousImage)||!string.IsNullOrEmpty(report.candidateImage))
                    &&GUILayout.Button("查看固定机位对比"))compareUpdate=true;
                return;
            }
            EditorGUILayout.LabelField("固定机位衣装对比",EditorStyles.boldLabel);
            reviewImageTab=GUILayout.Toolbar(reviewImageTab,new[]{"上次有效成品","本次候选图"});
            string path=reviewImageTab==0?report.previousImage:report.candidateImage;
            if(string.IsNullOrEmpty(path)||!File.Exists(path))
            {
                EditorGUILayout.HelpBox(reviewImageTab==0?"这个版本没有保存旧图。下一次有效生成会记录固定机位截图。":"尚无本次截图。",MessageType.Info);
                return;
            }
            var rect=GUILayoutUtility.GetRect(100,Mathf.Max(130,position.height-200),GUILayout.ExpandWidth(true));
            if(Event.current.type!=EventType.Repaint)return;
            try{
                long stamp=File.GetLastWriteTimeUtc(path).Ticks;
                if(reviewImageFile!=path||reviewImageStamp!=stamp)
                {
                    ClearReviewImage();
                    reviewImageFile=path;reviewImageStamp=stamp;
                    reviewImage=new Texture2D(2,2,TextureFormat.RGBA32,false){hideFlags=HideFlags.HideAndDontSave};
                    if(!reviewImage.LoadImage(File.ReadAllBytes(path),true)){DestroyImmediate(reviewImage);reviewImage=null;}
                }
                if(reviewImage)GUI.DrawTexture(rect,reviewImage,ScaleMode.ScaleToFit);
                else GUI.Label(rect,"截图无法解码。");
            }catch(IOException ex){GUI.Label(rect,ex.Message);}
        }

        void ClearReviewImage()
        {
            if(reviewImage)DestroyImmediate(reviewImage);
            reviewImage=null;reviewImageFile=null;
        }
    }
}
