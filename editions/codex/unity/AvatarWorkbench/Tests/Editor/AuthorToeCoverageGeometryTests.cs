using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorToeCoverageGeometryTests
    {
        [Test]
        public void SockInsetFitsTheMeasuredIntervalAndKeepsACoveredSectionInPlace()
        {
            var fit = AuthorToeCoverageGeometry.SockSections.InsetAxis(-.2f, .4f, -.1f, .3f, .5f);
            Assert.That(fit.x, Is.GreaterThan(0).And.LessThan(1));
            Assert.That(-.2f * fit.x + fit.y, Is.EqualTo(0).Within(1e-5));
            Assert.That(.4f * fit.x + fit.y, Is.EqualTo(.2f).Within(1e-5));

            var covered = AuthorToeCoverageGeometry.SockSections.InsetAxis(.04f, .17f, -.1f, .3f, .5f);
            Assert.That(covered, Is.EqualTo(new Vector2(1, 0)));
            var missing = AuthorToeCoverageGeometry.SockSections.InsetAxis(.04f, .17f, 0, 0, .5f);
            Assert.That(missing, Is.EqualTo(new Vector2(1, 0)));
        }

        private sealed class Surface
        {
            internal readonly List<Vector3> Points = new List<Vector3>();
            internal readonly List<int> Faces = new List<int>();

            internal void Quad(float left,float right,float back,float front,float y)
            {
                int i=Points.Count;
                Points.Add(new Vector3(left,y,back));
                Points.Add(new Vector3(left,y,front));
                Points.Add(new Vector3(right,y,back));
                Points.Add(new Vector3(right,y,front));
                Faces.AddRange(new[]{i,i+1,i+2,i+1,i+3,i+2});
            }
        }

        private static Surface Foot()
        {
            var surface=new Surface();
            for(int x=-3;x<3;x++)
                for(int z=-3;z<20;z++)
                {
                    surface.Quad(.1f*x,.1f*(x+1),.08f*z,.08f*(z+1),0);
                    surface.Quad(.1f*x,.1f*(x+1),.08f*z,.08f*(z+1),.24f);
                }
            return surface;
        }

        private static Surface Shoe(bool closed)
        {
            var surface=new Surface();
            surface.Quad(-.4f,.4f,-.3f,1.7f,-.35f);
            surface.Quad(-.4f,.4f,-.3f,1.7f,-.07f);
            surface.Quad(-.35f,.35f,.44f,.5f,.27f);
            if(closed) surface.Quad(-.255f,.255f,.93f,1.68f,.15f);
            return surface;
        }

        private static AuthorToeCoverageGeometry.Side Check(Surface foot,Surface shoe,float scale,float bias,bool[] marked,bool[] eligible,Vector3[] deltas=null)
        {
            var rotation=Quaternion.Euler(18,36,27);
            var ankle=new Vector3(2,1,-.5f);
            var frame=AuthorToeCoverageGeometry.Frame.From(ankle,ankle+rotation*Vector3.forward*scale,
                ankle+rotation*Vector3.up*scale);
            Vector3 Transform(Vector3 p) => frame.Local(ankle+rotation*p*scale);
            return AuthorToeCoverageGeometry.MeasureSide(frame,foot.Points.Select(Transform).ToArray(),foot.Faces.ToArray(),eligible,
                shoe.Points.Select(Transform).ToArray(),shoe.Faces.ToArray(),bias,marked,deltas);
        }

        [TestCase(.07f)]
        [TestCase(2.3f)]
        public void ClosedCapStaysOverTheForefootAcrossModelScales(float scale)
        {
            var foot=Foot();
            var shell=Shoe(true);
            var eligible=foot.Points.Select(p=>p.x>=-.11f).ToArray();
            var marked=new bool[foot.Points.Count];
            var deltas=new Vector3[marked.Length];
            var original=foot.Points.ToArray();
            var side=Check(foot,shell,scale,0,marked,eligible,deltas);
            Assert.That(side.Triangles,Is.GreaterThan(0));
            Assert.That(side.Opening/scale,Is.InRange(.62f,.82f));
            for(int i=0;i<marked.Length;i++)
            {
                var p=foot.Points[i];
                var localDelta=Quaternion.Inverse(Quaternion.Euler(18,36,27))*deltas[i]/scale;
                if(marked[i])
                {
                    Assert.That(eligible[i],Is.True,"不同骨权重");
                    Assert.That(p.z,Is.GreaterThan(.62f),"脚踝或后跟");
                    if(p.z>1.18f)
                    {
                        var fitted=p+localDelta;
                        Assert.That(fitted.y,Is.InRange(-.07f,.15f),"足尖在真实上盖与内底之间");
                        Assert.That(Mathf.Abs(fitted.x),Is.LessThan(.256f),"外趾收回上盖内");
                    }
                }
                else Assert.That(deltas[i],Is.EqualTo(Vector3.zero));
            }
            CollectionAssert.AreEqual(original,foot.Points);
            var less=new bool[marked.Length];
            var adjusted=Check(foot,shell,scale,.15f,less,eligible);
            Assert.That(adjusted.Triangles,Is.GreaterThan(0).And.LessThan(side.Triangles));
            for(int i=0;i<less.Length;i++) if(less[i]) Assert.That(marked[i],Is.True);
        }

        [Test]
        public void ToesProtrudingSlightlyBeyondTheShoeAreIncluded()
        {
            var foot=Foot();
            var shoe=Shoe(true);
            for(int i=0;i<shoe.Points.Count;i++)
            {
                var p=shoe.Points[i];
                if(p.z>1.55f) {p.z=1.52f;shoe.Points[i]=p;}
            }
            var marks=new bool[foot.Points.Count];var deltas=new Vector3[marks.Length];
            var side=Check(foot,shoe,1,0,marks,foot.Points.Select(_=>true).ToArray(),deltas);
            var tip=foot.Points.FindIndex(p=>p.z>1.55f);
            Assert.That(side.ToeEnd,Is.GreaterThan(1.55f));
            Assert.That(marks[tip],Is.True,"原本伸出鞋尖的点必须随前足收拢");
            var p2=foot.Points[tip]+Quaternion.Inverse(Quaternion.Euler(18,36,27))*deltas[tip];
            Assert.That(p2.z,Is.LessThan(1.52f));
        }

        [Test]
        public void APartialLipAcrossOneSideDoesNotSteerTheWholeFoot()
        {
            var foot=Foot();
            var shoe=Shoe(true);
            shoe.Quad(-.36f,.01f,.70f,.94f,.15f);
            var marks=new bool[foot.Points.Count]; var deltas=new Vector3[marks.Length];
            var side=Check(foot,shoe,1,0,marks,foot.Points.Select(_=>true).ToArray(),deltas);
            Assert.That(side.Opening,Is.GreaterThan(.65f),"单侧鞋口不应把收拢区域拉到脚踝");
            var undoRotation=Quaternion.Inverse(Quaternion.Euler(18,36,27));
            for(int i=0;i<marks.Length;i++)
                if(foot.Points[i].z>.8f)
                    Assert.That(Mathf.Abs((undoRotation*deltas[i]).x),Is.LessThan(.16f),"部分上盖不应将整只脚推往一侧");
        }

        [Test]
        public void SparseSockSeamRetainsOrientationAndLeavesProximalFootPinned()
        {
            var points=new[]{new Vector3(0,0,0),new Vector3(.015f,.002f,.4f),new Vector3(.02f,0,.7f)};
            var field=new[]{Vector3.zero,new Vector3(-.012f,.004f,0),new Vector3(0,.006f,-.02f)};
            var original=Vector3.Cross(points[1]-points[0],points[2]-points[0]);
            float Facing()
            {
                var after=Vector3.Cross(points[1]+field[1]-points[0],points[2]+field[2]-points[0]);
                return Vector3.Dot(original,after);
            }
            Assert.That(Facing(),Is.LessThan(0),"夹具需要跨鞋口的原始翻面");
            AuthorToeCoverageGeometry.PreserveThinFaces(points,new[]{0,1,2},new[]{true,true,true},field,1);
            Assert.That(Facing(),Is.GreaterThan(0));
            Assert.That(field[0],Is.EqualTo(Vector3.zero));
        }

        [Test]
        public void AThickPlatformWithAnInstepStrapDoesNotProveAClosedToe()
        {
            var foot=Foot();
            var shell=Shoe(false);
            var eligible=foot.Points.Select(p=>true).ToArray();
            var marked=new bool[eligible.Length];
            Assert.Throws<InvalidOperationException>(()=>Check(foot,shell,1,0,marked,eligible));
            Assert.That(marked.Any(m=>m),Is.False);
        }

        [Test]
        public void AToeShellBelowTheFootReportsMissingCavityEvidence()
        {
            var foot=Foot();
            var shell=new Surface();
            shell.Quad(-.4f,.4f,-.3f,1.7f,-.85f);
            shell.Quad(-.35f,.35f,.96f,1.7f,-.06f);
            var eligible=foot.Points.Select(p=>true).ToArray();
            var marked=new bool[eligible.Length];
            var ex=Assert.Throws<InvalidOperationException>(()=>Check(foot,shell,1,0,marked,eligible));
            Assert.That(ex.Message,Does.Contain("较低的鞋外壳"));
            Assert.That(marked.Any(m=>m),Is.False);
        }

        [Test]
        public void ADetachedPanelHighAboveTheFootDoesNotCountAsAToeUpper()
        {
            var foot=Foot();
            var shell=Shoe(false);
            shell.Quad(-.3f,.3f,.93f,1.7f,1.2f);
            var eligible=foot.Points.Select(p=>true).ToArray();
            Assert.Throws<InvalidOperationException>(()=>Check(foot,shell,1,0,new bool[eligible.Length],eligible));
        }

        [Test]
        public void RejectsUnconfirmedCoverageAndDegenerateJointAxes()
        {
            var ex=Assert.Throws<InvalidOperationException>(()=>AuthorToeCoverageGeometry.Measure(null,null,null,false));
            Assert.That(ex.Message,Does.Contain("封闭"));
            Assert.Throws<InvalidOperationException>(()=>AuthorToeCoverageGeometry.Frame.From(Vector3.zero,Vector3.zero,Vector3.up));
            Assert.Throws<InvalidOperationException>(()=>AuthorToeCoverageGeometry.Frame.From(Vector3.zero,Vector3.forward,Vector3.forward*2));
        }
    }
}
