using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    public sealed class AuthorPreview : IDisposable
    {
        readonly WorkbenchPreview view=new WorkbenchPreview();
        Scene scene;
        GameObject avatar;
        Transform[] joints;
        Quaternion[] rest;
        string input,output;
        public string Pose {get;private set;}
        public static void Process(GameObject copy)
        {
            var scope=AuthorBridge.Find("nadena.dev.ndmf.OverrideTemporaryDirectoryScope");
            var platformType=AuthorBridge.Find("nadena.dev.ndmf.platform.INDMFPlatformProvider");
            var ambient=AuthorBridge.Find("nadena.dev.ndmf.platform.AmbientPlatform");
            var method=platformType==null?null:AuthorBridge.Find("nadena.dev.ndmf.AvatarProcessor")?.GetMethod("ProcessAvatar",new[]{typeof(GameObject),platformType});
            if(scope==null||method==null||ambient==null)throw new InvalidOperationException("预览需要提供构建结果的 NDMF。");
            using((IDisposable)Activator.CreateInstance(scope,new object[]{null})){
                var context=method.Invoke(null,new[]{(object)copy,ambient.GetProperty("CurrentPlatform").GetValue(null)});
                if(context==null||!(bool)context.GetType().GetProperty("Successful").GetValue(context))throw new InvalidOperationException("NDMF 处理失败，请打开 NDMF Console 查看衣装问题。");
            }
        }
        public void Open(AuthorProject p,AuthorTarget t)
        {
            Dispose();
            if(!AuthorService.IsCurrent(p,t))throw new InvalidOperationException("衣装已过期，请先生成当前版本。");
            try{
                scene=EditorSceneManager.NewPreviewScene();
                avatar=(GameObject)PrefabUtility.InstantiatePrefab(t.body,scene);
                PrefabUtility.UnpackPrefabInstance(avatar,PrefabUnpackMode.Completely,InteractionMode.AutomatedAction);
                var outfit=(GameObject)PrefabUtility.InstantiatePrefab(AuthorService.Output(p,t),avatar.transform);outfit.name="Outfit";
                PrefabUtility.UnpackPrefabInstance(outfit,PrefabUnpackMode.Completely,InteractionMode.AutomatedAction);
                Process(avatar);
                joints=avatar.GetComponentsInChildren<Transform>(true);rest=joints.Select(x=>x.localRotation).ToArray();
                var m=AuthorAssets.ReadManifest(p,t);input=m.input;output=m.output;SetPose("Neutral");
            }catch{Dispose();throw;}
        }
        public void SetPose(string pose)
        {
            if(!avatar)throw new InvalidOperationException("请先打开衣装预览。");
            for(int i=0;i<joints.Length;i++)if(joints[i])joints[i].localRotation=rest[i];
            var a=avatar.GetComponent<Animator>();
            if(pose!="Neutral"){
                if(!a||!a.isHuman)throw new InvalidOperationException("当前本体没有 Humanoid 动作映射。");
                if(pose=="Reach"||pose=="Raise"){
                    for(int i=0;i<2;i++){var upper=a.GetBoneTransform(i==0?HumanBodyBones.LeftUpperArm:HumanBodyBones.RightUpperArm);var elbow=a.GetBoneTransform(i==0?HumanBodyBones.LeftLowerArm:HumanBodyBones.RightLowerArm);
                        if(!upper||!elbow)throw new InvalidOperationException("缺少手臂骨骼。");
                        var dir=avatar.transform.TransformDirection(new Vector3(Mathf.Sign(avatar.transform.InverseTransformDirection(elbow.position-upper.position).x)*.36f,pose=="Raise"?.95f:-.1f,pose=="Raise"?.25f:1f));
                        upper.rotation=Quaternion.FromToRotation(elbow.position-upper.position,dir)*upper.rotation;}
                }else throw new ArgumentException("未知预览姿势。");
            }
            Pose=pose; view.Load(avatar);view.Yaw=18;
            if(!string.IsNullOrEmpty(view.Error))throw new InvalidOperationException(view.Error);
        }
        public Texture Render(Rect rect)=>view.Render(rect);
        public void Orbit(Vector2 delta)=>view.Orbit(delta);
        public void Zoom(float delta)=>view.Zoom(delta);
        public string Capture(string evidenceFolder,int width=800,int height=900)
        {
            Directory.CreateDirectory(evidenceFolder);view.Render(new Rect(0,0,width,height));var image=view.Capture();
            string path=Path.Combine(evidenceFolder,Pose+".png");
            try{File.WriteAllBytes(path,image.EncodeToPNG());}finally{Object.DestroyImmediate(image);}
            File.WriteAllText(Path.ChangeExtension(path,".json"),JsonUtility.ToJson(new VerificationRecord{input=input,output=output,layer="Unity NDMF Preview",useCase=Pose,status="NotRun",evidence=path},true));
            return path;
        }
        public void Dispose(){view.Dispose();if(scene.IsValid())EditorSceneManager.ClosePreviewScene(scene);scene=default;avatar=null;joints=null;rest=null;}
    }
}
