using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    // MochiFitter 65 exposes its progress in its editor window. Reading it is optional.
    // Without both observed edges and the selected output's completion log we have no duration.
    internal static class AuthorUpdateConversionTiming
    {
        sealed class WindowSample
        {
            public bool busy, armed;
            public double start;
        }
        sealed class Watch
        {
            public AuthorProject project;
            public AuthorTarget target;
            public string id;
            public Dictionary<int,WindowSample> windows=new Dictionary<int,WindowSample>();
            public Dictionary<string,long> completed=new Dictionary<string,long>(StringComparer.Ordinal);
        }
        static readonly Dictionary<string,Watch> watching=new Dictionary<string,Watch>();
        static readonly BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        static FieldInfo processing,source,targetName,sourceName,log,status;
        static double nextSample;
        static bool initialized,available;
        static Type windowType;

        internal static void Observe(AuthorProject project,AuthorTarget target)
        {
            if(!project || target==null || string.IsNullOrEmpty(target.waitingJob) || watching.ContainsKey(target.waitingJob))return;
            if(!initialized)
            {
                initialized=true;windowType=AuthorBridge.FitterType;
                if(windowType!=null)
                {
                    processing=windowType.GetField("isProcessing",fields);source=windowType.GetField("targetPrefab",fields);
                    targetName=windowType.GetField("selectedTargetAvatarName",fields);sourceName=windowType.GetField("selectedSourceAvatarName",fields);
                    log=windowType.GetField("processingLog",fields);status=windowType.GetField("processingStatus",fields);
                    available=processing?.FieldType==typeof(bool) && source!=null && targetName!=null && sourceName!=null && log!=null && status!=null;
                }
            }
            if(!available)return;
            if(watching.Count==0)EditorApplication.update+=Poll;
            watching.Add(target.waitingJob,new Watch{project=project,target=target,id=target.waitingJob});
            Poll();
        }
        internal static long Take(string id,GameObject selected)
        {
            if(!watching.TryGetValue(id,out var item))return 0;
            Sample(item,Resources.FindObjectsOfTypeAll(windowType),EditorApplication.timeSinceStartup);
            watching.Remove(id);
            if(watching.Count==0)EditorApplication.update-=Poll;
            return item.completed.TryGetValue(AssetDatabase.GetAssetPath(selected),out var ms)?ms:0;
        }
        static void Poll()
        {
            var now=EditorApplication.timeSinceStartup;if(now<nextSample)return;nextSample=now+.25;
            var windows=Resources.FindObjectsOfTypeAll(windowType);
            foreach(var w in watching.Values.ToArray())
            {
                if(!w.project || w.target.waitingJob!=w.id){watching.Remove(w.id);continue;}
                Sample(w,windows,now);
            }
            if(watching.Count==0)EditorApplication.update-=Poll;
        }
        static void Sample(Watch watch,Object[] windows,double now)
        {
            foreach(var window in windows)
            {
                var id=window.GetInstanceID();
                var busy=(bool)processing.GetValue(window);
                if(!watch.windows.TryGetValue(id,out var last))
                {
                    watch.windows.Add(id,new WindowSample{busy=busy}); continue;
                }
                bool match=(source.GetValue(window) as GameObject)==watch.project.sourceOutfit &&
                    string.Equals(targetName.GetValue(window) as string,watch.target.targetProfileName,StringComparison.OrdinalIgnoreCase) &&
                    (sourceName.GetValue(window) as string??"").StartsWith(watch.target.sourceProfileName+" →",StringComparison.OrdinalIgnoreCase);
                if(busy&&!last.busy){last.armed=match;last.start=now;}
                if(last.armed&&!match)last.armed=false;
                if(!busy&&last.busy&&last.armed)
                {
                    last.armed=false;
                    if(!string.Equals(status.GetValue(window) as string,"Completed!",StringComparison.Ordinal)) {last.busy=busy;continue;}
                    foreach(var entry in (log.GetValue(window) as IEnumerable)??Array.Empty<string>())
                    {
                        var line=entry as string??"";
                        const string prefix="統合プレハブを作成しました: ";
                        if(!line.StartsWith(prefix,StringComparison.Ordinal))continue;
                        var path=line.Substring(prefix.Length).Trim().Replace('\\','/');
                        if(path.StartsWith("Assets/",StringComparison.Ordinal) && path.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase))
                            watch.completed[path]=(long)((now-last.start)*1000);
                    }
                }
                last.busy=busy;
            }
        }
    }
}
