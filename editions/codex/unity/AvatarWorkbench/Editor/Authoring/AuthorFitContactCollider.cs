using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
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

        readonly struct DriverAddress
        {
            internal readonly string Host, Root;
            internal DriverAddress(Component component, Transform avatar)
            {
                Host = AnimationUtility.CalculateTransformPath(component.transform, avatar);
                Root = AnimationUtility.CalculateTransformPath(RootOf(component), avatar);
            }
        }

        readonly struct Capsule
        {
            internal readonly HumanBodyBones Anchor;
            internal readonly Vector3 Center;
            internal readonly Quaternion Rotation;
            internal readonly float Radius, Height;
            internal readonly string Label;

            internal Capsule(HumanBodyBones role, Transform anchor, Transform endpoint,
                float worldRadius, float center, float length)
            {
                var segment = anchor.InverseTransformPoint(endpoint.position);
                Anchor = role;
                Radius = worldRadius / Mathf.Abs(anchor.lossyScale.x);
                Center = segment * center;
                Rotation = Quaternion.FromToRotation(Vector3.up, segment.normalized);
                Height = segment.magnitude * length + 2 * Radius;
                Label = $"{anchor.name} 半径 {1000f * worldRadius:F1} mm";
            }
        }

        readonly DriverAddress previewDriver, authoredDriver;
        readonly Capsule[] capsules;
        internal readonly string Description;
        internal readonly bool CheckNearbyLayers;

        AuthorFitContactCollider(DriverAddress preview, DriverAddress authored, Capsule[] placements, bool checkNearbyLayers)
        {
            previewDriver = preview;
            authoredDriver = authored;
            capsules = placements;
            CheckNearbyLayers = checkNearbyLayers;
            Description = $"{authored.Root.Split('/').Last()} → {string.Join("、", capsules.Select(c => c.Label))}";
        }

        internal static AuthorFitContactCollider Propose(GameObject avatar, GameObject authored, Transform outfit, SkinnedMeshRenderer cloth,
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
            var captured = frames.ToArray();
            var faces = captured.SelectMany(frame => frame.FirstContacts ??
                frame.Samples.Select(s => (s.FirstSlot, s.FirstTriangle)).ToList()).Distinct();
            var vertices = faces.SelectMany(face => triangles[face.Item1].Skip(face.Item2 * 3).Take(3)).Distinct().ToArray();
            var bones = cloth.bones;
            var spans = mesh.GetBonesPerVertex();
            var weights = mesh.GetAllBoneWeights();
            var offsets = WeightOffsets(spans);

            var drivers = new List<(Component component, bool[] slots)>();
            foreach (var candidate in avatar.GetComponentsInChildren(boneType, false))
            {
                if (!(candidate is Behaviour component) || !component.isActiveAndEnabled) continue;
                var root = RootOf(candidate);
                if (selection && !root.IsChildOf(selection) && !selection.IsChildOf(root)) continue;
                var drivenSlots = DrivenSlots(candidate, bones);
                if (drivenSlots == null) continue;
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
                if (vertices.Length > 0 && vertices.All(DrivesVertex)) drivers.Add((candidate, drivenSlots));
            }
            if (drivers.Count != 1)
                throw new InvalidOperationException("各帧交面无法唯一定位到一条衣装动骨。可选中一条骨链重新取样，或在原预览手动复核。");
            var driver = drivers[0];
            var animator = avatar.GetComponent<Animator>();
            if (!animator || !animator.isHuman) throw new InvalidOperationException("目标没有可定位的四肢人形骨。");
            var previewAddress = new DriverAddress(driver.component, avatar.transform);
            var sourceAddress = AuthoredAddress(authored, avatar, outfit, cloth, previewAddress, driver.slots);
            var attached = AtDriverAnchor(animator, RootOf(driver.component), body, contact, parentSource);
            var shapes = attached.HasValue ? new[] { attached.Value } : AtContactLimbs(animator, body, captured);
            return new AuthorFitContactCollider(previewAddress, sourceAddress, shapes, !attached.HasValue);
        }

        static Capsule? AtDriverAnchor(Animator animator, Transform root, SkinnedMeshRenderer body,
            AuthorSurfaceIntersection.Result contact, Func<Transform, Transform> parentSource)
        {
            Transform mount = null;
            Transform endpoint = null;
            HumanBodyBones role = HumanBodyBones.LastBone;
            for (var node = root.parent; node && !mount; node = node.parent)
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
                    role = start;
                    break;
                }
            }
            if (!mount || !UniformScale(mount)) return null;

            var points = contact.Samples.Select(s => s.WorldPoint).ToArray();
            var leftHand = animator.GetBoneTransform(HumanBodyBones.LeftHand);
            var rightHand = animator.GetBoneTransform(HumanBodyBones.RightHand);
            var hand = mount == leftHand || mount == rightHand ? mount : endpoint == leftHand || endpoint == rightHand ? endpoint : null;
            if (hand)
            {
                var handRole = hand == leftHand ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand;
                var finger = animator.GetBoneTransform(hand == leftHand ? HumanBodyBones.LeftMiddleProximal : HumanBodyBones.RightMiddleProximal);
                if (finger && finger.IsChildOf(hand) && UniformScale(hand))
                {
                    float palmRadius = PalmRadius(points, hand.position, finger.position - hand.position);
                    if (palmRadius > 0f)
                        return new Capsule(handRole, hand, finger, palmRadius, .5f, .5f);
                }
                if (hand == mount) return null;
            }
            var length = Vector3.Distance(mount.position, endpoint.position);
            float radius = MeasuredRadius(body, mount, endpoint);
            if (!(radius > 0f)) return null;
            var axis = (endpoint.position - mount.position) / length;
            bool NearSegment(AuthorSurfaceIntersection.Sample sample)
            {
                var delta = sample.WorldPoint - mount.position;
                float offset = Vector3.Dot(delta, axis);
                return offset >= .12f * length && offset <= length + 2 * radius &&
                    Vector3.ProjectOnPlane(delta, axis).sqrMagnitude <= 4 * radius * radius;
            }
            return contact.Samples.All(NearSegment) ? new Capsule(role, mount, endpoint, radius, .61f, .58f) : (Capsule?)null;
        }

        static float MeasuredRadius(SkinnedMeshRenderer body, Transform mount, Transform endpoint)
        {
            float length = Vector3.Distance(mount.position, endpoint.position);
            if (!(length > 1e-4f)) return 0f;
            var axis = (endpoint.position - mount.position) / length;
            var side = Vector3.ProjectOnPlane(body.transform.forward, axis).normalized;
            if (side == Vector3.zero) side = Vector3.ProjectOnPlane(body.transform.right, axis).normalized;
            var normal = Vector3.Cross(side, axis);
            var baked = new Mesh();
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
                return slices.Length < 3 ? 0f : slices.Min(s => Mathf.Min(s.X.Diameter, s.Z.Diameter)) * .5f;
            }
            finally { Object.DestroyImmediate(baked); }
        }

        static int[] WeightOffsets(NativeArray<byte> counts)
        {
            var result = new int[counts.Length];
            for (int i = 1; i < result.Length; i++) result[i] = result[i - 1] + counts[i - 1];
            return result;
        }

        static bool[] DrivenSlots(Component component, Transform[] bones)
        {
            var root = RootOf(component);
            using (var data = new SerializedObject(component))
            {
                var ignores = data.FindProperty("ignoreTransforms");
                if (ignores == null || !ignores.isArray) return null;
                var excluded = new HashSet<Transform>();
                for (int i = 0; i < ignores.arraySize; i++)
                    if (ignores.GetArrayElementAtIndex(i).objectReferenceValue is Transform node && node) excluded.Add(node);
                return Array.ConvertAll(bones, bone => {
                    for (var current = bone; current; current = current.parent)
                    {
                        if (excluded.Contains(current)) return false;
                        if (current == root) return true;
                    }
                    return false;
                });
            }
        }

        internal static Transform[] AddedContactDrivers(GameObject avatar, SkinnedMeshRenderer layer,
            IReadOnlyDictionary<(int Slot, int Triangle), long> before, IReadOnlyDictionary<(int Slot, int Triangle), long> after)
        {
            var boneType = WorkbenchGesturePreview.FindType(BoneType);
            if (boneType == null || !layer.sharedMesh || !layer.sharedMesh.isReadable) return Array.Empty<Transform>();
            var bones = layer.bones;
            var drivers = avatar.GetComponentsInChildren(boneType, false).OfType<Behaviour>()
                .Where(driver => driver.isActiveAndEnabled).ToArray();
            var owners = Enumerable.Repeat(-1, bones.Length).ToArray();
            for (int driver = 0; driver < drivers.Length; driver++)
            {
                var slots = DrivenSlots(drivers[driver], bones);
                if (slots == null) continue;
                for (int bone = 0; bone < bones.Length; bone++)
                    if (slots[bone]) owners[bone] = owners[bone] == -1 ? driver : -2;
            }
            if (!owners.Any(owner => owner >= 0)) return Array.Empty<Transform>();
            return AddedContactOwners(layer.sharedMesh, owners, drivers.Length, before, after)
                .Select(i => RootOf(drivers[i])).Distinct().ToArray();
        }

        internal static int[] AddedContactOwners(Mesh mesh, int[] owners, int driverCount,
            IReadOnlyDictionary<(int Slot, int Triangle), long> before, IReadOnlyDictionary<(int Slot, int Triangle), long> after)
        {
            var triangles = new int[mesh.subMeshCount][];
            var spans = mesh.GetBonesPerVertex();
            var offsets = WeightOffsets(spans);
            var weights = mesh.GetAllBoneWeights();
            var scores = new double[driverCount];
            long added = 0;
            foreach (var entry in after)
            {
                before.TryGetValue(entry.Key, out long previous);
                long increase = entry.Value - previous;
                if (increase <= 0) continue;
                added += increase;
                var slot = triangles[entry.Key.Slot] ??= mesh.GetTriangles(entry.Key.Slot);
                for (int corner = 0; corner < 3; corner++)
                {
                    int vertex = slot[3 * entry.Key.Triangle + corner];
                    for (int i = offsets[vertex]; i < offsets[vertex] + spans[vertex]; i++)
                    {
                        var weight = weights[i];
                        int owner = owners[weight.boneIndex];
                        if (owner >= 0) scores[owner] += increase * (double)weight.weight / 3d;
                    }
                }
            }

            // Skip ambiguous and lightly weighted chains. Existing contact contributes no votes.
            return Enumerable.Range(0, scores.Length).Where(i => scores[i] > 0 && scores[i] >= added * .20d)
                .OrderByDescending(i => scores[i]).ToArray();
        }

        static DriverAddress AuthoredAddress(GameObject source, GameObject preview, Transform outfit,
            SkinnedMeshRenderer cloth, DriverAddress built, bool[] builtSlots)
        {
            var path = AnimationUtility.CalculateTransformPath(outfit, preview.transform);
            var locations = AuthorReviewLocations.Find(source.transform, path, out var match);
            if (match != ReviewLocationMatch.Exact || locations[0] == source.transform)
                throw new InvalidOperationException("无法核对候选中的衣装根。可保留现有候选手动调整。");
            var authoredOutfit = locations[0];
            var type = WorkbenchGesturePreview.FindType(BoneType);
            var available = authoredOutfit.GetComponentsInChildren(type, true)
                .Where(c => RootOf(c).IsChildOf(authoredOutfit)).ToArray();
            var exact = available.Select(c => new DriverAddress(c, source.transform))
                .Where(address => address.Host == built.Host && address.Root == built.Root).ToArray();
            if (exact.Length == 1) return exact[0];
            var raw = AuthorGarmentFitReportReview.At(source.transform,
                AnimationUtility.CalculateTransformPath(cloth.transform, preview.transform));
            if (!raw || raw.sharedMesh != cloth.sharedMesh || raw.bones.Length != builtSlots.Length)
                throw new InvalidOperationException("构建移动了衣装动骨且改变了衣片的网格或骨骼槽，请手动核对原动骨。");

            var used = cloth.sharedMesh.GetAllBoneWeights().ToArray().Where(w => w.weight > 0f)
                .Select(w => w.boneIndex).Distinct().ToArray();
            var originalBones = raw.bones;
            // A build can move the chain out of the outfit. Compare the driven slots on
            // the same persistent mesh, independent of generated bone paths or names.
            var matches = available.Where(c => {
                var original = DrivenSlots(c, originalBones);
                return original != null && used.All(slot => original[slot] == builtSlots[slot]);
            }).ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException("构建后的动骨无法唯一对应到候选中的原衣装链。可继续查看交面并手动调整。");
            return new DriverAddress(matches[0], source.transform);
        }

        internal static HumanBodyBones ContactLimb(Transform bone, IReadOnlyDictionary<Transform, HumanBodyBones> anchors)
        {
            for (var node = bone; node; node = node.parent)
                if (anchors.TryGetValue(node, out var role))
                {
                    if (role == HumanBodyBones.LeftHand) return HumanBodyBones.LeftLowerArm;
                    if (role == HumanBodyBones.RightHand) return HumanBodyBones.RightLowerArm;
                    return role;
                }
            return HumanBodyBones.LastBone;
        }

        static Capsule[] AtContactLimbs(Animator rig, SkinnedMeshRenderer body, AuthorSurfaceIntersection.Result[] frames)
        {
            var anchors = Limbs.Select(pair => (bone: rig.GetBoneTransform(pair.start), role: pair.start))
                .Where(joint => joint.bone).GroupBy(joint => joint.bone)
                .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.First().role);
            var roles = body.bones.Select(b => ContactLimb(b, anchors)).ToArray();
            var mesh = body.sharedMesh;
            var indices = Enumerable.Range(0, mesh.subMeshCount).Select(i => mesh.GetTriangles(i)).ToArray();
            var spans = mesh.GetBonesPerVertex();
            var weights = mesh.GetAllBoneWeights();
            var offsets = WeightOffsets(spans);
            var observed = new HashSet<HumanBodyBones>();
            foreach (var face in frames.SelectMany(frame => frame.Samples)
                .Select(sample => (sample.SecondSlot, sample.SecondTriangle)).Distinct())
            {
                var influence = new float[(int)HumanBodyBones.LastBone + 1];
                for (int k = face.SecondTriangle * 3; k < face.SecondTriangle * 3 + 3; k++)
                {
                    int vertex = indices[face.SecondSlot][k];
                    for (int i = offsets[vertex]; i < offsets[vertex] + spans[vertex]; i++)
                    {
                        var weight = weights[i];
                        influence[(int)roles[weight.boneIndex]] += weight.weight;
                    }
                }
                float peak = influence.Max();
                var role = (HumanBodyBones)Array.IndexOf(influence, peak);
                if (role == HumanBodyBones.LastBone || !(peak > .5f * influence.Sum()))
                    throw new InvalidOperationException("交线涉及混合权重或无法确认的身体部位，可重放对应帧手动调整。");
                observed.Add(role);
            }
            var shapes = new List<Capsule>();
            foreach (var (start, end) in Limbs.Where(pair => observed.Contains(pair.start)))
            {
                var mount = rig.GetBoneTransform(start);
                var tip = rig.GetBoneTransform(end);
                float radius = mount && tip && tip.IsChildOf(mount) && UniformScale(mount) ? MeasuredRadius(body, mount, tip) : 0f;
                if (!(radius > 0f))
                    throw new InvalidOperationException("接触部位 " + start + " 缺少可核对的身体截面或骨段，请手动调整。");
                // Cover the distal forearm through the wrist. The cloth bone's own
                // collision radius participates in the solver during the comparison.
                shapes.Add(new Capsule(start, mount, tip, radius, .62f, .76f));
            }
            return shapes.ToArray();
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

        internal Transform Driver(GameObject preview) => At(preview.transform, previewDriver.Root);

        internal void Apply(GameObject clone) => Apply(clone, previewDriver);

        void Apply(GameObject clone, DriverAddress address)
        {
            if (EditorUtility.IsPersistent(clone) || !EditorSceneManager.IsPreviewScene(clone.scene))
                throw new InvalidOperationException("贴体胶囊只在工作台的副本上试测。");
            var componentHost = At(clone.transform, address.Host);
            var drivingRoot = At(clone.transform, address.Root);
            var candidates = componentHost.GetComponents(WorkbenchGesturePreview.FindType(BoneType))
                .Where(c => RootOf(c) == drivingRoot).ToArray();
            if (candidates.Length != 1) throw new InvalidOperationException("动骨身份有歧义，已有候选可继续使用。");
            var rig = clone.GetComponent<Animator>();
            var mounts = capsules.Select(c => rig.GetBoneTransform(c.Anchor)).ToArray();
            if (mounts.Any(m => !m || !UniformScale(m)))
                throw new InvalidOperationException("前后构建的碰撞体挂点无法对应，请手动核对目标骨。");
            using (var driver = new SerializedObject(candidates[0]))
            {
                var colliders = driver.FindProperty("colliders");
                if (colliders == null || !colliders.isArray) throw new InvalidOperationException("SDK 无法读取局部碰撞列表。");
                var added = new List<GameObject>();
                try
                {
                    for (int i = 0; i < capsules.Length; i++)
                    {
                        var joint = mounts[i];
                        var node = new GameObject(GameObjectUtility.GetUniqueNameForSibling(joint, ColliderName));
                        added.Add(node);
                        SceneManager.MoveGameObjectToScene(node, clone.scene);
                        node.transform.SetParent(joint, false);
                        var native = node.AddComponent(WorkbenchGesturePreview.FindType(ColliderType));
                        WriteCapsule(native, capsules[i]);
                        int index = colliders.arraySize;
                        colliders.InsertArrayElementAtIndex(index);
                        colliders.GetArrayElementAtIndex(index).objectReferenceValue = native;
                    }
                    driver.ApplyModifiedPropertiesWithoutUndo();
                }
                catch
                {
                    foreach (var node in added) Object.DestroyImmediate(node);
                    throw;
                }
            }
        }

        static void WriteCapsule(Component native, Capsule placement)
        {
            using (var data = new SerializedObject(native))
            {
                var type = data.FindProperty("shapeType");
                int capsule = Array.IndexOf(type.enumNames, "Capsule");
                if (capsule < 0) throw new InvalidOperationException("SDK 没有胶囊碰撞形状。");
                type.enumValueIndex = capsule;
                data.FindProperty("radius").floatValue = placement.Radius;
                data.FindProperty("height").floatValue = placement.Height;
                data.FindProperty("position").vector3Value = placement.Center;
                data.FindProperty("rotation").quaternionValue = placement.Rotation;
                data.FindProperty("insideBounds").boolValue = false;
                data.FindProperty("bonesAsSpheres").boolValue = false;
                var global = data.FindProperty("globalCollisionFlags");
                if (global != null) global.intValue = 0;
                data.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        internal static bool Improved(long[] before, long[] after, int movingBefore, int movingAfter) =>
            before.Length == after.Length && movingBefore > 0 && movingAfter >= movingBefore &&
            Preserves(before, after) && after.Sum() < before.Sum();

        internal static bool Preserves(long[] before, long[] after) =>
            before.Length == after.Length && !after.Where((n, i) => n > before[i]).Any();

        internal GameObject SaveVariant(GameObject source, AuthorGarmentFitBuild.FitReport basis, string summary, bool draft) =>
            AuthorFitVariant.SaveGeometry(source, basis, draft ? "ColliderDraft" : "ColliderTrial", (clone, _, report) => {
                Apply(clone, authoredDriver);
                if (draft) report.status = "NeedsReview";
            }, Description + "。动骨试测 " + summary + "。请重开候选检查其他姿势。");
    }
}
