using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorSkinnedBounds
    {
        const string Menu = "CONTEXT/SkinnedMeshRenderer/Avatar Workbench/扩展包围盒以包含当前姿势";

        // Unity culls a skinned renderer in root-bone space. BakeMesh(true) produces points
        // that the renderer's full local-to-world matrix maps into the current world pose.
        internal static Bounds MeasurePose(SkinnedMeshRenderer skin)
        {
            if (!TryMeasurePose(skin, out var measured))
                throw new InvalidOperationException("当前姿势没有可测顶点。请先穿上衣装并检查根骨。");
            return measured;
        }

        static bool TryMeasurePose(SkinnedMeshRenderer skin, out Bounds measured)
        {
            if (!skin || !skin.sharedMesh) throw new InvalidOperationException("衣片缺少蒙皮网格。");
            var basis = skin.rootBone ? skin.rootBone : skin.transform;
            var toBounds = basis.worldToLocalMatrix * skin.localToWorldMatrix;
            measured = default;
            var mesh = new Mesh();
            try
            {
                skin.BakeMesh(mesh, true);
                bool started = false;
                foreach (var vertex in mesh.vertices)
                {
                    var p = toBounds.MultiplyPoint3x4(vertex);
                    // Animated mesh cutters can deliberately make vertices non-finite.
                    if (float.IsNaN(p.sqrMagnitude) || float.IsInfinity(p.sqrMagnitude)) continue;
                    if (!started) { measured = new Bounds(p, Vector3.zero); started = true; }
                    else measured.Encapsulate(p);
                }
                return started;
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        internal static bool OutsideRenderedBounds(Renderer renderer, Bounds selectedWorld)
        {
            if (!(renderer is SkinnedMeshRenderer skin) || !skin || skin.updateWhenOffscreen) return false;
            // Ignore sub-millimetre readback differences at shared boundaries.
            var visible = skin.bounds;
            visible.Expand(.002f);
            return !visible.Contains(selectedWorld.min) || !visible.Contains(selectedWorld.max);
        }

        [MenuItem(Menu, true)]
        static bool CanExpand(MenuCommand command)
        {
            var skin = command.context as SkinnedMeshRenderer;
            return skin && skin.sharedMesh && !EditorUtility.IsPersistent(skin) && !EditorApplication.isPlayingOrWillChangePlaymode &&
                skin.gameObject.scene.IsValid() && (!EditorSceneManager.IsPreviewScene(skin.gameObject.scene) ||
                PrefabStageUtility.GetPrefabStage(skin.gameObject) != null);
        }

        [MenuItem(Menu)]
        static void Expand(MenuCommand command)
        {
            if (!CanExpand(command)) return;
            try { ExpandToPose((SkinnedMeshRenderer)command.context); }
            catch (InvalidOperationException e) { EditorUtility.DisplayDialog("衣片包围盒", e.Message, "关闭"); }
        }

        internal static bool ExpandToPose(SkinnedMeshRenderer skin) => Include(skin, MeasurePose(skin), true);

        internal static bool ExpandToSampledPoses(SkinnedMeshRenderer saved, SkinnedMeshRenderer posed,
            Action<Action> samplePoses)
        {
            var envelope = saved.localBounds;
            samplePoses(() =>
            {
                if (TryMeasurePose(posed, out var measured)) envelope.Encapsulate(measured);
            });
            return Include(saved, envelope, false);
        }

        internal static void ExpandPreviewPose(SkinnedMeshRenderer skin)
        {
            if (skin.sharedMesh && TryMeasurePose(skin, out var measured)) Include(skin, measured, false);
        }

        static bool Include(SkinnedMeshRenderer skin, Bounds measured, bool recordUndo)
        {
            var original = skin.localBounds;
            var padded = original;
            padded.Expand(.000002f);
            if (padded.Contains(measured.min) && padded.Contains(measured.max)) return false;
            original.Encapsulate(measured);
            if (recordUndo) Undo.RecordObject(skin, "扩展衣片蒙皮包围盒");
            skin.localBounds = original;
            if (PrefabUtility.IsPartOfPrefabInstance(skin)) PrefabUtility.RecordPrefabInstancePropertyModifications(skin);
            return true;
        }
    }
}
