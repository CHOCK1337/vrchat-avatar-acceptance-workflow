using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed partial class AuthorSurfaceIntersectionWindow
    {
        internal Action<Renderer, (int Slot, int Triangle)[]> ShowContactArea;
        bool markContactArea;
        int contactWeight;
        (int Slot, int Triangle)[] contactArea;

        void EndContactArea()
        {
            if (markContactArea) ShowContactArea?.Invoke(null, null);
            markContactArea = false;
            contactArea = null;
        }

        internal bool SetContactAreaVisible(bool show)
        {
            if (!show)
            {
                EndContactArea();
                Repaint();
                return true;
            }
            if (!MotionCurrent() || !motion.Complete || ShowContactArea == null ||
                motion.Frames[0].Result.FirstContacts == null)
                return false;

            markContactArea = true;
            RefreshContactArea();
            return markContactArea;
        }

        void RefreshContactArea()
        {
            if (!markContactArea) return;
            try
            {
                if (contactArea == null || contactWeight != viewWeight)
                {
                    contactWeight = viewWeight;
                    contactArea = AuthorSurfaceIntersection.ContactArea(motion.Frames.Select(frame => frame.At(viewWeight)));
                }
                ShowContactArea(first, contactArea);
            }
            catch (InvalidOperationException error)
            {
                EndContactArea();
                message = error.Message;
            }
            Repaint();
        }

        void DrawContactArea()
        {
            if (ShowContactArea == null || motion.Frames[0].Result.FirstContacts == null) return;
            if (markContactArea)
            {
                EditorGUILayout.LabelField("橙色标记整个动作中相交过的 " + contactArea.Length + " 个衣面。", EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button("关闭衣面标记")) SetContactAreaVisible(false);
            }
            else if (crossedFrames > 0 && GUILayout.Button("标记动作中相交过的衣面"))
                SetContactAreaVisible(true);
        }
    }
}
