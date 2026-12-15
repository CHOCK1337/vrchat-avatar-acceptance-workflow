using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    // The editable hierarchy is the unprocessed garment copy. An NDMF pose is never a patch source.
    internal sealed class AuthorVisualSession : IDisposable
    {
        internal readonly AuthorProject Project;
        internal readonly AuthorTarget Target;
        internal readonly PreviewRenderUtility Preview;
        internal readonly GameObject Outfit, Body;
        readonly GameObject published;
        internal readonly string[] Parts;
        readonly Dictionary<string,PropertyPatch> edits = new Dictionary<string,PropertyPatch>();
        readonly Dictionary<string,string> originals=new Dictionary<string,string>();
        readonly Stack<PropertyPatch> undo = new Stack<PropertyPatch>();
        readonly Dictionary<Renderer,Dictionary<int,Material>> materials = new Dictionary<Renderer,Dictionary<int,Material>>();
        internal int ChangeCount => edits.Count;
        internal bool CanUndo => undo.Count > 0;
        internal readonly bool ReadOnly;
        internal readonly string Revision;
        internal PropertyPatch[] DraftValues()=>edits.Values.ToArray();

        internal AuthorVisualSession(AuthorProject project, AuthorTarget target, bool savedOnly = false)
        {
            Project=project; Target=target;
            published=AuthorService.Output(project,target);
            if (!published || !target.body) throw new InvalidOperationException("请先生成当前目标，再打开可视化修正。");
            ReadOnly=savedOnly || !AuthorService.IsCurrent(project,target);
            Revision=ReadOnly?null:RevisionOf(AuthorAssets.ReadManifest(project,target));
            if(!ReadOnly&&Revision==null)throw new InvalidOperationException("生成记录已更新。请重新打开可视化修正。");
            Preview=new PreviewRenderUtility();
            try {
                var root=EditorUtility.CreateGameObjectWithHideFlags("衣装修正工作副本",HideFlags.HideAndDontSave);
                Preview.AddSingleGO(root);
                Body=(GameObject)PrefabUtility.InstantiatePrefab(target.body,root.transform);
                Outfit=(GameObject)PrefabUtility.InstantiatePrefab(published,Body.transform);
                PrefabUtility.UnpackPrefabInstance(Body,PrefabUnpackMode.Completely,InteractionMode.AutomatedAction);
                if (PrefabUtility.IsAnyPrefabInstanceRoot(Outfit))
                    PrefabUtility.UnpackPrefabInstance(Outfit,PrefabUnpackMode.Completely,InteractionMode.AutomatedAction);
                foreach (var anim in Body.GetComponentsInChildren<Animator>(true)) anim.enabled=false;
                foreach (var skin in Outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true)) skin.updateWhenOffscreen=true;
                var paths=new List<string>();
                foreach(var node in Outfit.GetComponentsInChildren<Transform>(true)) {
                    var path=AnimationUtility.CalculateTransformPath(node,Outfit.transform);
                    try {if (AuthorPatches.Find(Outfit.transform,path)==node) paths.Add(path);}
                    catch (InvalidOperationException) { /* A repeated sibling name cannot identify a patch. */ }
                }
                Parts=paths.ToArray();
                Preview.camera.clearFlags=CameraClearFlags.SolidColor;
                Preview.camera.backgroundColor=new Color(.10f,.12f,.15f);
                Preview.camera.fieldOfView=30; Preview.camera.allowHDR=false;
                Preview.lights[0].intensity=1.1f; Preview.lights[0].transform.rotation=Quaternion.Euler(35,-25,0);
                Preview.lights[1].intensity=.65f; Preview.lights[1].transform.rotation=Quaternion.Euler(320,155,0);
                Preview.ambientColor=new Color(.65f,.65f,.65f);
            } catch { Dispose(); throw; }
        }

        internal Transform Node(string path) => AuthorPatches.Find(Outfit.transform,path);
        internal string Read(string path,PatchKind kind,string field) => AuthorPatches.Read(Node(path),kind,field);
        internal static IEnumerable<string> ColorProperties(Material material)
        {
            if (!material || !material.shader) yield break;
            var shader=material.shader;
            for(int i=0;i<shader.GetPropertyCount();i++)
                if(shader.GetPropertyType(i)==ShaderPropertyType.Color && (shader.GetPropertyFlags(i)&ShaderPropertyFlags.HideInInspector)==0)
                    yield return shader.GetPropertyName(i);
        }
        internal bool Set(string path,PatchKind kind,string field,string value,bool record=true)
        {
            if(ReadOnly) throw new InvalidOperationException("正在查看上次有效衣装。提交当前更新后可继续编辑。");
            var node=Node(path);
            string before=AuthorPatches.Read(node,kind,field);
            if(AuthorPatches.Same(kind,before,value))return false;
            var edit=new PropertyPatch{path=path,kind=kind,field=field,authorValue=value};
            if(!originals.TryGetValue(edit.Key,out string original)) originals[edit.Key]=original=before;
            if(kind==PatchKind.MaterialColor) {
                int split=field.IndexOf(':'); int slot=int.Parse(field.Substring(0,split));
                var renderer=node.GetComponent<Renderer>(); var slots=renderer.sharedMaterials;
                if(!materials.TryGetValue(renderer,out var owned)) materials[renderer]=owned=new Dictionary<int,Material>();
                if(!owned.TryGetValue(slot,out var copy)) {
                    copy=new Material(slots[slot]){hideFlags=HideFlags.HideAndDontSave};
                    owned[slot]=copy; slots[slot]=copy; renderer.sharedMaterials=slots;
                }
                var rgba=AuthorPatches.Parse(value,4);
                copy.SetColor(field.Substring(split+1),new Color(rgba[0],rgba[1],rgba[2],rgba[3]));
            }
            else if(kind==PatchKind.Position) {
                var v=AuthorPatches.Parse(value,3); node.localPosition=new Vector3(v[0],v[1],v[2]);
            }
            else if(kind==PatchKind.MenuLabel) {
                var item=node.GetComponent(AuthorBridge.Ma("ModularAvatarMenuItem"));
                using(var so=new SerializedObject(item)){so.FindProperty("label").stringValue=value;so.ApplyModifiedPropertiesWithoutUndo();}
            }
            else throw new ArgumentOutOfRangeException(nameof(kind));
            if(record) undo.Push(new PropertyPatch{path=path,kind=kind,field=field,authorValue=before});
            if(AuthorPatches.Same(kind,original,value)) edits.Remove(edit.Key);else edits[edit.Key]=edit;
            return true;
        }
        internal bool Undo()
        {
            if(undo.Count==0)return false;
            var last=undo.Pop();
            return Set(last.path,last.kind,last.field,last.authorValue,false);
        }
        internal void RestoreDraft(PropertyPatch[] values)
        {
            try
            {
                foreach(var value in values)Set(value.path,value.kind,value.field,value.authorValue);
            }
            catch
            {
                Cancel();
                throw;
            }
        }
        internal void Cancel()
        {
            foreach(var patch in edits.Values.ToArray()) {
                string start=originals[patch.Key];
                Set(patch.path,patch.kind,patch.field,start,false);
            }
            undo.Clear();
        }
        static string RevisionOf(AuthorBuildManifest manifest) =>
            manifest==null?null:AuthorAssets.Hash(manifest.input+"\n"+manifest.output+"\n"+manifest.baseline);

        internal void RequireCurrent()
        {
            if(Revision==null || !AuthorService.IsCurrent(Project,Target) ||
                Revision!=RevisionOf(AuthorAssets.ReadManifest(Project,Target)))
                throw new InvalidOperationException("来源或目标已经更新。请重新生成并打开修正预览。");
        }

        internal BuildJob Save()
        {
            if(edits.Count==0) throw new InvalidOperationException("请先调整部件。");
            RequireCurrent();
            AuthorPatches.SaveDraft(Project,Target,edits.Values);
            var job=AuthorService.StartBuild(Project,Target);
            edits.Clear(); undo.Clear(); return job;
        }
        public void Dispose()
        {
            Preview?.Cleanup();
            foreach(var group in materials.Values)foreach(var mat in group.Values)if(mat)Object.DestroyImmediate(mat);
            materials.Clear();
        }
    }
}
