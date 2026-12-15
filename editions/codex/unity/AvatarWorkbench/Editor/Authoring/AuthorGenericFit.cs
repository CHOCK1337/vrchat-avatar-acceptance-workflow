using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Animations;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorGenericFit
    {
        internal sealed class ReviewException : InvalidOperationException
        {
            internal ReviewException(string message) : base(message) { }
        }

        internal sealed class Part
        {
            internal Mesh Mesh;
            internal Transform[] Bones;
            internal Transform RootBone;
            internal SkinnedMeshRenderer Owner;
            internal float[] ShapeWeights;
            internal Matrix4x4 FitToWorld;
            internal bool PreserveLocalSkin;

            internal void Bind(SkinnedMeshRenderer renderer)
            {
                if (!renderer || renderer != Owner) throw new ReviewException("请将适配网格绑定回原候选衣片。");
                if (PreserveLocalSkin)
                {
                    renderer.sharedMesh = Mesh;
                    AuthorFitLimbClearance.RestoreWeights(renderer, ShapeWeights);
                    return;
                }
                var current = renderer.transform.localToWorldMatrix;
                if (!current.Equals(FitToWorld))
                {
                    ReframeGeometry(Mesh, FitToWorld, current, renderer.name);
                    FitToWorld = current;
                }
                var bindposes = new Matrix4x4[Bones.Length];
                for (var i = 0; i < Bones.Length; i++)
                    bindposes[i] = Bones[i] ? Bones[i].worldToLocalMatrix * renderer.transform.localToWorldMatrix : Matrix4x4.identity;
                Mesh.bindposes = bindposes;
                renderer.bones = Bones;
                renderer.rootBone = RootBone;
                renderer.sharedMesh = Mesh;
                for (int i = 0; i < ShapeWeights.Length; i++) renderer.SetBlendShapeWeight(i, ShapeWeights[i]);
                // SkinnedMeshRenderer.localBounds lives in the root bone's frame.
                var toBounds = (RootBone ? RootBone : renderer.transform).worldToLocalMatrix * renderer.transform.localToWorldMatrix;
                var bounds = Mesh.bounds;
                var extents = bounds.extents;
                var axisX = toBounds.MultiplyVector(new Vector3(extents.x, 0f, 0f));
                var axisY = toBounds.MultiplyVector(new Vector3(0f, extents.y, 0f));
                var axisZ = toBounds.MultiplyVector(new Vector3(0f, 0f, extents.z));
                renderer.localBounds = new Bounds(toBounds.MultiplyPoint3x4(bounds.center),
                    2 * new Vector3(Mathf.Abs(axisX.x)+Mathf.Abs(axisY.x)+Mathf.Abs(axisZ.x),
                                    Mathf.Abs(axisX.y)+Mathf.Abs(axisY.y)+Mathf.Abs(axisZ.y),
                                    Mathf.Abs(axisX.z)+Mathf.Abs(axisY.z)+Mathf.Abs(axisZ.z)));
            }
        }

        internal static Plan Prepare(Animator source, Animator target, Transform garment,
            SkinnedMeshRenderer sourceBody = null, SkinnedMeshRenderer targetBody = null)
        {
            if (!source || !target || !garment || !source.avatar || !source.avatar.isValid ||
                !target.avatar || !target.avatar.isValid || !source.isHuman || !target.isHuman || source == target)
                throw new ReviewException("请选择两个独立、有效的 Humanoid 实例和目标下的衣装副本。");
            if (!garment.IsChildOf(target.transform) || garment == target.transform ||
                UnityEditor.EditorUtility.IsPersistent(target) || UnityEditor.EditorUtility.IsPersistent(garment))
                throw new ReviewException("请将独立衣装副本置于目标场景实例下。");
            if ((bool)sourceBody != (bool)targetBody || sourceBody && (!sourceBody.transform.IsChildOf(source.transform) ||
                !targetBody.transform.IsChildOf(target.transform) || targetBody.transform.IsChildOf(garment)))
                throw new ReviewException("围度估计需要成对选择两个本体各自的身体网格。");
            return new Plan(source, target, garment, sourceBody, targetBody);
        }

        internal sealed class Plan
        {
            internal readonly List<string> Warnings = new List<string>();
            internal readonly Rig Source, Target;
            internal readonly Transform Garment;
            private readonly Dictionary<HumanBodyBones, Segment> segments;
            private readonly Dictionary<Transform, Transform> anchors = new Dictionary<Transform, Transform>();
            private readonly Dictionary<Transform, Matrix4x4> extraPoses = new Dictionary<Transform, Matrix4x4>();
            private readonly Dictionary<Transform, Binding> bindings = new Dictionary<Transform, Binding>();
            private readonly Dictionary<Transform, HumanBodyBones> garmentRoles = new Dictionary<Transform, HumanBodyBones>();
            private readonly Dictionary<Transform, Transform> mergeSourceBones = new Dictionary<Transform, Transform>();
            private readonly Dictionary<Transform, Transform> verifiedSourceBones = new Dictionary<Transform, Transform>();
            private readonly HashSet<Transform> localMergeBones = new HashSet<Transform>();
            private readonly HashSet<HumanBodyBones> independentRoles = new HashSet<HumanBodyBones>();
            private readonly Dictionary<SkinnedMeshRenderer, Part> fittedParts = new Dictionary<SkinnedMeshRenderer, Part>();
            private readonly Dictionary<Transform, Action> proxyPlacements = new Dictionary<Transform, Action>();
            private bool bound;

            internal Plan(Animator source, Animator target, Transform garment, SkinnedMeshRenderer sourceBody, SkinnedMeshRenderer targetBody)
            {
                Garment = garment;
                Source = new Rig(source, garment, sourceBody);
                Target = new Rig(target, garment, targetBody);
                foreach (var animator in garment.GetComponentsInChildren<Animator>(true))
                {
                    if (!animator.avatar || !animator.avatar.isValid || !animator.isHuman) continue;
                    for (var i = 0; i < (int)HumanBodyBones.LastBone; i++)
                    {
                        var role = (HumanBodyBones)i;
                        var node = animator.GetBoneTransform(role);
                        if (!node) continue;
                        if (!node.IsChildOf(garment) || garmentRoles.TryGetValue(node,out var other) && other != role)
                            throw new ReviewException($"衣装 Humanoid 在 {node.name} 上的角色无法唯一确定。");
                        garmentRoles[node] = role;
                    }
                }
                ResolveAccessoryFaceRoles();
                ReadAuthoredMergeBones();
                ReadVerifiedSuffixBones();
                segments = MakeSegments(Source, Target);
                if (sourceBody)
                {
                    var used = EstimateRadii(Source, sourceBody, Target, targetBody, segments, Warnings);
                    Warnings.Add($"已采用 {used} 个骨段的中性身体三角网截面；其余骨段沿用骨架比例。");
                }
                else Warnings.Add("本次按人形骨段和肩胯宽度初适配。可分别指定两侧身体网格以估计围度。");
            }

            internal Part Fit(SkinnedMeshRenderer sourcePart)
            {
                if (bound || !sourcePart || !sourcePart.transform.IsChildOf(Garment) || !sourcePart.sharedMesh)
                    throw new ReviewException("请在绑定前选择当前衣装副本中的蒙皮衣片。");
                var part = FitGeometry(this, sourcePart, KeepProxySkin(sourcePart));
                fittedParts[sourcePart] = part;
                return part;
            }

            bool KeepProxySkin(SkinnedMeshRenderer part)
            {
                var type = AuthorBridge.Ma("ModularAvatarBoneProxy");
                if (type == null) return false;
                var proxies = part.GetComponentsInParent(type, true).OfType<Behaviour>()
                    .Where(c => c.enabled && c.transform.IsChildOf(Garment)).ToArray();
                if (proxies.Length == 0) return false;
                if (proxies.Length != 1)
                    throw new ReviewException($"衣片 {part.name} 同时位于多个 MA Bone Proxy 下，请明确挂点。");
                var proxy = proxies[0];
                var mount = proxy.transform;
                if (proxyPlacements.ContainsKey(mount)) return true;
                if (mount == Garment || mount.GetComponents<Component>().Any(c => c is IConstraint ||
                    c && (c.GetType().Namespace ?? "").StartsWith("VRC.SDK3.Dynamics.Constraint", StringComparison.Ordinal)))
                    throw new ReviewException($"挂点 {mount.name} 与衣装根或另一个约束共用，请手动核对。");
                if (mount.GetComponentsInChildren(type, true).OfType<Behaviour>().Any(c => c != proxy && c.enabled))
                    throw new ReviewException($"挂点 {mount.name} 下还有第二个 MA Bone Proxy，请手动核对。");

                var skins = Garment.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                bool Below(Transform node) => node && node.IsChildOf(mount);
                foreach (var skin in skins)
                {
                    bool local = Below(skin.transform);
                    if (skin.bones.Any(b => b && Below(b) != local) || skin.rootBone && Below(skin.rootBone) != local)
                        throw new ReviewException($"蒙皮 {skin.name} 跨越挂点 {mount.name}，请先确认两侧骨骼的归属。");
                }

                if (!(WorkbenchGesturePreview.Member(proxy, "boneReference") is HumanBodyBones role) ||
                    !Source.Human.TryGetValue(role, out var sourceBone) || !Target.Human.TryGetValue(role, out var targetBone))
                    throw new ReviewException($"挂点 {mount.name} 在两套本体上缺少可确认的人形骨。");
                var path = WorkbenchGesturePreview.Member(proxy, "subPath") as string;
                if (!string.IsNullOrEmpty(path))
                {
                    Transform Find(Transform bone)
                    {
                        var matches = AuthorReviewLocations.Find(bone, path, out var result);
                        return result == ReviewLocationMatch.Exact ? matches[0] : null;
                    }
                    sourceBone = Find(sourceBone);
                    targetBone = Find(targetBone);
                    if (!sourceBone || !targetBone)
                        throw new ReviewException($"挂点 {mount.name} 的骨内路径 {path} 在两端无法唯一对应。");
                }

                string mode = WorkbenchGesturePreview.Member(proxy, "attachmentMode")?.ToString();
                bool keepPosition = mode == "AsChildKeepWorldPose" || mode == "AsChildKeepPosition";
                bool keepRotation = mode == "AsChildKeepWorldPose" || mode == "AsChildKeepRotation";
                var originalPosition = Source.Transform.TransformPoint(Target.Transform.InverseTransformPoint(mount.position));
                var originalRotation = Source.Transform.rotation * Quaternion.Inverse(Target.Transform.rotation) * mount.rotation;
                var fromSource = Quaternion.Inverse(sourceBone.rotation);
                var offset = fromSource * (originalPosition - sourceBone.position);
                var rotation = fromSource * originalRotation;
                proxyPlacements.Add(mount, () =>
                {
                    if (keepPosition) mount.position = targetBone.position + targetBone.rotation * offset;
                    if (keepRotation) mount.rotation = targetBone.rotation * rotation;
                });
                Warnings.Add($"按作者的 MA Bone Proxy 将 {mount.name} 挂到目标 {role}，保留其独立网格和骨链。");
                return true;
            }

            internal Binding Resolve(Transform bone)
            {
                if (bindings.TryGetValue(bone, out var found)) return found;
                if (!bone.IsChildOf(Garment) && !bone.IsChildOf(Source.Transform))
                    throw new ReviewException($"骨骼 {bone.name} 引用了衣装及源本体以外的对象，请明确绑定来源。");
                var current = bone;
                // Match names only to real source skeleton bones. Descendants of a garment anchor may be garment-only.
                while (current && current != Garment.parent)
                {
                    var source = SourceBone(current);
                    if (source)
                    {
                        var role = Source.Nearest(source);
                        if (!segments.TryGetValue(role, out var segment))
                            throw new ReviewException($"骨骼 {bone.name} 对应的 {role} 在目标上缺少可用骨段。");
                        var target = Target.BoneFor(source, Source, role);
                        if (!target)
                        {
                            if (source == Source.Human[role] || !current.IsChildOf(Garment) ||
                                !Target.CanKeepIndependent(role))
                                throw new ReviewException($"源骨 {source.name} 在目标的 {role} 下缺少唯一对应，请明确重绑。");
                            // The target body has no weighted auxiliary branch at this anchor. Keep the source chain
                            // on the garment, including its original drivers, and attach it to the next shared joint.
                            if (independentRoles.Add(role))
                                Warnings.Add($"目标 {role} 下没有受权的附加骨。保留原衣装骨链并随目标锚点运动，请复核目标体型及摆动。");
                            current = current.parent;
                            continue;
                        }
                        if (current == bone)
                            found = new Binding { Bone = target, Map = segment.Map, Role = role };
                        else
                        {
                            if (!bone.IsChildOf(Garment) || !current.IsChildOf(Garment))
                                throw new ReviewException($"附加骨 {bone.name} 位于衣装副本以外，请先明确归属。");
                            anchors[current] = target;
                            for (var node = bone; node && node != current; node = node.parent)
                                extraPoses[node] = segment.Map;
                            extraPoses[current] = segment.Map;
                            found = new Binding { Bone = bone, Map = segment.Map, Role = role };
                        }
                        bindings.Add(bone, found);
                        return found;
                    }
                    current = current.parent;
                }
                throw new ReviewException($"骨骼 {bone.name} 的链条没有唯一的人形锚点，请检查源衣装与源本体。");
            }

            void ResolveAccessoryFaceRoles()
            {
                var face = garmentRoles.Where(entry => IsFaceRole(entry.Value)).ToArray();
                if (!face.Any(x => x.Value == HumanBodyBones.LeftEye) || !face.Any(x => x.Value == HumanBodyBones.RightEye)) return;
                var driven = LocalPhysBoneNodes(Garment);
                foreach (var head in garmentRoles.Where(entry => entry.Value == HumanBodyBones.Head).Select(entry => entry.Key).ToArray())
                {
                    if (Source.TryFindBoneName(head.name, out _) || !IsChestAttachmentBelowNeck(head)) continue;
                    var aliases = face.Where(entry => entry.Key.IsChildOf(head) && driven.Contains(entry.Key) &&
                        !Source.TryFindBoneName(entry.Key.name, out _)).ToArray();
                    if (!aliases.Any(x => x.Value == HumanBodyBones.LeftEye) || !aliases.Any(x => x.Value == HumanBodyBones.RightEye)) continue;
                    // Both purported eyes are driven by the outfit. Their head proxy occupies
                    // the chest branch below the real source neck. Keep this authored chain local.
                    garmentRoles.Remove(head);
                    foreach (var alias in aliases) garmentRoles.Remove(alias.Key);
                    Warnings.Add($"衣装附加链 {head.name} 位于源颈部下方，面部角色对应衣装动骨。保留原链和权重，按实际胸部锚点跟随。");
                }
            }

            static bool IsFaceRole(HumanBodyBones role) =>
                role == HumanBodyBones.LeftEye || role == HumanBodyBones.RightEye || role == HumanBodyBones.Jaw;

            bool IsChestAttachmentBelowNeck(Transform node)
            {
                if (!Source.Human.ContainsKey(HumanBodyBones.Neck)) return false;
                var neck = Source.Point(HumanBodyBones.Neck);
                var above = Source.Point(HumanBodyBones.Head) - neck;
                if (above.sqrMagnitude <= 1e-8f) return false;
                for (var parent = node.parent; parent && parent != Garment; parent = parent.parent)
                {
                    if (!Source.TryFindBoneName(parent.name, out var match)) continue;
                    if (!match) return false;
                    var role = Source.Nearest(match);
                    if ((role != HumanBodyBones.Chest && role != HumanBodyBones.UpperChest) ||
                        match != Source.Human[role] || !Target.Human.ContainsKey(role)) return false;
                    var estimate = Source.Point(role) + Target.Transform.InverseTransformVector(node.position - parent.position);
                    // Require a clear separation from the neck rather than a small rest-pose discrepancy.
                    return Vector3.Dot(estimate - neck, above) < -.1f * above.sqrMagnitude;
                }
                return false;
            }

            private Transform SourceBone(Transform node)
            {
                if (!garmentRoles.TryGetValue(node,out var role))
                {
                    if (!mergeSourceBones.TryGetValue(node, out var match))
                    {
                        if (verifiedSourceBones.TryGetValue(node, out var verified)) return verified;
                        return localMergeBones.Contains(node) ? null : Source.Match(node, Garment, Source);
                    }
                    if (match) return match;
                    throw new ReviewException($"衣装骨 {node.name} 在 MA 指定的合并分支中有同名候选，请明确层级。");
                }
                if (Source.Human.TryGetValue(role,out var known)) return known;
                throw new ReviewException($"衣装骨 {node.name} 明确对应 {role}，源本体缺少该角色。");
            }

            internal HumanBodyBones? DeclaredJointRole(Transform node)
            {
                if (garmentRoles.TryGetValue(node, out var role))
                    return Source.Human.ContainsKey(role) && Target.Human.ContainsKey(role) ? role : (HumanBodyBones?)null;
                if (!mergeSourceBones.TryGetValue(node, out var source) || !source) return null;
                role = Source.Nearest(source);
                return Source.Human[role] == source && Target.Human.ContainsKey(role) ? role : (HumanBodyBones?)null;
            }

            void ReadAuthoredMergeBones()
            {
                var type = AuthorBridge.MergeType;
                if (type == null) return;
                var merges = Garment.GetComponentsInChildren(type, true).OfType<Behaviour>()
                    .Where(component => component.enabled).ToArray();
                var roots = new HashSet<Transform>(merges.Select(component => component.transform));

                foreach (var merge in merges)
                {
                    var data = new UnityEditor.SerializedObject(merge);
                    var prefix = data.FindProperty("prefix")?.stringValue ?? "";
                    var suffix = data.FindProperty("suffix")?.stringValue ?? "";
                    var path = data.FindProperty("mergeTarget.referencePath")?.stringValue;
                    if (string.IsNullOrEmpty(path)) continue;
                    Transform sourceRoot;
                    if (path == "$$$AVATAR_ROOT$$$") sourceRoot = Source.Transform;
                    else
                    {
                        var matches = AuthorReviewLocations.Find(Source.Transform, path, out var result);
                        if (result != ReviewLocationMatch.Exact) continue;
                        sourceRoot = matches[0];
                    }
                    MatchBranch(merge.transform, sourceRoot, prefix, suffix, roots, mergeSourceBones, localMergeBones);
                }
                int matched = mergeSourceBones.Count(entry => entry.Value);
                if (matched > 0) Warnings.Add($"按衣装声明的 MA 合并目标和源骨层级确认了 {matched} 根合并骨。");
            }

            void ReadVerifiedSuffixBones()
            {
                var hips = Source.Human[HumanBodyBones.Hips];
                var container = hips.parent;
                if (!container || container == Source.Transform) return;
                var human = new HashSet<Transform>(Source.Human.Values);
                float torso = Vector3.Distance(Source.Point(HumanBodyBones.Hips), Source.Point(HumanBodyBones.Head));
                if (torso <= 1e-5f) return;
                var merge = AuthorBridge.MergeType;
                var declared = merge == null ? new HashSet<Transform>() :
                    new HashSet<Transform>(Garment.GetComponentsInChildren(merge, true)
                        .OfType<Behaviour>().Where(component => component.enabled).Select(component => component.transform));
                string start = container.name + " (";
                var candidates = new List<(Transform Root, Dictionary<Transform, Transform> Bones, HashSet<Transform> Local)>();
                foreach (var root in Garment.GetComponentsInChildren<Transform>(true))
                {
                    if (root == Garment || !root.name.StartsWith(start, StringComparison.Ordinal) ||
                        !root.name.EndsWith(")", StringComparison.Ordinal) ||
                        declared.Any(t => t.IsChildOf(root) || root.IsChildOf(t)) ||
                        garmentRoles.Keys.Any(t => t.IsChildOf(root))) continue;
                    string decoration = root.name.Substring(start.Length, root.name.Length - start.Length - 1);
                    if (string.IsNullOrWhiteSpace(decoration) || decoration.IndexOfAny(new[] { '(', ')' }) >= 0) continue;

                    var matched = new Dictionary<Transform, Transform>();
                    var local = new HashSet<Transform>();
                    MatchBranch(root, container, "", root.name.Substring(container.name.Length), declared, matched, local);
                    if (matched.Values.Any(bone => !bone) || !matched.Values.Contains(hips)) continue;
                    var anchors = matched.Where(pair => human.Contains(pair.Value)).ToArray();
                    if (anchors.Length < 3) continue;

                    // Garment rigs may use different bone rolls. Compare the joint positions in the original
                    // avatar frame and require a consistent parent path all the way from the pelvis container.
                    bool Located(KeyValuePair<Transform, Transform> pair) =>
                        Vector3.Distance(Target.Transform.InverseTransformPoint(pair.Key.position),
                            Source.Transform.InverseTransformPoint(pair.Value.position)) <= torso * .02f;
                    if (!anchors.All(Located)) continue;
                    candidates.Add((root, matched, local));
                }
                if (candidates.Count != 1) return;
                var candidate = candidates[0];
                foreach (var pair in candidate.Bones) verifiedSourceBones.Add(pair.Key, pair.Value);
                localMergeBones.UnionWith(candidate.Local);
                Warnings.Add($"按源本体层级和休止关节位置确认 {candidate.Root.name} 的 {candidate.Bones.Count} 根同后缀骨。衣装附加骨保留原链。");
            }

            void MatchBranch(Transform authoredRoot, Transform sourceRoot, string prefix, string suffix,
                HashSet<Transform> roots, Dictionary<Transform, Transform> sourceBones, HashSet<Transform> localBones)
            {
                MatchChildren(authoredRoot, sourceRoot);
                void KeepLocal(Transform node)
                {
                    if (roots.Contains(node)) return;
                    localBones.Add(node);
                    foreach (Transform child in node) KeepLocal(child);
                }

                void MatchChildren(Transform authored, Transform source)
                {
                    string MergedName(Transform child) => child.name.Length > prefix.Length + suffix.Length &&
                        child.name.StartsWith(prefix, StringComparison.Ordinal) && child.name.EndsWith(suffix, StringComparison.Ordinal)
                        ? child.name.Substring(prefix.Length, child.name.Length - prefix.Length - suffix.Length) : null;
                    var byName = authored.Cast<Transform>().Where(child => !roots.Contains(child))
                        .GroupBy(MergedName, StringComparer.Ordinal);
                    foreach (var group in byName)
                    {
                        var matches = source.Cast<Transform>().Where(child => child.name == group.Key).ToArray();
                        if (matches.Length == 0)
                        {
                            // An accessory branch below a confirmed merge joint owns its descendants.
                            if (Source.ContainsBone(source))
                                foreach (var child in group) KeepLocal(child);
                            continue;
                        }
                        if (matches.Length != 1 || group.Count() != 1)
                        {
                            foreach (var child in group) sourceBones[child] = null;
                            continue;
                        }
                        var input = group.Single();
                        var output = matches[0];
                        if (Source.ContainsBone(output)) sourceBones[input] = output;
                        MatchChildren(input, output);
                    }
                }
            }

            internal Transform ResolveRoot(Transform rootBone)
            {
                if (!rootBone || rootBone == Garment) return Target.Transform;
                if (rootBone.IsChildOf(Garment) && !localMergeBones.Contains(rootBone) && !SourceBone(rootBone) &&
                    Source.Human.Values.Any(b => IsAncestorName(rootBone, b))) return Target.Transform;
                try { return Resolve(rootBone).Bone; }
                catch (ReviewException) when (rootBone.IsChildOf(Garment) &&
                    Garment.GetComponentsInChildren<SkinnedMeshRenderer>(true).All(r => !r.bones.Contains(rootBone)) &&
                    rootBone.GetComponentsInChildren<Transform>(true).Any(n => bindings.ContainsKey(n)))
                { return Target.Transform; }
            }

            private static bool IsAncestorName(Transform outfitRoot, Transform humanBone)
            {
                for (var n = humanBone.parent; n; n = n.parent)
                    if (n.name == outfitRoot.name) return true;
                return false;
            }

            internal void BindExtras()
            {
                if (bound) return;
                var controls = RegisterDynamics(this, fittedParts);
                foreach (var entry in anchors)
                {
                    var anchor = entry.Key;
                    if (anchor.GetComponents<Component>().Any(c => c is IConstraint || c &&
                        (c.GetType().Namespace ?? "").StartsWith("VRC.SDK3.Dynamics.Constraint", StringComparison.Ordinal)))
                        throw new ReviewException($"衣装锚点 {anchor.name} 已有约束，请人工确认驱动来源。");
                    var unfitted = anchor.GetComponentsInChildren<SkinnedMeshRenderer>(true).FirstOrDefault(part => !fittedParts.ContainsKey(part));
                    if (unfitted)
                        throw new ReviewException($"活动锚点 {anchor.name} 下的衣片 {unfitted.name} 尚未适配，请先拟合该衣片。");
                }
                var world = Target.Transform.localToWorldMatrix;
                var toRoot = Target.Transform.worldToLocalMatrix;
                // Read all matrices before moving any parent. Apply parent before child while preserving the existing paths.
                var poses = extraPoses.Select(k => (node:k.Key, map:world * k.Value * toRoot,
                    original:k.Key.localToWorldMatrix, depth:Depth(k.Key))).OrderBy(k => k.depth).ToArray();
                foreach (var pose in poses)
                {
                    var m = pose.map * pose.original;
                    var forward = (Vector3)m.GetColumn(2);
                    var up = (Vector3)m.GetColumn(1);
                    if (forward.sqrMagnitude < 1e-14f || Vector3.Cross(forward,up).sqrMagnitude < 1e-18f)
                        throw new ReviewException($"附加骨 {pose.node.name} 的姿态退化，请手动调整。");
                    pose.node.SetPositionAndRotation(m.GetColumn(3), Quaternion.LookRotation(forward,up));
                }
                foreach (var entry in anchors)
                {
                    var node = entry.Key;
                    var target = entry.Value;
                    AuthorParentFollow.Bind(node, target);
                    Warnings.Add($"保留 {node.name} 下的衣装附加骨及原路径，锚定至目标 {target.name}。请复核动态摆动。");
                }
                foreach (var place in controls) place();
                foreach (var place in proxyPlacements.Values) place();
                bound = true;
            }

            internal void RegisterDynamicNode(Transform node, bool collider)
            {
                if (!node || !node.IsChildOf(Garment))
                    throw new ReviewException("衣装动态组件的根不在衣装副本内，请手动确认绑定。");
                if (proxyPlacements.Keys.Any(mount => node.IsChildOf(mount))) return;
                var binding = Resolve(node);
                if (binding.Bone == node) return;
                if (!collider)
                    throw new ReviewException($"衣装动态链 {node.name} 同时直接对应目标骨 {binding.Bone.name}，请明确由哪一侧驱动。");
                anchors[node] = binding.Bone;
                extraPoses[node] = binding.Map;
            }

            // A collider can be relative to the stationary outfit skeleton container itself
            // or to a leaf attached beside it. Neither case should drive a mapped joint.
            internal bool IsRigidRootHelper(Transform node)
            {
                if (!node || !node.IsChildOf(Garment) || node == Garment ||
                    bindings.ContainsKey(node) || SourceBone(node)) return false;
                var hips = Target.Human[HumanBodyBones.Hips];
                var mapped = bindings.Where(p => p.Key.IsChildOf(Garment) && p.Value.Bone == hips)
                    .Select(p => p.Key).ToArray();
                if (!IsRigidRootSibling(Garment,node,mapped) && !IsRigidSkeletonAncestor(Garment,node,mapped)) return false;
                for (var p=node;p && p!=Garment.parent;p=p.parent)
                {
                    if (anchors.ContainsKey(p) || extraPoses.ContainsKey(p)) return false;
                    if (p.GetComponents<Component>().Any(c => c is IConstraint || c &&
                        (c.GetType().Namespace ?? "").StartsWith("VRC.SDK3.Dynamics.Constraint",StringComparison.Ordinal))) return false;
                }
                return true;
            }

            internal static bool IsRigidRootSibling(Transform garment,Transform node,Transform[] hips)
            {
                if (!garment || !node || node==garment || !node.IsChildOf(garment) || node.childCount!=0 ||
                    hips.Length!=1 || !hips[0] || !hips[0].IsChildOf(garment)) return false;
                return node!=hips[0] && (node.parent==garment || node.parent!=hips[0] && hips[0].IsChildOf(node.parent));
            }

            internal static bool IsRigidSkeletonAncestor(Transform garment, Transform node, Transform[] hips)
                => garment && node && node != garment && node.IsChildOf(garment) &&
                   hips.Length == 1 && hips[0] && node != hips[0] && hips[0].IsChildOf(node);
        }

        internal struct Binding
        {
            internal Transform Bone;
            internal Matrix4x4 Map;
            internal HumanBodyBones Role;
        }

        private static int Depth(Transform t)
        {
            var n = 0;
            while (t) { n++; t=t.parent; }
            return n;
        }

        internal sealed class Rig
        {
            internal readonly Transform Transform;
            internal readonly Dictionary<HumanBodyBones,Transform> Human = new Dictionary<HumanBodyBones,Transform>();
            private readonly Dictionary<Transform,HumanBodyBones> roles = new Dictionary<Transform,HumanBodyBones>();
            private readonly Dictionary<string,List<Transform>> named = new Dictionary<string,List<Transform>>(StringComparer.Ordinal);
            private readonly HashSet<HumanBodyBones> weightedExtras = new HashSet<HumanBodyBones>();
            private readonly HashSet<HumanBodyBones> weightedHuman = new HashSet<HumanBodyBones>();

            internal Rig(Animator animator, Transform exclude, SkinnedMeshRenderer body)
            {
                Transform = animator.transform;
                for (var i=0;i<(int)HumanBodyBones.LastBone;i++)
                {
                    var role=(HumanBodyBones)i;
                    var bone=animator.GetBoneTransform(role);
                    if (!bone) continue;
                    if (roles.ContainsKey(bone)) throw new ReviewException($"人形骨 {bone.name} 被指定给多个功能，请复核 Avatar 映射。");
                    Human[role]=bone; roles[bone]=role;
                }
                var bones = new HashSet<Transform>(roles.Keys);
                foreach (var part in animator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (part.transform.IsChildOf(exclude) || body && part != body) continue;
                    var partBones = part.bones;
                    foreach (var bone in partBones)
                        if (bone && bone.IsChildOf(Human[HumanBodyBones.Hips]))
                            for(var n=bone;n && n!=Transform && !roles.ContainsKey(n);n=n.parent)
                                bones.Add(n);
                    if (part.sharedMesh)
                    {
                        var used = new bool[partBones.Length];
                        var weights = part.sharedMesh.GetAllBoneWeights();
                        foreach (var weight in weights)
                            if (weight.weight > 0 && (uint)weight.boneIndex < (uint)used.Length) used[weight.boneIndex] = true;
                        for (int i = 0; i < partBones.Length; i++)
                            if (used[i] && partBones[i] && partBones[i].IsChildOf(Human[HumanBodyBones.Hips]))
                            {
                                if (roles.TryGetValue(partBones[i],out var human)) weightedHuman.Add(human);
                                else weightedExtras.Add(Nearest(partBones[i]));
                            }
                    }
                }
                foreach (var b in bones)
                {
                    if (!named.TryGetValue(b.name,out var set)) named.Add(b.name,set=new List<Transform>());
                    set.Add(b);
                }
            }

            internal HumanBodyBones Nearest(Transform bone)
            {
                for(var n=bone;n;n=n.parent) if(roles.TryGetValue(n,out var role)) return role;
                throw new ReviewException($"骨骼 {bone.name} 的上级没有 Humanoid 对应。");
            }

            internal bool CanKeepIndependent(HumanBodyBones role) => weightedHuman.Contains(role) && !weightedExtras.Contains(role);
            internal bool HasDirectWeight(HumanBodyBones role) => weightedHuman.Contains(role);

            internal bool ContainsBone(Transform bone) =>
                named.TryGetValue(bone.name, out var candidates) && candidates.Contains(bone);

            internal bool TryFindBoneName(string name, out Transform unique)
            {
                bool known = named.TryGetValue(name, out var candidates);
                unique = known && candidates.Count == 1 ? candidates[0] : null;
                return known;
            }

            internal Transform Match(Transform input, Transform stop, Rig inputRig)
            {
                if (roles.ContainsKey(input)) return input;
                if (!named.TryGetValue(input.name,out var candidates)) return null;
                if (candidates.Contains(input)) return input;
                var valid = candidates;
                // When a side/branch is present on both rigs it must agree, including for a unique leaf name.
                for (var p=input.parent;p && p!=stop.parent;p=p.parent)
                {
                    if (!inputRig.named.TryGetValue(p.name,out var parentSet) || parentSet.Count!=1 ||
                        !inputRig.roles.TryGetValue(parentSet[0],out var role) || !Human.TryGetValue(role,out var expected)) continue;
                    valid = valid.Where(c=>c==expected || c.IsChildOf(expected)).ToList();
                    if(valid.Count==0) throw new ReviewException($"骨骼 {input.name} 的上级与源本体 {role} 不一致。");
                    break;
                }
                if(valid.Count==1) return valid[0];
                // Match the longest identical parent suffix only when it actually distinguishes a leaf.
                int best=0; Transform chosen=null; bool tie=false;
                foreach(var c in valid)
                {
                    int score=0; var a=input.parent; var b=c.parent;
                    while(a && b && a!=stop && b!=Transform && a.name==b.name) {score++;a=a.parent;b=b.parent;}
                    if(score>best) {best=score;chosen=c;tie=false;}
                    else if(score==best) tie=true;
                }
                if(chosen && !tie) return chosen;
                throw new ReviewException($"骨骼 {input.name} 对应 {valid.Count} 个候选，请按层级明确绑定。");
            }

            internal Transform BoneFor(Transform sourceBone, Rig source, HumanBodyBones role)
            {
                if(!Human.TryGetValue(role,out var anchor)) return null;
                if(source.Human[role]==sourceBone) return anchor;
                if(!named.TryGetValue(sourceBone.name,out var candidates)) return null;
                var valid=candidates.Where(c=>c.IsChildOf(anchor) && Nearest(c)==role).ToArray();
                if(valid.Length==0) return null;
                if(valid.Length==1) return valid[0];
                return Match(sourceBone, source.Transform, source);
            }

            internal Vector3 Point(HumanBodyBones role) => Transform.InverseTransformPoint(Human[role].position);
        }
    }
}
