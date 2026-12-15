using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    // Reflection-friendly public entry for UnityMCP; rendering and asset writes stay on the Unity thread.
    public static class AuthorApi
    {
        public static string Invoke(string json)
        {
            var request=JObject.Parse(json);string op=(string)request["op"];
            var p=AssetDatabase.LoadAssetAtPath<AuthorProject>((string)request["project"]??"");
            if(!p)throw new ArgumentException("未找到指定作者工程。");
            var t=p.targets.SingleOrDefault(x=>x.id==(string)request["target"]);if(t==null)throw new ArgumentException("目标标识不属于该项目。");
            BuildJob job=null;
            switch(op){
                case "status":return new JObject{["valid"]=AuthorService.Validate(p,t),["current"]=AuthorService.IsCurrent(p,t),
                    ["output"]=AssetDatabase.GetAssetPath(AuthorService.Output(p,t)),["waitingJob"]=t.waitingJob,["review"]=AuthorReview.Current(p,t)?.status??"NotRun"}.ToString();
                case "start":job=AuthorService.StartBuild(p,t);break;
                case "job":case "cancel":
                    var jobId=(string)request["job"];
                    if(op=="cancel"&&!string.IsNullOrEmpty(jobId)&&t.waitingJob==jobId)
                    {
                        job=AuthorService.StopWaitingForConversion(p,t,jobId);
                        break;
                    }
                    job=AuthorService.Job(jobId);
                    if(job==null||job.project!=p||job.target!=t)throw new ArgumentException("未找到此目标的作业，重载后请查看 status。");
                    if(op=="cancel")AuthorService.Cancel(job);
                    break;
                case "accept":job=AuthorService.AcceptManualOutput(p,t,(string)request["job"],AssetDatabase.LoadAssetAtPath<GameObject>((string)request["prefab"]));break;
                case "export":return new JObject{["package"]=AuthorExport.Export(p,t,(string)request["release"])}.ToString();
                case "preview":AuthorWindow.Open();EditorWindow.GetWindow<AuthorWindow>().OpenProjectPreview(p,t.id);return "Preview";
                default:throw new ArgumentException("未知操作："+op);
            }
            return new JObject{["job"]=job.id,["state"]=job.state.ToString(),["progress"]=job.progress,["issue"]=job.issue}.ToString();
        }
    }
}
