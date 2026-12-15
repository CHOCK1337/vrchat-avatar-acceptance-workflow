using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorGenericFit
    {
        private sealed class Segment
        {
            internal Vector3 SourceOrigin, TargetOrigin;
            internal Quaternion SourceAxes, TargetAxes;
            internal float SourceLength, TargetLength, Width, Depth;
            internal Vector2 CenterStart, CenterRise;
            internal bool Measurable;
            internal Matrix4x4 Map
            {
                get
                {
                    var section = Matrix4x4.Scale(new Vector3(Width, TargetLength / SourceLength, Depth));
                    section.m01 = CenterRise.x / SourceLength;
                    section.m21 = CenterRise.y / SourceLength;
                    section.m03 = CenterStart.x;
                    section.m23 = CenterStart.y;
                    return Matrix4x4.TRS(TargetOrigin, TargetAxes, Vector3.one) * section *
                        Matrix4x4.TRS(SourceOrigin, SourceAxes, Vector3.one).inverse;
                }
            }
        }

        private static Dictionary<HumanBodyBones,Segment> MakeSegments(Rig src,Rig dst)
        {
            var result = new Dictionary<HumanBodyBones,Segment>();
            var upS = src.Point(HumanBodyBones.Head) - src.Point(HumanBodyBones.Hips);
            var upT = dst.Point(HumanBodyBones.Head) - dst.Point(HumanBodyBones.Hips);
            var rightS = src.Point(HumanBodyBones.RightUpperArm) - src.Point(HumanBodyBones.LeftUpperArm);
            var rightT = dst.Point(HumanBodyBones.RightUpperArm) - dst.Point(HumanBodyBones.LeftUpperArm);
            var hipsS = src.Point(HumanBodyBones.RightUpperLeg) - src.Point(HumanBodyBones.LeftUpperLeg);
            var hipsT = dst.Point(HumanBodyBones.RightUpperLeg) - dst.Point(HumanBodyBones.LeftUpperLeg);
            var frontS = Vector3.Cross(rightS.normalized,upS.normalized).normalized;
            var frontT = Vector3.Cross(rightT.normalized,upT.normalized).normalized;
            if(frontS.sqrMagnitude<.5f || frontT.sqrMagnitude<.5f || hipsS.sqrMagnitude==0 || hipsT.sqrMagnitude==0)
                throw new ReviewException("肩、胯、头部的人形标记不足以建立可用的身体坐标，请检查休止姿势。");
            var radial = Mathf.Sqrt((rightT.magnitude/rightS.magnitude)*(hipsT.magnitude/hipsS.magnitude));
            var upRatio=upT.magnitude/upS.magnitude;
            foreach(var entry in src.Human)
            {
                var role=entry.Key;
                if(!dst.Human.ContainsKey(role)) continue;
                var originS=src.Point(role);
                var originT=dst.Point(role);
                var directionS=Vector3.zero;
                var directionT=Vector3.zero;
                foreach(var child in PreferredChildren(role))
                {
                    if(!src.Human.ContainsKey(child) || !dst.Human.ContainsKey(child)) continue;
                    directionS=src.Point(child)-originS; directionT=dst.Point(child)-originT;
                    if(directionS.sqrMagnitude>0 && directionT.sqrMagnitude>0) break;
                }
                bool measurable = directionS.sqrMagnitude > 0 && directionT.sqrMagnitude > 0;
                if(!measurable)
                {
                    for(var p=entry.Value.parent;p && p!=src.Transform;p=p.parent)
                    {
                        HumanBodyBones nearest;
                        try { nearest=src.Nearest(p); }
                        catch(ReviewException) { break; }
                        if(!dst.Human.ContainsKey(nearest)) continue;
                        directionS=originS-src.Point(nearest); directionT=originT-dst.Point(nearest);
                        if(directionS.sqrMagnitude>0 && directionT.sqrMagnitude>0) break;
                    }
                }
                if(directionS.sqrMagnitude==0 || directionT.sqrMagnitude==0) continue;
                var axisS=directionS.normalized; var axisT=directionT.normalized;
                // Choose the same anatomical reference on both avatars, avoiding a near-parallel projection.
                var refS=frontS; var refT=frontT;
                if(Mathf.Min(Vector3.ProjectOnPlane(refS,axisS).sqrMagnitude,Vector3.ProjectOnPlane(refT,axisT).sqrMagnitude)<.04f)
                {refS=upS.normalized; refT=upT.normalized;}
                if(Mathf.Min(Vector3.ProjectOnPlane(refS,axisS).sqrMagnitude,Vector3.ProjectOnPlane(refT,axisT).sqrMagnitude)<.04f)
                {refS=rightS.normalized; refT=rightT.normalized;}
                result.Add(role,new Segment {SourceOrigin=originS, TargetOrigin=originT,
                    SourceAxes=Quaternion.LookRotation(Vector3.ProjectOnPlane(refS,axisS),axisS),
                    TargetAxes=Quaternion.LookRotation(Vector3.ProjectOnPlane(refT,axisT),axisT),
                    SourceLength=directionS.magnitude,TargetLength=directionT.magnitude,Measurable=measurable,
                    Width=radial,Depth=Mathf.Sqrt(radial*upRatio)});
            }
            return result;
        }

        private static IEnumerable<HumanBodyBones> PreferredChildren(HumanBodyBones role)
        {
            switch(role)
            {
                case HumanBodyBones.Hips: yield return HumanBodyBones.Spine; break;
                case HumanBodyBones.Spine: yield return HumanBodyBones.Chest; yield return HumanBodyBones.UpperChest; yield return HumanBodyBones.Neck; break;
                case HumanBodyBones.Chest: yield return HumanBodyBones.UpperChest; yield return HumanBodyBones.Neck; yield return HumanBodyBones.Head; break;
                case HumanBodyBones.UpperChest: yield return HumanBodyBones.Neck; yield return HumanBodyBones.Head; break;
                case HumanBodyBones.Neck: yield return HumanBodyBones.Head; break;
                case HumanBodyBones.LeftShoulder: yield return HumanBodyBones.LeftUpperArm; break;
                case HumanBodyBones.RightShoulder: yield return HumanBodyBones.RightUpperArm; break;
                case HumanBodyBones.LeftUpperArm: yield return HumanBodyBones.LeftLowerArm; break;
                case HumanBodyBones.RightUpperArm: yield return HumanBodyBones.RightLowerArm; break;
                case HumanBodyBones.LeftLowerArm: yield return HumanBodyBones.LeftHand; break;
                case HumanBodyBones.RightLowerArm: yield return HumanBodyBones.RightHand; break;
                case HumanBodyBones.LeftHand: yield return HumanBodyBones.LeftMiddleProximal; break;
                case HumanBodyBones.RightHand: yield return HumanBodyBones.RightMiddleProximal; break;
                case HumanBodyBones.LeftUpperLeg: yield return HumanBodyBones.LeftLowerLeg; break;
                case HumanBodyBones.RightUpperLeg: yield return HumanBodyBones.RightLowerLeg; break;
                case HumanBodyBones.LeftLowerLeg: yield return HumanBodyBones.LeftFoot; break;
                case HumanBodyBones.RightLowerLeg: yield return HumanBodyBones.RightFoot; break;
                case HumanBodyBones.LeftFoot: yield return HumanBodyBones.LeftToes; break;
                case HumanBodyBones.RightFoot: yield return HumanBodyBones.RightToes; break;
                default:
                    var id=(int)role;
                    if(id>=(int)HumanBodyBones.LeftThumbProximal && id<=(int)HumanBodyBones.RightLittleDistal &&
                       (id-(int)HumanBodyBones.LeftThumbProximal)%3!=2) yield return (HumanBodyBones)(id+1);
                    break;
            }
        }

    }
}
