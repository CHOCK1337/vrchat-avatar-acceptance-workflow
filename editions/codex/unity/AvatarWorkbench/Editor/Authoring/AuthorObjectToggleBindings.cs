using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    // MA resolves both a direct object and a path from the avatar root. A converted
    // prefab can still hold a direct reference into the author's source prefab.
    internal sealed class AuthorObjectToggleBindings
    {
        static readonly Type ToggleType = AuthorBridge.Ma("ModularAvatarObjectToggle");
        static readonly string AvatarRoot = AuthorBridge.Ma("AvatarObjectReference")
            ?.GetField("AVATAR_ROOT")?.GetValue(null) as string;

        internal readonly List<AuthorUpdateRow> Issues = new List<AuthorUpdateRow>();
        internal bool BlocksCommit { get; private set; }

        internal static string OutputStamp(GameObject input, bool managedToggle)
        {
            if (!input) return "";
            var stamp = ToggleType != null && input.GetComponentInChildren(ToggleType, true) ? "|ma-object-targets-1" : "";
            if (managedToggle && input.GetComponentsInChildren<Renderer>(true).Any(r => !r.gameObject.activeSelf))
                stamp += "|outfit-switch-hidden-1";
            return stamp;
        }

        internal static AuthorObjectToggleBindings Prepare(GameObject outfit, GameObject source)
        {
            var checks = new AuthorObjectToggleBindings();
            if (ToggleType != null)
                foreach (var toggle in outfit.GetComponentsInChildren(ToggleType, true))
                    checks.Bind(toggle, outfit.transform, source.transform);
            return checks;
        }

        static Transform Unique(Transform root, string path, out ReviewLocationMatch match)
        {
            var hits = AuthorReviewLocations.Find(root, path, out match);
            return match == ReviewLocationMatch.Exact ? hits[0] : null;
        }

        static bool SameRole(GameObject source, Transform candidate)
        {
            // Converters can strip authoring helpers. Preserve the type of the actual
            // renderer or physics component that the original switch enabled.
            return source.GetComponents<Component>().Where(c => c &&
                    (c is Renderer || c.GetType().Name == "VRCPhysBone" || c.GetType().Name == "VRCPhysBoneCollider"))
                .All(c => candidate.GetComponent(c.GetType()));
        }

        void Issue(Component toggle, Transform outfit, int index, string path, string reason, bool blocks)
        {
            BlocksCommit |= blocks;
            Issues.Add(new AuthorUpdateRow {
                category = "需要你处理", path = AnimationUtility.CalculateTransformPath(toggle.transform, outfit),
                field = "MA 对象开关", before = string.IsNullOrEmpty(path) ? "未指定目标" : path,
                after = index < 0 ? "无对象动作" : "目标 " + (index + 1) + " 待核对",
                reason = reason + (blocks ? " 请在输入衣装中重新指定目标，再比较。" : " 请核对这项对象动作。")
            });
        }

        void Bind(Component toggle, Transform outfit, Transform source)
        {
            using (var data = new SerializedObject(toggle))
            {
                var entries = data.FindProperty("m_objects");
                if (entries == null || !entries.isArray)
                {
                    Issue(toggle, outfit, -1, "", "此版本的 MA 对象动作无法读取。", false);
                    return;
                }
                if (entries.arraySize == 0)
                    Issue(toggle, outfit, -1, "", "这个 MA Object Toggle 没有配置对象。", false);
                for (int i = 0; i < entries.arraySize; i++)
                {
                    var reference = entries.GetArrayElementAtIndex(i).FindPropertyRelative("Object");
                    var pathField = reference?.FindPropertyRelative("referencePath");
                    var directField = reference?.FindPropertyRelative("targetObject");
                    if (pathField == null || directField == null)
                    {
                        Issue(toggle, outfit, i, "", "无法读取这条 MA 对象引用。", false);
                        continue;
                    }
                    var path = pathField.stringValue;
                    var direct = directField.objectReferenceValue as GameObject;
                    if (string.IsNullOrEmpty(path))
                    {
                        Issue(toggle, outfit, i, path, "MA 没有可解析的目标路径。", false);
                        continue;
                    }
                    var avatar = outfit.parent;
                    Transform target = null;
                    if (direct && direct.transform.IsChildOf(avatar))
                    {
                        if (!direct.transform.IsChildOf(outfit)) continue;
                        target = direct.transform;
                    }
                    else
                    {
                        if (path == AvatarRoot) continue;
                        var byPath = Unique(avatar, path, out var pathMatch);
                        bool sourceLink = direct && direct.transform.IsChildOf(source);
                        if (pathMatch == ReviewLocationMatch.Ambiguous)
                        {
                            Issue(toggle, outfit, i, path, "引用路径经过同名对象。", true);
                            continue;
                        }
                        if (sourceLink)
                        {
                            var relative = AnimationUtility.CalculateTransformPath(direct.transform, source);
                            var original = Unique(source, relative, out _);
                            var mapped = Unique(outfit, relative, out var mappedMatch);
                            if (original != direct.transform || !mapped || !SameRole(direct, mapped) || (byPath && byPath != mapped))
                            {
                                string reason = mappedMatch == ReviewLocationMatch.Ambiguous || original != direct.transform
                                    ? "原绑定对应到多个同名对象。" : "原绑定和候选衣装的部件无法一致对应。";
                                Issue(toggle, outfit, i, path, reason, true);
                                continue;
                            }
                            target = mapped;
                        }
                        else if (!byPath)
                        {
                            Issue(toggle, outfit, i, path, "在目标本体上找不到配置的对象。", false);
                            continue;
                        }
                        else if (byPath.IsChildOf(outfit)) target = byPath;
                        else continue;
                    }
                    var relativeTarget = AnimationUtility.CalculateTransformPath(target, outfit);
                    pathField.stringValue = relativeTarget.Length == 0 ? "Outfit" : "Outfit/" + relativeTarget;
                    directField.objectReferenceValue = target.gameObject;
                }
                data.ApplyModifiedPropertiesWithoutUndo();
            }
        }
    }
}
