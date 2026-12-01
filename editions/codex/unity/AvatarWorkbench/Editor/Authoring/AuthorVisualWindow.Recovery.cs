using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    public sealed partial class AuthorVisualWindow
    {
        [Serializable] sealed class DraftRecord
        {
            public int version=1;
            public string revision;
            public PropertyPatch[] values;
        }

        sealed class RetainedAdjustmentReview
        {
            internal PropertyPatch value;
            internal string currentValue, description, colorProperty, issue;
            internal int materialSlot;
            internal Color? archivedColor, currentColor;
        }

        RetainedAdjustmentReview retainedReview;
        readonly List<DraftRecord> retainedDrafts=new List<DraftRecord>();
        bool recoveryPending,retainedOpen;
        double writeDraftAt;
        string protectedRevision,recoveryReadIssue,recoveryWriteIssue;

        internal static string DraftDirectory(AuthorProject p,AuthorTarget t) =>
            "UserSettings/AvatarWorkbenchAuthor/Drafts/"+
            AuthorAssets.Hash(AuthorAssets.SafeId(p.productId)+"/"+AuthorAssets.SafeId(t.id)).Substring(0,32);

        string DraftPath(string revision)=>DraftDirectory(project,draft.Target)+"/"+revision+".json";

        void LoadDraftRecovery()
        {
            recoveryPending=false;
            retainedDrafts.Clear();
            retainedReview=null;
            protectedRevision=recoveryReadIssue=recoveryWriteIssue=null;
            if(savedOnly)return;
            var directory=DraftDirectory(project,draft.Target);
            if(!Directory.Exists(directory))return;
            string[] paths;
            try{paths=Directory.GetFiles(directory,"*.json");}
            catch(Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                recoveryReadIssue="草稿目录暂时无法读取。 "+error.Message;
                return;
            }
            foreach(var path in paths.OrderBy(x=>x,StringComparer.Ordinal))
            {
                var revision=Path.GetFileNameWithoutExtension(path);
                try
                {
                    var saved=JsonUtility.FromJson<DraftRecord>(File.ReadAllText(path));
                    if(saved==null || saved.version!=1 || saved.revision!=revision || saved.values==null ||
                        saved.values.Length==0 || saved.values.Any(x=>x==null || x.authorValue==null ||
                            (x.kind!=PatchKind.Position && x.kind!=PatchKind.MaterialColor && x.kind!=PatchKind.MenuLabel)))
                        throw new InvalidDataException("草稿内容无法识别。");
                    if(revision==draft.Revision)
                    {
                        draft.RestoreDraft(saved.values);
                        notice="已恢复 "+draft.ChangeCount+" 项未保存的修正。";
                    }
                    else retainedDrafts.Add(saved);
                }
                catch(Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                    error is InvalidDataException || error is ArgumentException || error is InvalidOperationException)
                {
                    recoveryReadIssue="有草稿暂时无法恢复，原文件已保留。 "+error.Message;
                    if(revision==draft.Revision)protectedRevision=revision;
                }
            }
        }

        void ScheduleDraftRecovery()
        {
            recoveryPending=true;
            writeDraftAt=EditorApplication.timeSinceStartup+.35;
        }

        bool FlushDraftRecovery()
        {
            if(!recoveryPending||draft==null)return true;
            writeDraftAt=double.PositiveInfinity;
            var revision=draft.Revision;
            if(draft.ChangeCount==0)
            {
                if(!ForgetDraft(revision))return false;
            }
            else
            {
                if(protectedRevision==revision)
                {
                    recoveryWriteIssue="当前版本有无法读取的草稿。原文件已保留，可将当前调整保存为专属修正。";
                    Repaint();return false;
                }
                try
                {
                    var saved=new DraftRecord{revision=revision,values=draft.DraftValues()};
                    AuthorAssets.WriteAtomicText(DraftPath(revision),JsonUtility.ToJson(saved,true));
                }
                catch(Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    recoveryWriteIssue="草稿暂未写入。可重试保留草稿或保存为专属修正。 "+error.Message;
                    Repaint();return false;
                }
            }
            recoveryPending=false;recoveryWriteIssue=null;Repaint();
            return true;
        }

        bool ForgetDraft(string revision)
        {
            if(protectedRevision==revision)
            {
                recoveryWriteIssue="草稿文件暂时无法读取。请先检查原文件或权限。";
                return false;
            }
            try
            {
                var path=DraftPath(revision);
                if(File.Exists(path))File.Delete(path);
                recoveryWriteIssue=null;
                return true;
            }
            catch(Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                recoveryWriteIssue="草稿暂未清除。释放文件后可重试。 "+error.Message;
                return false;
            }
        }

        void DrawDraftRecovery()
        {
            if(savedOnly)return;
            if(!string.IsNullOrEmpty(recoveryReadIssue))EditorGUILayout.HelpBox(recoveryReadIssue,MessageType.Warning);
            if(!string.IsNullOrEmpty(recoveryWriteIssue))
            {
                EditorGUILayout.HelpBox(recoveryWriteIssue,MessageType.Warning);
                if(recoveryPending&&GUILayout.Button("重试保留草稿"))FlushDraftRecovery();
            }
            if(retainedDrafts.Count==0)return;
            retainedOpen=EditorGUILayout.Foldout(retainedOpen,"旧版本的草稿（"+retainedDrafts.Count+"）",true);
            if(!retainedOpen)return;
            EditorGUILayout.LabelField(draft.ReadOnly?"生成当前衣装后，可逐项核对旧草稿。":
                "逐项核对后加入当前草稿，再保存为专属修正。",EditorStyles.wordWrappedMiniLabel);
            foreach(var saved in retainedDrafts.ToArray())
            {
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                foreach(var value in saved.values)DrawRetainedAdjustment(value);
                if(GUILayout.Button("复制这份草稿值"))
                    EditorGUIUtility.systemCopyBuffer=string.Join("\n",saved.values.Select(DraftValue));
                if(GUILayout.Button("丢弃这份旧草稿")&&ForgetDraft(saved.revision))
                {
                    if(retainedReview!=null && saved.values.Contains(retainedReview.value))retainedReview=null;
                    retainedDrafts.Remove(saved);
                }
                EditorGUILayout.EndVertical();
            }
        }

        void DrawRetainedAdjustment(PropertyPatch value)
        {
            EditorGUILayout.LabelField(new GUIContent(DraftLabel(value)+" · "+Leaf(value.path),value.path),EditorStyles.wordWrappedLabel);
            var archivedColor=retainedReview?.value==value?retainedReview.archivedColor:null;
            DrawReviewedValue("旧草稿",value.authorValue,archivedColor);
            using(new EditorGUI.DisabledScope(draft.ReadOnly || saving!=null))
            {
                if(GUILayout.Button("定位并核对"))RunRetainedReview(value,()=>LocateRetainedAdjustment(value));
                var review=retainedReview;
                if(review?.value!=value)return;
                if(review.issue!=null)
                    EditorGUILayout.HelpBox(review.issue,MessageType.Warning);
                else
                {
                    EditorGUILayout.LabelField(review.description,EditorStyles.wordWrappedMiniLabel);
                    DrawReviewedValue("当前值",review.currentValue,review.currentColor);
                    if(GUILayout.Button("加入当前草稿"))RunRetainedReview(value,ApplyRetainedAdjustment);
                }
                if(GUILayout.Button("结束核对"))retainedReview=null;
            }
        }

        static void DrawReviewedValue(string label,string value,Color? swatch)
        {
            using(new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(label+"  "+value,EditorStyles.wordWrappedMiniLabel);
                if(swatch.HasValue)
                {
                    var rect=GUILayoutUtility.GetRect(28,14,GUILayout.Width(28),GUILayout.Height(14));
                    EditorGUI.DrawRect(rect,swatch.Value);
                }
            }
        }

        void RunRetainedReview(PropertyPatch value,Action action)
        {
            try{action();}
            catch(Exception error){retainedReview=new RetainedAdjustmentReview{value=value,issue=error.GetBaseException().Message};}
            Repaint();
        }

        internal void LocateRetainedAdjustment(PropertyPatch value)
        {
            retainedReview=null;
            if(!retainedDrafts.Any(saved=>saved.values.Contains(value)))
                throw new InvalidOperationException("请从旧版本的草稿选择一项。");
            if(saving!=null)throw new InvalidOperationException("当前衣装正在生成，完成后可核对。");
            draft.RequireCurrent();

            var path=value.path??"";
            var field=value.field??"";
            var node=draft.Node(path);
            var current=AuthorPatches.Read(node,value.kind,field);
            var review=new RetainedAdjustmentReview{value=value,currentValue=current,description="当前部件  "+Leaf(path)};
            query="";
            SelectPart(path);
            if(value.kind==PatchKind.MaterialColor)
            {
                var renderer=node.GetComponent<Renderer>();
                review.materialSlot=AuthorPatches.Slot(renderer,field);
                review.colorProperty=AuthorPatches.ColorField(field);
                ChooseColor(review.materialSlot,review.colorProperty);
                var material=renderer.sharedMaterials[review.materialSlot];
                var shader=material.shader;
                var channel=review.colorProperty=="_Color"||review.colorProperty=="_BaseColor"?"主颜色":
                    shader.GetPropertyDescription(shader.FindPropertyIndex(review.colorProperty));
                review.description="当前材质  "+slotNames[review.materialSlot]+" · "+channel;
                var rgba=AuthorPatches.Parse(value.authorValue,4);
                review.archivedColor=new Color(rgba[0],rgba[1],rgba[2],rgba[3]);
                review.currentColor=material.GetColor(review.colorProperty);
            }
            else if(value.kind==PatchKind.MenuLabel)
                canvas.FrameAll();
            retainedReview=review;
        }

        internal void ApplyRetainedAdjustment()
        {
            var review=retainedReview;
            if(review==null || review.issue!=null)
                throw new InvalidOperationException("请先定位并核对当前值。");
            if(saving!=null)throw new InvalidOperationException("当前衣装正在生成，完成后可核对。");
            draft.RequireCurrent();

            var value=review.value;
            var path=value.path??"";
            var field=value.field??"";
            bool colorSelectionChanged=value.kind==PatchKind.MaterialColor &&
                (slot!=review.materialSlot || colorProp!=review.colorProperty);
            if(partPath!=path || colorSelectionChanged || draft.Read(path,value.kind,field)!=review.currentValue)
                throw new InvalidOperationException("部件、颜色通道或当前值已变化，请重新定位并核对。");
            bool changed=draft.Set(path,value.kind,field,value.authorValue);
            if(changed)
            {
                ScheduleDraftRecovery();
                notice=draft.ChangeCount==0?"该值已保存在衣装中，可以撤销这次调整。":
                    "已采用旧草稿中的值，当前有 "+draft.ChangeCount+" 项待保存。";
            }
            else notice="当前值与旧草稿一致。";
            retainedReview=null;
            Repaint();
        }

        static string DraftLabel(PropertyPatch value)=>value.kind==PatchKind.Position?"局部位置":
            value.kind==PatchKind.MaterialColor?"衣片颜色":"菜单名称";

        static string DraftValue(PropertyPatch value) =>
            DraftLabel(value)+"  "+(string.IsNullOrEmpty(value.path)?"衣装根部":value.path)+"  "+value.field+"  "+value.authorValue;
    }
}
