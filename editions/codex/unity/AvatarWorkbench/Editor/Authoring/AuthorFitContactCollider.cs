using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    internal sealed class AuthorFitContactCollider
    {
        const string BoneType = "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone";
        const string ColliderType = "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider";
        const string ColliderName = "AWB 衣装碰撞体";
        static readonly (HumanBodyBones start, HumanBodyBones end)[] Limbs =
        {
            (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm),
            (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm),
            (HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand),
            (HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand),
            (HumanBodyBones.LeftHand, HumanBodyBones.LeftMiddleProximal),
            (HumanBodyBones.RightHand, HumanBodyBones.RightMiddleProximal),
            (HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg),
            (HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg),
            (HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot),
            (HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot)
        };

        readonly string chainPath, drivenRootPath, mountPath;
        readonly Vector3 center;
        readonly Quaternion rotation;
        readonly float radius, height;
        internal readonly string Description;

        AuthorFitContactCollider(string chain, string drivenRoot, Transform anchor, Transform tip, Transform avatar,
            float worldRadius, bool palm = false)
        {
            chainPath = chain;
            drivenRootPath = drivenRoot;
            mountPath = AnimationUtility.CalculateTransformPath(anchor, avatar);
            Description = $"{drivenRoot.Split('/').Last()} → {anchor.name}，局部胶囊半径 {1000f * worldRadius:F1} mm";
            var segment = anchor.InverseTransformPoint(tip.position);
            radius = worldRadius / Mathf.Abs(anchor.lossyScale.x);
            center = segment * (palm ? .5f : .61f);
            rotation = Quaternion.FromToRotation(Vector3.up, segment.normalized);
            height = segment.magnitude * (palm ? .5f : .58f) + 2 * radius;
        }

        internal static AuthorFitContactCollider Propose(GameObject avatar, Transform outfit, SkinnedMeshRenderer cloth,
            SkinnedMeshRenderer body, AuthorSurfaceIntersection.Result contact, IEnumerable<AuthorSurfaceIntersection.Result> frames,
            Transform selection, Func<Transform, Transform> parentSource)
        {
            if (contact == null || contact.Samples.Count == 0 || !cloth.transform.IsChildOf(outfit) || body.transform.IsChildOf(outfit))
                throw new InvalidOperationException("请用衣装与目标身体完成一次有交线的动骨复核。");
            var boneType = WorkbenchGesturePreview.FindType(BoneType);
            if (boneType == null || WorkbenchGesturePreview.FindType(ColliderType) == null)
                throw new InvalidOperationException("当前工程没有受支持的 SDK 动骨碰撞组件。");
            var mesh = cloth.sharedMesh;
            var triangles = Enumerable.Range(0, mesh.subMeshCount).Select(i => mesh.GetTriangles(i)).ToArray();
            // Use the full contact faces of the sweep. Drawn sample markers are capped.
            var faces = frames.SelectMany(frame => frame.FirstContacts ??
                frame.Samples.Select(s => (s.FirstSlot, s.FirstTriangle)).ToList()).Distinct();
            var vertices = faces.SelectMany(face => triangles[face.Item1].Skip(face.Item2 * 3).Take(3)).Distinct().ToArray();
            var bones = cloth.bones;
            var spans = mesh.GetBonesPerVertex();
            var weights = mesh.GetAllBoneWeights();
            var offsets = new int[spans.Length];
            for (int i = 1; i < offsets.Length; i++) offsets[i] = offsets[i - 1] + spans[i - 1];

            var drivers = new List<(Component component, Transform root)>();
            foreach (var candidate in outfit.GetComponentsInChildren(boneType, false))
            {
                if (!(candidate is Behaviour component) || !component.isActiveAndEnabled) continue;
                using (var data = new SerializedObject(candidate))
                {
                    var root = RootOf(candidate);
                    if (!root.IsChildOf(outfit) || (selection && !root.IsChildOf(selection) && !selection.IsChildOf(root))) continue;
                    var ignores = data.FindProperty("ignoreTransforms");
                    if (ignores == null || !ignores.isArray) continue;
                    var excluded = new HashSet<Transform>();
                    for (int i = 0; i < ignores.arraySize; i++)
                        if (ignores.GetArrayElementAtIndex(i).objectReferenceValue is Transform v && v) excluded.Add(v);
                    bool Drives(Transform bone)
                    {
                        for (var node = bone; node; node = node.parent)
                        {
                            if (excluded.Contains(node)) return false;
                            if (node == root) return true;
                        }
                        return false;
                    }
                    var drivenSlots = Array.ConvertAll(bones, Drives);
                    bool DrivesVertex(int i)
                    {
                        float influence = 0;
                        var index = offsets[i];
                        for (int k = 0; k < spans[i]; k++)
                        {
                            var weight = weights[index + k];
                            if (drivenSlots[weight.boneIndex]) influence += weight.weight;
                        }
                        return influence > .5f;
                    }
                    if (vertices.Length > 0 && vertices.All(DrivesVertex)) drivers.Add((candidate, root));
                }
            }
            if (drivers.Count != 1)
                throw new InvalidOperationException("各帧交面无法唯一定位到一条衣装动骨。可选中一条骨链重新取样，或在原预览手动复核。");
            var driver = drivers[0];
            var animator = avatar.GetComponent<Animator>();
            if (!animator || !animator.isHuman) throw new InvalidOperationException("目标没有可定位的四肢人形骨。");
            Transform mount = null;
            Transform endpoint = null;
            for (var node = driver.root.parent; node && !mount; node = node.parent)
            {
                var target = parentSource(node);
                if (!target) target = node;
                foreach (var (start, end) in Limbs)
                {
                    if (animator.GetBoneTransform(start) != target) continue;
                    var next = animator.GetBoneTransform(end);
                    if (!next || !next.IsChildOf(target)) continue;
                    mount = target;
                    endpoint = next;
                    break;
                }
            }
            if (!mount) throw new InvalidOperationException("衣装动骨没有可唯一核对的四肢挂点。请在预览定位该链。");

            var chainPath = AnimationUtility.CalculateTransformPath(driver.component.transform, avatar.transform);
            var rootPath = AnimationUtility.CalculateTransformPath(driver.root, avatar.transform);
            var points = contact.Samples.Select(s => s.WorldPoint).ToArray();
            var leftHand = animator.GetBoneTransform(HumanBodyBones.LeftHand);
            var rightHand = animator.GetBoneTransform(HumanBodyBones.RightHand);
            var hand = mount == leftHand || mount == rightHand ? mount : endpoint == leftHand || endpoint == rightHand ? endpoint : null;
            if (hand)
            {
                var finger = animator.GetBoneTransform(hand == leftHand ? HumanBodyBones.LeftMiddleProximal : HumanBodyBones.RightMiddleProximal);
                if (finger && finger.IsChildOf(hand) && UniformScale(hand))
                {
                    float palmRadius = PalmRadius(points, hand.position, finger.position - hand.position);
                    if (palmRadius > 0f)
                        return new AuthorFitContactCollider(chainPath, rootPath, hand, finger, avatar.transform, palmRadius, palm: true);
                }
                if (hand == mount) throw new InvalidOperationException("交线和手掌骨段无法匹配，请在预览手动复核该挂点。");
            }
            if (!UniformScale(mount))
                throw new InvalidOperationException("目标关节的缩放会改变胶囊形状。请在 Inspector 调整碰撞体。");
            var length = Vector3.Distance(mount.position, endpoint.position);
            if (!(length > 1e-4f)) throw new InvalidOperationException("四肢骨段长度不足，无法量取碰撞体。");
            var axis = (endpoint.position - mount.position) / length;
            var side = Vector3.ProjectOnPlane(body.transform.forward, axis).normalized;
            if (side == Vector3.zero) side = Vector3.ProjectOnPlane(body.transform.right, axis).normalized;
            var normal = Vector3.Cross(side, axis);
            var baked = new Mesh();
            float radius;
            try
            {
                body.BakeMesh(baked, false);
                var verticesInSegment = baked.vertices.Select(v =>
                {
                    var point = body.localToWorldMatrix.MultiplyPoint3x4(v) - mount.position;
                    return new Vector3(Vector3.Dot(point, side), Vector3.Dot(point, axis), Vector3.Dot(point, normal));
                }).ToArray();
                var slices = AuthorGenericFit.TraceSections(verticesInSegment, baked.triangles, length)
                    .Where(s => s.X.Diameter > 0 && s.Z.Diameter > 0).ToArray();
                if (slices.Length < 3)
                    throw new InvalidOperationException("当前形态的身体表面缺少完整截面，胶囊需手动确定大小。");
                radius = slices.Min(s => Mathf.Min(s.X.Diameter, s.Z.Diameter)) * .5f;
            }
            finally { Object.DestroyImmediate(baked); }

            bool NearSegment(AuthorSurfaceIntersection.Sample sample)
            {
                var delta = sample.WorldPoint - mount.position;
                float offset = Vector3.Dot(delta, axis);
                return offset >= .12f * length && offset <= length + 2 * radius &&
                    Vector3.ProjectOnPlane(delta, axis).sqrMagnitude <= 4 * radius * radius;
            }
            if (!(radius > 0) || !contact.Samples.All(NearSegment))
                throw new InvalidOperationException("交线超出当前四肢挂点的覆盖范围，请手动复核碰撞位置。");

            return new AuthorFitContactCollider(chainPath, rootPath, mount, endpoint, avatar.transform, radius);
        }

        static bool UniformScale(Transform bone)
        {
            var scale = bone.lossyScale;
            return scale.x > 0 && Mathf.Abs(scale.x - scale.y) <= .005f * scale.x &&
                Mathf.Abs(scale.x - scale.z) <= .005f * scale.x;
        }

        internal static float PalmRadius(Vector3[] skinContacts, Vector3 wrist, Vector3 palm)
        {
            float length = palm.magnitude;
            if (!(length > 1e-4f) || skinContacts.Length == 0) return 0f;
            var axis = palm / length;
            float radius = 0f;
            foreach (var hit in skinContacts)
            {
                var offset = hit - wrist;
                float along = Vector3.Dot(offset, axis) / length;
                float across = Vector3.ProjectOnPlane(offset, axis).magnitude;
                if (!(along >= .15f && along <= 1.05f && across <= .6f * length)) return 0f;
                radius = Mathf.Max(radius, across);
            }
            // Limit the isotropic capsule to the scale of the palm. Recheck the actual shape in the solver.
            return Mathf.Clamp(radius, .2f * length, .55f * length);
        }

        static Transform RootOf(Component component)
        {
            using (var serialized = new SerializedObject(component))
            {
                var prop = serialized.FindProperty("rootTransform");
                if (prop == null) throw new InvalidOperationException("无法核对当前 SDK 动骨根。");
                return prop.objectReferenceValue is Transform root && root ? root : component.transform;
            }
        }

        static Transform At(Transform avatar, string path)
        {
            var hits = AuthorReviewLocations.Find(avatar, path, out var match);
            if (match != ReviewLocationMatch.Exact)
                throw new InvalidOperationException("构建前后无法唯一对应 " + path + "，请直接打开候选手动处理。");
            return hits[0];
        }

        internal Transform Driver(GameObject preview) => At(preview.transform, drivenRootPath);

        internal void Apply(GameObject clone)
        {
            if (EditorUtility.IsPersistent(clone) || !EditorSceneManager.IsPreviewScene(clone.scene))
                throw new InvalidOperationException("贴体胶囊只在工作台的副本上试测。");
            var componentHost = At(clone.transform, chainPath);
            var drivingRoot = At(clone.transform, drivenRootPath);
            var candidates = componentHost.GetComponents(WorkbenchGesturePreview.FindType(BoneType))
                .Where(c => RootOf(c) == drivingRoot).ToArray();
            if (candidates.Length != 1) throw new InvalidOperationException("动骨身份有歧义，已有候选可继续使用。");
            var joint = At(clone.transform, mountPath);
            using (var driver = new SerializedObject(candidates[0]))
            {
                var colliders = driver.FindProperty("colliders");
                if (colliders == null || !colliders.isArray) throw new InvalidOperationException("SDK 无法读取局部碰撞列表。");
                var node = new GameObject(GameObjectUtility.GetUniqueNameForSibling(joint, ColliderName));
                SceneManager.MoveGameObjectToScene(node, clone.scene);
                node.transform.SetParent(joint, false);
                try
                {
                    var native = node.AddComponent(WorkbenchGesturePreview.FindType(ColliderType));
                    using (var data = new SerializedObject(native))
                    {
                        var type = data.FindProperty("shapeType");
                        int capsule = Array.IndexOf(type.enumNames, "Capsule");
                        if (capsule < 0) throw new InvalidOperationException("SDK 没有胶囊碰撞形状。");
                        type.enumValueIndex = capsule;
                        data.FindProperty("radius").floatValue = radius;
                        data.FindProperty("height").floatValue = height;
                        data.FindProperty("position").vector3Value = center;
                        data.FindProperty("rotation").quaternionValue = rotation;
                        data.FindProperty("insideBounds").boolValue = false;
                        data.FindProperty("bonesAsSpheres").boolValue = false;
                        var global = data.FindProperty("globalCollisionFlags");
                        if (global != null) global.intValue = 0;
                        data.ApplyModifiedPropertiesWithoutUndo();
                    }
                    int index = colliders.arraySize;
                    colliders.InsertArrayElementAtIndex(index);
                    colliders.GetArrayElementAtIndex(index).objectReferenceValue = native;
                    driver.ApplyModifiedPropertiesWithoutUndo();
                }
                catch { Object.DestroyImmediate(node); throw; }
            }
        }

        internal static bool Improved(long[] before, long[] after, int movingBefore, int movingAfter) =>
            before.Length == after.Length && movingBefore > 0 && movingAfter >= movingBefore &&
            Preserves(before, after) && after.Sum() < before.Sum();

        internal static bool Preserves(long[] before, long[] after) =>
            before.Length == after.Length && !after.Where((n, i) => n > before[i]).Any();

        internal GameObject SaveVariant(GameObject source, AuthorGarmentFitBuild.FitReport basis, string summary) =>
            AuthorFitVariant.Save(source, basis, "ColliderTrial", Apply,
                Description + "。动骨试测 " + summary + "。请重开候选检查其他姿势。");
    }
}
