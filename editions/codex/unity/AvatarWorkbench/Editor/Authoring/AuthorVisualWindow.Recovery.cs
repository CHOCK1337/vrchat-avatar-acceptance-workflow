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
            EditorGUILayout.LabelField("可查看或复制之前的调整，继续编辑当前版本。",EditorStyles.wordWrappedMiniLabel);
            foreach(var saved in retainedDrafts.ToArray())
            {
                var lines=saved.values.Select(DraftValue).ToArray();
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                foreach(var line in lines)EditorGUILayout.LabelField(line,EditorStyles.wordWrappedMiniLabel);
                if(GUILayout.Button("复制这份草稿值"))EditorGUIUtility.systemCopyBuffer=string.Join("\n",lines);
                if(GUILayout.Button("丢弃这份旧草稿")&&ForgetDraft(saved.revision))retainedDrafts.Remove(saved);
                EditorGUILayout.EndVertical();
            }
        }

        static string DraftValue(PropertyPatch value)
        {
            var label=value.kind==PatchKind.Position?"局部位置":
                value.kind==PatchKind.MaterialColor?"衣片颜色":"菜单名称";
            return label+"  "+(string.IsNullOrEmpty(value.path)?"衣装根部":value.path)+"  "+value.field+"  "+value.authorValue;
        }
    }
}
