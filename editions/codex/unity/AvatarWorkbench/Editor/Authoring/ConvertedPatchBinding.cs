using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    // The fitter creates fresh Prefab and OMOCHI GUIDs even for a material-only update.
    internal static class ConvertedPatchBinding
    {
        internal static bool DifferentPrefab(string previous, string current)
        {
            if (string.IsNullOrEmpty(previous) || string.IsNullOrEmpty(current)) return false;
            int split = previous.IndexOf(':');
            return split == 32 && current.IndexOf(':') == 32 &&
                !string.Equals(previous.Substring(0,split),current.Substring(0,32),StringComparison.Ordinal);
        }

        internal static string Capture(AuthorProject project, AuthorTarget target, Transform node, PatchKind kind)
        {
            if (target.body == project.sourceBody || (kind != PatchKind.Position && kind != PatchKind.MaterialColor) ||
                !target.converted || node.GetComponent<MeshFilter>()) return "";
            var converted = target.converted.transform;
            var source = SourceCounterpart(project.sourceOutfit.transform, converted, node);
            if (!source) return "";

            var witnesses = new List<string>();
            var uniqueBones = new Dictionary<Transform,string>();
            foreach (var skin in converted.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var bones = skin.bones;
                int index = Array.IndexOf(bones,node);
                if (skin.transform != node && (index < 0 || !UsesBone(skin.sharedMesh,index))) continue;
                var mesh = skin.sharedMesh;
                var file = AuthorAssets.AssetPath(mesh);
                if (!file.EndsWith(".omochi",StringComparison.OrdinalIgnoreCase) ||
                    !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh,out string _,out long meshId)) return "";
                var path = AnimationUtility.CalculateTransformPath(skin.transform,converted);
                if (!Unique(converted,path,skin.transform) || skin.GetComponents<Renderer>().Length != 1) return "";
                var rig = new string[bones.Length];
                for (int i=0; i<bones.Length; i++)
                {
                    var bone=bones[i];
                    if (!bone) { rig[i]="<null>"; continue; }
                    if (!uniqueBones.TryGetValue(bone,out var bonePath))
                    {
                        bonePath=AnimationUtility.CalculateTransformPath(bone,converted);
                        if (!Unique(converted,bonePath,bone)) return "";
                        uniqueBones.Add(bone,bonePath);
                    }
                    rig[i]=bonePath;
                }
                // Match importer settings as well as source bytes. Only the new asset's own GUID may differ.
                var meta=file+".meta";
                if (!File.Exists(meta)) return "";
                var importer=string.Join("\n",File.ReadLines(meta).Where(line=>!line.StartsWith("guid: ",StringComparison.Ordinal)));
                witnesses.Add(string.Join("|",path,meshId.ToString(CultureInfo.InvariantCulture),AuthorBridge.FileStamp(file),
                    AuthorAssets.Hash(importer),mesh.vertexCount,mesh.subMeshCount,mesh.bindposes.Length,mesh.blendShapeCount,string.Join("\n",rig)));
            }
            if (witnesses.Count == 0) return "";
            witnesses.Sort(StringComparer.Ordinal);
            // Position corrections are in the parent's coordinate frame.
            var frame = node.parent ? node.parent.localToWorldMatrix : Matrix4x4.identity;
            var matrix = AuthorPatches.Numbers(Enumerable.Range(0,16).Select(i => frame[i]).ToArray());
            var components = string.Join(",",node.GetComponents<Component>().Select(c => c ? c.GetType().FullName : "missing"));
            return AuthorAssets.Hash(string.Join("|",AuthorAssets.RouteKey(project,target,AuthorAssets.ObjectId(project.sourceOutfit)),
                AuthorAssets.ObjectId(source),AuthorPatches.Structure(source,kind),components,matrix,string.Join(";",witnesses)));
        }

        static bool UsesBone(Mesh mesh,int index)
        {
            if (!mesh) return false;
            foreach (var weight in mesh.GetAllBoneWeights())
                if (weight.boneIndex == index && weight.weight > 0) return true;
            return false;
        }

        static Transform SourceCounterpart(Transform source,Transform converted,Transform node)
        {
            var convertedRoots=converted.GetComponentsInChildren(AuthorBridge.MergeType,true);
            var owners = convertedRoots.Where(c => node == c.transform || node.IsChildOf(c.transform)).ToArray();
            if (owners.Length > 1) return null;
            var srcRoot = source;
            var dstRoot = converted;
            if (owners.Length == 1)
            {
                var matches = source.GetComponentsInChildren(AuthorBridge.MergeType,true);
                if (matches.Length != 1 || convertedRoots.Length != 1) return null;
                srcRoot = matches[0].transform;
                dstRoot = owners[0].transform;
            }
            var path = AnimationUtility.CalculateTransformPath(node,dstRoot);
            try { return AuthorPatches.Find(srcRoot,path); }
            catch (InvalidOperationException) { return null; } // No unique original garment node to vouch for this output.
        }

        static bool Unique(Transform root,string path,Transform expected)
        {
            try { return AuthorPatches.Find(root,path) == expected; }
            catch (InvalidOperationException) { return false; }
        }
    }
}
