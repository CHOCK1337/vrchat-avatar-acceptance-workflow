using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorNativeFootPoseTests
    {
        Mesh mesh;
        readonly byte[] sides = { 1,1,1,2,2,2,0,0,0 };
        [SetUp] public void Create()
        {
            mesh = new Mesh();
            mesh.vertices = new[] { Vector3.zero,Vector3.right,Vector3.up,
                new Vector3(3,0,0),new Vector3(4,0,0),new Vector3(3,1,0),
                new Vector3(0,8,0),new Vector3(1,8,0),new Vector3(0,9,0) };
            mesh.triangles = Enumerable.Range(0,9).ToArray();
        }
        [TearDown] public void Clear() => Object.DestroyImmediate(mesh);

        [Test] public void ForefootExposureIgnoresDifferencesOutsideBodyTriangles()
        {
            var wearing = new[] { new Color32(200, 160, 140, 255), new Color32(100, 90, 80, 255), new Color32(32, 16, 0, 255) };
            var hidden = new[] { new Color32(0, 0, 0, 255), new Color32(0, 0, 0, 255), wearing[2] };
            var footprint = new[] { true, false, true };
            Assert.That(AuthorFootwearReview.VisibleBodyPixels(wearing, hidden, footprint),
                Is.EqualTo(new[] { true, false, false }));
        }

        [Test] public void ForefootRefinementRetainsAnkleAndContinuousToeOrder()
        {
            const float length = .10f;
            Vector3 Fit(Vector3 point) => point + AuthorFootwearReview.NativeForefootDelta(point, length, .76f, .71f, -.035f);
            var ankle = new Vector3(.02f, -.04f, .04f);
            Assert.That(Fit(ankle), Is.EqualTo(ankle));
            float previous = ankle.z;
            for (float z = .05f; z <= .16f; z += .001f)
            {
                var toe = Fit(new Vector3(.032f, -.043f, z));
                Assert.That(toe.z, Is.GreaterThan(previous));
                Assert.That(toe.x, Is.InRange(0f, .032f));
                previous = toe.z;
            }
        }

        [Test] public void HeelRefinementLeavesAnkleAndToesAndPreservesSoleThickness()
        {
            const float length = .10f;
            Vector3 Fit(Vector3 point) => point + AuthorFootwearReview.NativeHeelDelta(point, length, .74f, .76f);
            var ankle = new Vector3(.02f, 0f, .01f);
            var toe = new Vector3(.02f, -.04f, .10f);
            Assert.That(Fit(ankle), Is.EqualTo(ankle));
            Assert.That(Fit(toe), Is.EqualTo(toe));
            float previous = -.10f;
            for (float y = -.08f; y < -.009f; y += .001f)
            {
                var p = new Vector3(.02f, y, -.02f);
                var fitted = Fit(p);
                Assert.That(fitted.y, Is.GreaterThan(previous));
                Assert.That(fitted.y, Is.InRange(p.y, -.008f));
                Assert.That(fitted.x, Is.InRange(0f, p.x));
                Assert.That(fitted.z, Is.EqualTo(p.z));
                previous = fitted.y;
            }
            Assert.That(NativeInstep(ankle), Is.EqualTo(ankle));
            var tip = new Vector3(.02f, -.01f, .135f);
            Assert.That(NativeInstep(tip), Is.EqualTo(tip));
            Vector3 NativeInstep(Vector3 point) => point + AuthorFootwearReview.NativeInstepDelta(point, length, .64f);
            previous = -.10f;
            for (float y = -.08f; y <= .03f; y += .001f)
            {
                var fitted = NativeInstep(Fit(new Vector3(.02f, y, .06f)));
                Assert.That(fitted.y, Is.GreaterThan(previous));
                previous = fitted.y;
            }
        }

        [Test] public void UsesActualDisplacementEvenWhenNamesSuggestOtherwise()
        {
            var data = Enumerable.Range(0,9).Select(i => i<6 ? Vector3.forward : Vector3.zero).ToArray();
            mesh.AddBlendShapeFrame("Design-A",40,data,null,null);
            mesh.AddBlendShapeFrame("Design-A",100,data.Select(v => 2*v).ToArray(),null,null);
            mesh.AddBlendShapeFrame("High Heel",100,data.Select((v,i)=>i>=6?Vector3.down:Vector3.zero).ToArray(),null,null);
            var found = AuthorNativeFootPose.FindFrames(mesh,sides,AuthorMeshFold.Capture(mesh));
            Assert.AreEqual(2,found.Count);
            CollectionAssert.AreEqual(new[]{40f,100f},found.Select(x=>x.Weight));
            Assert.IsTrue(found.All(x=>x.Name=="Design-A" && x.Left && x.Right && x.Moved==6));
        }

        [Test] public void ExcludesFootRemovalAndIdentifiesOneSidedPose()
        {
            var points=mesh.vertices;
            var flat=points.Select((v,i) => i<6 ? Vector3.forward-v : Vector3.zero).ToArray();
            mesh.AddBlendShapeFrame("Drape",100,flat,null,null);
            var move=Enumerable.Range(0,9).Select(i=>i<3?Vector3.right*.2f:Vector3.zero).ToArray();
            mesh.AddBlendShapeFrame("R",100,move,null,null);
            var option = AuthorNativeFootPose.FindFrames(mesh,sides,AuthorMeshFold.Capture(mesh)).Single();
            Assert.AreEqual("R",option.Name); Assert.IsTrue(option.Left); Assert.IsFalse(option.Right);
        }
        [Test] public void ALeftShoeRejectsOppositeAndBilateralPoses()
        {
            var before=mesh.vertices;
            var left=before.Select((p,i)=>p+(sides[i]==1?Vector3.down*.03f:Vector3.zero)).ToArray();
            var right=before.Select((p,i)=>p+(sides[i]==2?Vector3.down*.03f:Vector3.zero)).ToArray();
            var both=before.Select((p,i)=>p+(sides[i]!=0?Vector3.down*.03f:Vector3.zero)).ToArray();
            void Check(byte covered,Vector3[] after) =>
                AuthorNativeFootPose.RequireSideMotion(covered,sides,before,after,Matrix4x4.identity,true);
            Assert.DoesNotThrow(()=>Check(1,left));
            Assert.Throws<System.InvalidOperationException>(()=>Check(1,right));
            Assert.Throws<System.InvalidOperationException>(()=>Check(1,both));
            Assert.DoesNotThrow(()=>Check(3,both));
            Assert.Throws<System.InvalidOperationException>(()=>Check(3,left));
            Assert.Throws<System.InvalidOperationException>(()=>
                AuthorNativeFootPose.RequireSideMotion(1,sides,before,right,Matrix4x4.identity,false));
        }

        [Test] public void FootwearSideFollowsCalfWeightsAndTheActualLaceAnchor()
        {
            var avatar = new GameObject("Avatar");
            Transform Child(Transform parent, string name)
            {
                var node = new GameObject(name).transform;
                node.SetParent(parent, false);
                return node;
            }
            try
            {
                var calves = new[] { Child(avatar.transform, "Left calf"), Child(avatar.transform, "Right calf") };
                var rightFoot = Child(calves[1], "Right foot");
                var copiedFoot = Child(avatar.transform, "Footwear anchor");
                var lace = Child(copiedFoot, "Lace");
                AuthorParentFollow.Bind(copiedFoot, rightFoot);
                var follow = new AuthorParentFollow(avatar.transform);

                Assert.That(AuthorToeCoverageGeometry.BoneSide(calves[0], calves, follow), Is.EqualTo(1));
                Assert.That(AuthorToeCoverageGeometry.BoneSide(lace, calves, follow), Is.EqualTo(2));
                Assert.That(AuthorToeCoverageGeometry.BoneSide(lace, calves, null), Is.Zero);
            }
            finally { Object.DestroyImmediate(avatar); }
        }

        [Test] public void ForefootPinsTheWholeWeldedLaceAndLeavesASeparateSoleEditable()
        {
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up,
                    Vector3.right, Vector3.up, Vector3.one,
                    Vector3.forward, Vector3.forward + Vector3.right, Vector3.forward + Vector3.up };
                mesh.triangles = new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 };
                mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
                var weights = new BoneWeight[mesh.vertexCount];
                for (int i = 0; i < weights.Length; i++) weights[i] = new BoneWeight { boneIndex0 = i == 0 ? 1 : 0, weight0 = 1 };
                mesh.boneWeights = weights;

                var pinned = AuthorFitShoeForefoot.PinIslands(mesh, mesh.vertices, mesh.triangles,
                    new[] { 0, 1, 2, 1, 2, 5, 6, 7, 8 }, new[] { false, true });
                Assert.That(pinned, Is.EqualTo(new[] { true, true, true, true, true, true, false, false, false }));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test] public void FootwearShapeChecksVisitAuthoredFramesAndRestoreOtherKeys()
        {
            var owner = new GameObject("Footwear");
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                var delta = new[] { Vector3.one, Vector3.zero, Vector3.zero };
                mesh.AddBlendShapeFrame("Lining", 40, delta, null, null);
                mesh.AddBlendShapeFrame("Lining", 100, delta, null, null);
                mesh.AddBlendShapeFrame("Buckle", 100, delta, null, null);
                var renderer = owner.AddComponent<SkinnedMeshRenderer>();
                renderer.sharedMesh = mesh;
                var initial = new[] { 40f, 0f };
                var states = AuthorFitShoeForefoot.ShapeStates(mesh, initial);

                Assert.That(states, Is.EqualTo(new[] { (-1, 0f), (0, 0f), (0, 100f), (1, 100f) }));
                AuthorFitShoeForefoot.ApplyShapeState(renderer, initial, states[3]);
                Assert.That(renderer.GetBlendShapeWeight(1), Is.EqualTo(100));
                AuthorFitShoeForefoot.ApplyShapeState(renderer, initial, states[2]);
                Assert.That(renderer.GetBlendShapeWeight(0), Is.EqualTo(100));
                Assert.That(renderer.GetBlendShapeWeight(1), Is.Zero);
                AuthorFitShoeForefoot.ApplyShapeState(renderer, initial, states[0]);
                Assert.That(renderer.GetBlendShapeWeight(0), Is.EqualTo(40));
            }
            finally
            {
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test] public void SourceShoeContactsRequireTheSameTriangleOrderEvenWhenTheFitMovedVertices()
        {
            var source = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up },
                triangles = new[] { 0, 1, 2 }
            };
            var fitted = Object.Instantiate(source);
            try
            {
                fitted.vertices = new[] { Vector3.forward, Vector3.right, Vector3.up };
                Assert.That(AuthorFitShoeForefoot.SameTriangleOrder(source, fitted), Is.True);
                fitted.triangles = new[] { 2, 1, 0 };
                Assert.That(AuthorFitShoeForefoot.SameTriangleOrder(source, fitted), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(fitted);
                Object.DestroyImmediate(source);
            }
        }

        [Test] public void ShoeRegionDistinguishesTheToeFromTheShinAndTheGap()
        {
            var left = new Vector3(-.16f, .04f, 0);
            var right = new Vector3(.16f, .04f, 0);
            AuthorToeCoverageGeometry.Frame From(Vector3 heel) => AuthorToeCoverageGeometry.Frame.From(
                heel, heel + Vector3.forward * .1f, heel + Vector3.up * .3f);
            var feet = new[] { From(left), From(right) };
            Assert.That(AuthorToeCoverageGeometry.ForefootSide(left + new Vector3(0, -.03f, .11f), feet), Is.EqualTo(1));
            Assert.That(AuthorToeCoverageGeometry.ForefootSide(right + Vector3.forward * .1f, feet), Is.EqualTo(2));
            Assert.That(AuthorToeCoverageGeometry.ForefootSide(left + Vector3.up * .15f, feet), Is.Zero);
            Assert.That(AuthorToeCoverageGeometry.ForefootSide(new Vector3(0, 0, .1f), feet), Is.Zero);
        }

        [Test] public void AOneSidedUpperMustBePhysicallyOverTheSameFootAsItsSkin()
        {
            var length=.2f;
            var ankles=new[]{new Vector3(-.18f,0,0),new Vector3(.18f,0,0)};
            var frames=ankles.Select(p=>AuthorToeCoverageGeometry.Frame.From(p,p+Vector3.forward*length,p+Vector3.up)).ToArray();
            Vector3[] Patch(Vector3 a)=>new[]{a+new Vector3(-.04f,0,.11f),a+new Vector3(.04f,0,.11f),a+new Vector3(0,0,.24f)};
            var left=Patch(ankles[0]);var right=Patch(ankles[1]);
            var tri=new[]{0,1,2};
            Assert.AreEqual(1,AuthorToeCoverageGeometry.ShoeSides(frames,left,tri,new byte[]{1,1,1}));
            Assert.Throws<System.InvalidOperationException>(()=>AuthorToeCoverageGeometry.ShoeSides(frames,left,tri,new byte[]{2,2,2}));
            Assert.AreEqual(3,AuthorToeCoverageGeometry.ShoeSides(frames,left.Concat(right).ToArray(),
                Enumerable.Range(0,6).ToArray(),new byte[]{1,1,1,2,2,2}));
        }

    }
}
