using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal enum ReviewLocationMatch { Exact, Ambiguous, NearestParent }

    internal static class AuthorReviewLocations
    {
        // Stop at the first ambiguous segment, even when a later child exists on just one branch.
        internal static Transform[] Find(Transform root, string path, out ReviewLocationMatch match)
        {
            match=ReviewLocationMatch.Exact;
            foreach(var name in (path??"").Split(new[]{'/'},StringSplitOptions.RemoveEmptyEntries))
            {
                var children=root.Cast<Transform>().Where(child=>child.name==name).ToArray();
                if(children.Length==0) { match=ReviewLocationMatch.NearestParent;break; }
                if(children.Length>1) { match=ReviewLocationMatch.Ambiguous;return children; }
                root=children[0];
            }
            return new[]{root};
        }

        internal static void Focus(GameObject prefab, Transform part)
        {
            var steps=new Stack<KeyValuePair<int,string>>();
            for(var node=part;node!=prefab.transform;node=node.parent)
            {
                if(!node)throw new InvalidOperationException("所选部件已不在这份衣装中。");
                steps.Push(new KeyValuePair<int,string>(node.GetSiblingIndex(),node.name));
            }
            var path=AssetDatabase.GetAssetPath(prefab);
            var stage=PrefabStageUtility.OpenPrefab(path);
            if(stage==null || stage.assetPath!=path)throw new InvalidOperationException("未能打开所选衣装。");
            var selected=stage.prefabContentsRoot.transform;
            foreach(var step in steps)
            {
                if(step.Key>=selected.childCount || selected.GetChild(step.Key).name!=step.Value)
                    throw new InvalidOperationException("层级已改变，请重新选择部件。");
                selected=selected.GetChild(step.Key);
            }
            Selection.activeGameObject=selected.gameObject;
            EditorGUIUtility.PingObject(selected.gameObject);
            var scene=SceneView.lastActiveSceneView??EditorWindow.GetWindow<SceneView>();
            scene.FrameSelected();
            scene.Repaint();
        }
    }
}
