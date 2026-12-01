using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    // NDMF consumes the author components. Keep only explicit bindings from this preview copy.
    internal sealed class AuthorShapeLinks
    {
        internal sealed class Link
        {
            internal SkinnedMeshRenderer Source, Target;
            internal string SourceKey, TargetKey, Problem, TargetLabel;
            internal Func<float, float> Map;
        }

        readonly List<Link> rows = new List<Link>();
        readonly Transform root;
        string problem;

        AuthorShapeLinks(Transform root) { this.root = root; }

        static bool Unique(SkinnedMeshRenderer renderer, Transform root)
        {
            if (!renderer || !renderer.transform.IsChildOf(root) || renderer.GetComponents<SkinnedMeshRenderer>().Length != 1) return false;
            for (var t = renderer.transform; t != root; t = t.parent)
                foreach (Transform sibling in t.parent)
                    if (sibling != t && sibling.name == t.name) return false;
            return true;
        }

        static bool Has(SkinnedMeshRenderer r, string name) =>
            r && r.sharedMesh && !string.IsNullOrEmpty(name) && r.sharedMesh.GetBlendShapeIndex(name) >= 0;

        static float Identity(float value) => value;

        // MA remaps between key positions and extrapolates beyond the endpoints. Use the
        // installed MA evaluator, since Unity AnimationCurve.Evaluate has different semantics.
        static Func<float, float> Mapper(Type syncType, object row)
        {
            var type = row.GetType();
            var valid = type.GetField("RemapCurveIsValid");
            var field = type.GetField("RemapCurve");
            if (valid == null && field == null) return Identity;
            if (valid == null || field == null) throw new InvalidOperationException("无法读取该版本的 MA 映射。");
            if (!(bool)valid.GetValue(row)) return Identity;
            var curve = field.GetValue(row) as AnimationCurve;
            if (curve == null || curve.length < 2) return Identity;
            var curveType = syncType.GetNestedType("RemapCurve", BindingFlags.Public | BindingFlags.NonPublic);
            var method = curveType?.GetMethod("GetPointOnCurve", new[] { typeof(float) });
            var value = method?.ReturnType.GetProperty("MappedValue");
            if (value == null) throw new InvalidOperationException("当前 MA 版本的曲线无法复核。");
            var native = Activator.CreateInstance(curveType, new object[] { new AnimationCurve(curve.keys) });
            return x => (float)value.GetValue(method.Invoke(native, new object[] { x }));
        }

        internal static AuthorShapeLinks Capture(GameObject avatar)
        {
            var links = new AuthorShapeLinks(avatar.transform);
            var type = AuthorBridge.Ma("ModularAvatarBlendshapeSync");
            if (type == null) return links;
            try
            {
                foreach (var component in avatar.GetComponentsInChildren(type, true))
                {
                    var dest = component.GetComponent<SkinnedMeshRenderer>();
                    var bindings = (IEnumerable)type.GetField("Bindings").GetValue(component);
                    foreach (var data in bindings)
                    {
                        var rowType = data.GetType();
                        var reference = rowType.GetField("ReferenceMesh").GetValue(data);
                        var go = reference?.GetType().GetMethod("Get", new[] { typeof(Component) })
                            ?.Invoke(reference, new object[] { component }) as GameObject;
                        var source = go ? go.GetComponent<SkinnedMeshRenderer>() : null;
                        string name = (string)rowType.GetField("Blendshape").GetValue(data);
                        string local = (string)rowType.GetField("LocalBlendshape").GetValue(data);
                        var row = new Link { Source = source, SourceKey = name, Target = dest,
                            TargetKey = string.IsNullOrWhiteSpace(local) ? name : local, TargetLabel = component.name };
                        if (!Unique(source, links.root) || !Unique(dest, links.root) || !Has(source, name) || !Has(dest, row.TargetKey))
                            row.Problem = "构建前无法唯一定位来源或目标形态";
                        else
                        {
                            try { row.Map = Mapper(type, data); }
                            catch (Exception ex) { row.Problem = ex.GetBaseException().Message; }
                        }
                        links.rows.Add(row);
                    }
                }
            }
            catch (Exception ex) { links.problem = "读取 MA 绑定时失败，请复核或只检查第一层。" + ex.GetBaseException().Message; }
            return links;
        }

        internal Link[] Resolve(SkinnedMeshRenderer selected, int key, out string reason)
        {
            reason = problem;
            if (reason != null || !root || !selected || !selected.sharedMesh || key < 0 || key >= selected.sharedMesh.blendShapeCount)
                return Array.Empty<Link>();
            string name = selected.sharedMesh.GetBlendShapeName(key);
            if (rows.Any(r => r.Target == selected && r.TargetKey == name))
                reason = "这是受驱动的形态。请选择来源衣片作为第一层，或切换为单层检查。";
            if (rows.Any(r => !r.Source && r.SourceKey == name))
                reason = "同名形态有无法核实的来源，请复核构建后的部件。";
            var matches = rows.Where(r => r.Source == selected && r.SourceKey == name).ToArray();
            foreach (var row in matches)
            {
                string issue = row.Problem;
                if (issue == null && (!Unique(selected, root) || !Unique(row.Target, root) || !Has(row.Target, row.TargetKey)))
                    issue = "构建后衣片或形态无法唯一定位";
                if (issue == null && rows.Count(r => r.Target == row.Target && r.TargetKey == row.TargetKey) != 1)
                    issue = "目标形态有多条驱动";
                if (issue == null && rows.Any(r => r.Source == row.Target && r.SourceKey == row.TargetKey))
                    issue = "目标继续驱动其他形态，需要复核串联绑定";
                if (issue != null) { reason = row.TargetLabel + " / " + row.TargetKey + " · " + issue; break; }
            }
            return matches;
        }
    }
}
