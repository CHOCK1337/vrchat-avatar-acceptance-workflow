using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal sealed class AuthorHandPoses
    {
        internal const int Left = 1, Right = 2, Both = Left | Right;
        static readonly string[] Digits = { "Thumb", "Index", "Middle", "Ring", "Little" };

        readonly (Transform Bone, int Side, Quaternion Natural, Quaternion Grip)[] joints;
        internal int Sides { get; }

        AuthorHandPoses((Transform, int, Quaternion, Quaternion)[] joints, int sides)
        {
            this.joints = joints;
            Sides = sides;
        }

        internal static AuthorHandPoses Capture(Animator rig, SkinnedMeshRenderer garment)
        {
            if (!rig || !rig.isHuman || !rig.avatar) return null;
            var weighted = new HashSet<Transform>(AuthorSurfaceIntersection.WeightedBones(garment));
            var bones = Enumerable.Range((int)HumanBodyBones.LeftThumbProximal,
                    (int)HumanBodyBones.RightLittleDistal - (int)HumanBodyBones.LeftThumbProximal + 1)
                .Select(i => (Bone: rig.GetBoneTransform((HumanBodyBones)i),
                    Side: i < (int)HumanBodyBones.RightThumbProximal ? Left : Right))
                .Where(digit => digit.Bone).ToArray();
            int sides = bones.Where(digit => weighted.Contains(digit.Bone)).Aggregate(0, (mask, digit) => mask | digit.Side);
            if (sides == 0) return null;
            bones = bones.Where(digit => (digit.Side & sides) != 0).ToArray();

            // The humanoid pose solver also changes the pelvis and arm pose. Keep only its finger rotations.
            var state = rig.GetComponentsInChildren<Transform>(true)
                .Select(t => (Bone: t, Position: t.localPosition, Rotation: t.localRotation, Scale: t.localScale)).ToArray();
            var rest = bones.Select(joint => joint.Bone.localRotation).ToArray();
            var pose = new HumanPose();
            using (var solver = new HumanPoseHandler(rig.avatar, rig.transform))
            {
                solver.GetHumanPose(ref pose);
                var names = HumanTrait.MuscleName;
                for (int i = 0; i < pose.muscles.Length; i++)
                {
                    var name = names[i];
                    if (!name.EndsWith(" Stretched", StringComparison.Ordinal) ||
                        !Digits.Any(d => name.IndexOf(" " + d + " ", StringComparison.Ordinal) >= 0)) continue;
                    pose.muscles[i] = name.IndexOf(" Thumb ", StringComparison.Ordinal) >= 0 ? -.28f : -.72f;
                }
                try
                {
                    solver.SetHumanPose(ref pose);
                    var joints = bones.Select((joint, i) => (joint.Bone, joint.Side, Natural: rest[i], Grip: joint.Bone.localRotation)).ToArray();
                    int moved = joints.Where(joint => weighted.Contains(joint.Bone) && Quaternion.Angle(joint.Natural, joint.Grip) > 1f)
                        .Aggregate(0, (mask, joint) => mask | joint.Side);
                    return moved == 0 ? null : new AuthorHandPoses(joints, moved);
                }
                finally
                {
                    foreach (var entry in state)
                    {
                        entry.Bone.SetLocalPositionAndRotation(entry.Position, entry.Rotation);
                        if (!entry.Bone.localScale.Equals(entry.Scale)) entry.Bone.localScale = entry.Scale;
                    }
                }
            }
        }

        internal void Apply(int sides)
        {
            foreach (var joint in joints)
                joint.Bone.localRotation = (joint.Side & sides) != 0 ? joint.Grip : joint.Natural;
        }

        internal static string Label(int sides)
        {
            switch (sides)
            {
                case Left: return "左手握拳";
                case Right: return "右手握拳";
                case Both: return "双手握拳";
                default: return "自然手";
            }
        }
    }
}
