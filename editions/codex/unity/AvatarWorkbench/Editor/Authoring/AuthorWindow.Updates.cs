using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    public sealed partial class AuthorWindow
    {
        bool patchesOpen,exportOpen,dependencyOpen;
        string lastCapture="";
        string bindingPath="",field="",value="",release="1.0.0",loadedKey="";
        PatchKind kind;
        Material replacement;
        partial void ExtraControls(AuthorTarget t)
        {
            var baseline=AuthorService.Baseline(project,t);
            if(!baseline)return;
            foreach(var conflict in AuthorService.Conflicts(t).ToArray()){
                EditorGUILayout.HelpBox(conflict.patch.Key+"\n"+conflict.issue+"\n旧基线 "+conflict.patch.oldValue+"   源 "+(conflict.incoming??"定位失效")+"   作者 "+conflict.patch.authorValue,MessageType.Warning);
                if(conflict.CanRebind){
                    var proposed=conflict.proposedBinding;
                    string binding=proposed.kind==PatchKind.MaterialColor
                        ? "原材质 "+(string.IsNullOrEmpty(conflict.patch.sourceMaterialId)?"未记录":conflict.patch.sourceMaterialId)+" → "+proposed.sourceMaterialId+"\n属性 "+proposed.field+" / "+proposed.colorProperty
                        : "对象 "+conflict.patch.identity+" → "+proposed.identity;
                    EditorGUILayout.LabelField(binding+"\n当前源值 "+proposed.oldValue,EditorStyles.wordWrappedMiniLabel);
                    if(GUILayout.Button("确认当前绑定并保留作者值"))Act(()=>{
                        AuthorService.Rebind(project,t,conflict);
                        if(AuthorService.Conflicts(t).Count==0){job=AuthorService.StartBuild(project,t);openAfter=true;}
                    });
                }
                EditorGUILayout.BeginHorizontal();
                if(conflict.incoming!=null&&GUILayout.Button("保留作者值"))Act(()=>RebuildAfterConflict(t,conflict,true));
                if(GUILayout.Button("采用源值"))Act(()=>RebuildAfterConflict(t,conflict,false));
                if(GUILayout.Button("手动修正")){patchesOpen=true;bindingPath=conflict.patch.path;kind=conflict.patch.kind;field=conflict.patch.field;loadedKey="";Selection.activeObject=baseline;}
                EditorGUILayout.EndHorizontal();
            }
            patchesOpen=EditorGUILayout.Foldout(patchesOpen,"目标专属修正",true);
            if(patchesOpen){
                var nodes=baseline.GetComponentsInChildren<Transform>(true).Select(x=>AnimationUtility.CalculateTransformPath(x,baseline.transform)).Distinct().ToArray();
                var selected=EditorGUILayout.Popup("衣装对象",Math.Max(0,Array.IndexOf(nodes,bindingPath)),nodes.Select(x=>x.Length>0?x:"（衣装根）").ToArray());
                bindingPath=nodes[selected];
                kind=(PatchKind)EditorGUILayout.EnumPopup("修正类型",kind);
                if(kind==PatchKind.MaterialSlot||kind==PatchKind.MaterialColor||kind==PatchKind.BlendShape)field=EditorGUILayout.TextField(kind==PatchKind.BlendShape?"形态键名称":kind==PatchKind.MaterialColor?"槽号:颜色属性":"材质槽号",field);
                else field="";
                var key=t.id+"|"+bindingPath+"|"+kind+"|"+field;
                if(loadedKey!=key){loadedKey=key;replacement=null;try{value=AuthorPatches.BaselineValue(project,t,bindingPath,kind,field);var patch=t.patches.entries.FirstOrDefault(x=>x.path==bindingPath&&x.kind==kind&&x.field==field);if(patch!=null)value=patch.authorValue;}catch(Exception e){value="";message=e.GetBaseException().Message;}}
                if(kind==PatchKind.MaterialSlot)replacement=(Material)EditorGUILayout.ObjectField("替换材质",replacement,typeof(Material),false);
                else value=EditorGUILayout.TextField(kind==PatchKind.Rotation?"四元数 x,y,z,w":"作者值",value);
                if(GUILayout.Button("保存修正"))Act(()=>{AuthorPatches.Save(project,t,bindingPath,kind,field,kind==PatchKind.MaterialSlot?AuthorAssets.ObjectId(replacement):value);ClosePreview();message="修正已保存。重新生成后可预览和导出。";});
                foreach(var patch in t.patches.entries.ToArray()){
                    EditorGUILayout.BeginHorizontal();EditorGUILayout.LabelField(patch.Key+" = "+patch.authorValue,EditorStyles.wordWrappedMiniLabel);
                    if(GUILayout.Button("清除",GUILayout.Width(52)))Act(()=>{AuthorPatches.Clear(project,t,patch.Key);ClosePreview();loadedKey="";});
                    EditorGUILayout.EndHorizontal();
                }
            }
            exportOpen=EditorGUILayout.Foldout(exportOpen,"衣装包与安装说明",true);
            if(!exportOpen)return;
            release=EditorGUILayout.TextField("发行版本",release);
            dependencyOpen=EditorGUILayout.Foldout(dependencyOpen,"确认来源与外部依赖",true);
            if(dependencyOpen){
                using(var serialized=new SerializedObject(project)){
                    foreach(var k in new[]{"includedAssets","localTestAssets","externalAssets","externalPackages","distributionRightsConfirmed"})EditorGUILayout.PropertyField(serialized.FindProperty(k),true);
                    if(serialized.ApplyModifiedProperties())AuthorAssets.Save(project);
                }
                if(GUILayout.Button("列出本衣装依赖"))Act(()=>{var deps=AuthorExport.Dependencies(project,t);Debug.Log(string.Join("\n",deps));message=deps.Length+" 个依赖，完整路径见 Console。";});
                if(GUILayout.Button("将未分类衣装引用列为本地测试；包依赖列为预装"))Act(()=>{
                    foreach(var d in AuthorExport.Dependencies(project,t)){
                        if(d.StartsWith("Packages/",StringComparison.Ordinal)){var id=d.Split('/')[1];if(!project.externalPackages.Contains(id))project.externalPackages.Add(id);}
                        else if(!d.StartsWith(AuthorAssets.Root+"/",StringComparison.Ordinal)){var o=AssetDatabase.LoadMainAssetAtPath(d);if(o&&!project.includedAssets.Contains(o)&&!project.externalAssets.Contains(o)&&!project.localTestAssets.Contains(o))project.localTestAssets.Add(o);}
                    }AuthorAssets.Save(project);message="已列为本地测试；可发行资产请单独确认。";
                });
            }
            if(GUILayout.Button("导出独立衣装包"))Act(()=>{var path=AuthorExport.Export(project,t,release);message=path;EditorUtility.RevealInFinder(path);});
            if(preview!=null&&GUILayout.Button("保存当前姿势截图"))Act(()=>{lastCapture=preview.Capture(Path.GetFullPath("Artifacts/AuthorWorkbench/Evidence/"+AuthorAssets.Id()));message=lastCapture;});
            if(preview!=null&&!string.IsNullOrEmpty(lastCapture)){
                EditorGUILayout.BeginHorizontal();
                if(GUILayout.Button("此图复核通过"))Act(()=>message=AuthorReview.Record(project,t,lastCapture,true).status);
                if(GUILayout.Button("此图有问题"))Act(()=>message=AuthorReview.Record(project,t,lastCapture,false).status);
                EditorGUILayout.EndHorizontal();
            }
            var manifest=AuthorAssets.ReadManifest(project,t);
            if(manifest?.upgradeChanges!=null && manifest.upgradeChanges.Length>0)EditorGUILayout.HelpBox("升级结构变更："+string.Join("；",manifest.upgradeChanges.Take(5)),MessageType.Warning);
        }
        void RebuildAfterConflict(AuthorTarget t,PatchConflict c,bool keep)
        {
            AuthorService.Resolve(project,t,c,keep);if(AuthorService.Conflicts(t).Count==0){job=AuthorService.StartBuild(project,t);openAfter=true;}
        }
    }
}
