using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorToeCoverageGeometry
    {
        private const int LaneCount=33;

        private sealed class CavityRow
        {
            internal float Z, StartX, StepX;
            internal CrossSection Body;
            internal int First, Last;
            internal readonly float[] Floor=new float[LaneCount], Ceiling=new float[LaneCount];
            internal float Left => StartX + (First+.7f)*StepX;
            internal float Right => StartX + (Last-.7f)*StepX;

            internal void Heights(float x,out float floor,out float top)
            {
                float index=Mathf.Clamp((x-StartX)/StepX,First,Last);
                int a=Mathf.FloorToInt(index), b=Mathf.Min(a+1,Last);
                floor=Mathf.Lerp(Floor[a],Floor[b],index-a);
                top=Mathf.Lerp(Ceiling[a],Ceiling[b],index-a);
            }
        }

        private static CavityRow MakeRow(Vector3[] shoe,int[] faces,RoofSlice slice,float length)
        {
            var sec=slice.Section;
            if(!sec.Valid || sec.XMax-sec.XMin<.025f*length || sec.Top-sec.Floor<.012f*length) return null;
            var row=new CavityRow {Z=slice.Z,Body=sec,StartX=sec.XMin-.17f*length,
                StepX=(sec.XMax-sec.XMin+.34f*length)/(LaneCount-1)};
            int bestStart=-1,bestEnd=-1,run=-1;
            float center=(sec.XMin+sec.XMax)*.5f;
            for(int i=0;i<=LaneCount;i++)
            {
                bool valid=false;
                if(i<LaneCount)
                {
                    float x=row.StartX+row.StepX*i;
                    var hit=Column(shoe,faces,x,slice.Z,length);
                    float top=hit.Top, floor=hit.Second;
                    if(hit.Count>=4 && top-floor<.045f*length) {top=hit.Second;floor=hit.Third;}
                    // Inside a real toe box the upper roof and inner sole are distinct, with an outsole below both.
                    valid=hit.Count>=3 && floor-hit.Bottom>.012f*length &&
                        top-floor>Mathf.Max(.045f*length,(sec.Top-sec.Floor)*.24f) && top<=sec.Top+.45f*length &&
                        top>=sec.Floor-.21f*length;
                    if(valid)
                    {
                        row.Floor[i]=floor;
                        row.Ceiling[i]=top;
                        if(run<0) run=i;
                    }
                }
                if(valid || run<0) continue;
                float a=row.StartX+row.StepX*run,b=row.StartX+row.StepX*(i-1);
                float width=sec.XMax-sec.XMin;
                if(b-a>width*.60f && a<center-width*.12f && b>center+width*.12f && i-run>=4)
                {bestStart=run;bestEnd=i-1;}
                run=-1;
            }
            if(bestStart<0) return null;
            row.First=bestStart;row.Last=bestEnd;
            return row;
        }

        private static (CavityRow a,CavityRow b,float t) At(List<CavityRow> rows,float z)
        {
            if(z<=rows[0].Z) return (rows[0],rows[0],0);
            for(int i=1;i<rows.Count;i++)
                if(z<=rows[i].Z) return (rows[i-1],rows[i],Mathf.InverseLerp(rows[i-1].Z,rows[i].Z,z));
            return (rows[rows.Count-1],rows[rows.Count-1],0);
        }

        // Fit one positive affine transform over the complete toe box. Independently clamping
        // each toe to each sampled lane can wrinkle nail edges or reverse small sock triangles.
        private struct Limit
        {
            internal float Input, Low, High, Z;
            internal Limit(float input,float low,float high,float z=0) {Input=input; Low=low; High=high; Z=z;}
        }

        private static (float scale,float offset,float slope) FitAxis(List<Limit> limits,string axis,float preferredSlope=0,bool fitSlope=false)
        {
            (float lo,float hi) Range(float scale,float slope)
            {
                float lo=float.NegativeInfinity, hi=float.PositiveInfinity;
                foreach(var s in limits)
                {
                    lo=Mathf.Max(lo,s.Low-scale*s.Input-slope*s.Z);
                    hi=Mathf.Min(hi,s.High-scale*s.Input-slope*s.Z);
                }
                return (lo,hi);
            }
            (float lo,float hi,float slope) Best(float scale)
            {
                var r=Range(scale,preferredSlope);
                if(!fitSlope || r.lo<=r.hi) return (r.lo,r.hi,preferredSlope);
                // Max(lower bound) - min(upper bound) is a convex function of the lengthwise
                // tilt. Keep all toe samples in the measured box, including thin sock seams.
                float lower=-2, upper=2;
                for(int i=0;i<22;i++)
                {
                    float a=Mathf.Lerp(lower,upper,1f/3), b=Mathf.Lerp(lower,upper,2f/3);
                    var at=Range(scale,a);var bt=Range(scale,b);
                    if(at.lo-at.hi<bt.lo-bt.hi) upper=b;else lower=a;
                }
                float slope=(lower+upper)*.5f;
                r=Range(scale,slope);
                return (r.lo,r.hi,slope);
            }
            // Search positive scales. The feasible set is an interval, which need not include zero.
            float upper=1;
            for(int i=0;i<=32;i++)
            {
                float scale=1-i*.025f;
                var r=Best(scale);
                if(r.lo>r.hi) {upper=scale; continue;}
                for(int n=0;n<12;n++)
                {
                    float mid=(scale+upper)*.5f;
                    var at=Best(mid);
                    if(at.lo<=at.hi) scale=mid; else upper=mid;
                }
                r=Best(scale);
                return (scale,Mathf.Clamp(0,r.lo,r.hi),r.slope);
            }
            throw new InvalidOperationException("鞋腔的"+axis+"不足以保留连续的脚趾形态，请调整鞋码、鞋姿或选择本体原有脚型。");
        }

        private static Side FitCavity(Frame frame,Vector3[] skin,int[] skinFaces,bool[] eligible,Vector3[] shoe,
            int[] shoeFaces,float bias,bool[] marked,Vector3[] deltas,RoofSlice[] probes,int first,int last,float end)
        {
            float length=frame.Length;
            var rows=new List<CavityRow>();
            for(int i=first;i<=last;i++)
            {
                var row=MakeRow(shoe,shoeFaces,probes[i],length);
                if(row!=null) rows.Add(row);
                else if(rows.Count>0 && probes[i].Z<end-.19f*length) rows.Clear();
            }
            if(rows.Count<3 || rows[rows.Count-1].Z-rows[0].Z<.16f*length)
                throw new InvalidOperationException("无法沿鞋尖测得连续的鞋内底和上盖，无法安全压入前足。");
            float mouth=rows[0].Z, tip=rows[rows.Count-1].Z-.025f*length;
            if(end-tip>.30f*length)
                throw new InvalidOperationException("脚趾超出可测量鞋腔过多，请先调整鞋码或鞋尖几何。");
            float start=Mathf.Max(.62f*length,mouth+length*(bias-.26f));
            float complete=mouth+length*(bias+.085f);
            if(complete>=tip || end-start<=0 || tip-start <= (end-start)*.55f)
                throw new InvalidOperationException("鞋口微调后，可用鞋腔过短，请缩小偏移或手工调整。");
            float TargetZ(float z) => start+(z-start)*(tip-start)/(end-start);
            var horizontal=new List<Limit>();
            var distal=new List<int>();
            for(int i=0;i<skin.Length;i++)
            {
                var p=skin[i];
                if(!eligible[i] || p.z<complete || p.z>end) continue;
                var (a,b,t)=At(rows,TargetZ(p.z));
                float lo=Mathf.Lerp(a.Left,b.Left,t),hi=Mathf.Lerp(a.Right,b.Right,t);
                float pad=(hi-lo)*.055f;
                horizontal.Add(new Limit(p.x,lo+pad,hi-pad));
                distal.Add(i);
            }
            if(distal.Count<3) throw new InvalidOperationException("足尖没有足够的受权顶点可与鞋腔对齐。");
            var xFit=FitAxis(horizontal,"宽度");

            // Follow the lengthwise slope of the shoe interior. Use its central lanes so
            // seams and decorations at either side cannot twist the toes around the axis.
            float zMean=0, yMean=0;
            var heights=new float[rows.Count];
            for(int i=0;i<rows.Count;i++)
            {
                var row=rows[i];
                var centerHeights=new float[5];
                for(int j=0;j<centerHeights.Length;j++)
                {
                    row.Heights(Mathf.Lerp(row.Left,row.Right,.30f+.10f*j),out var f,out var h);
                    centerHeights[j]=(f+h)*.5f;
                }
                Array.Sort(centerHeights);
                heights[i]=centerHeights[2];
                zMean+=row.Z; yMean+=heights[i];
            }
            zMean/=rows.Count; yMean/=rows.Count;
            float cov=0, variance=0;
            for(int i=0;i<rows.Count;i++)
            {
                float dz=rows[i].Z-zMean;
                cov+=dz*(heights[i]-yMean);variance+=dz*dz;
            }
            var yLimits=new List<Limit>();
            float slope=cov/variance;
            // Skin itself may already follow a similar slope. Fit the residual slope using
            // distal extrema instead of adding the shoe's entire inclination to both.
            float bodySlope=0;
            for(int i=0;i<rows.Count;i++){
                var b=rows[i].Body;
                bodySlope+=(rows[i].Z-zMean)*((b.Floor+b.Top)*.5f);
            }
            slope-=bodySlope/variance;
            foreach(var i in distal)
            {
                var p=skin[i];float z=TargetZ(p.z);
                var (a,b,t)=At(rows,z);
                float x=p.x*xFit.scale+xFit.offset;
                a.Heights(x,out float af,out float ah); b.Heights(x,out float bf,out float bh);
                float floor=Mathf.Lerp(af,bf,t), roof=Mathf.Lerp(ah,bh,t);
                float pad=(roof-floor)*.065f;
                yLimits.Add(new Limit(p.y,floor+pad,roof-pad,z-mouth));
            }
            var yFit=FitAxis(yLimits,"高度",slope,true);
            var side=new Side {Opening=start,ToeEnd=end,FootLength=length,OpeningWorld=frame.Ankle+frame.Forward*start,
                ToeEndWorld=frame.Ankle+frame.Forward*end};
            var field=new Vector3[skin.Length];
            for(int v=0;v<skin.Length;v++)
            {
                var p=skin[v];
                if(!eligible[v] || p.z<=start || p.z>end) continue;
                float newZ=TargetZ(p.z);
                float x=p.x*xFit.scale+xFit.offset;
                float y=p.y*yFit.scale+yFit.offset+yFit.slope*(newZ-mouth);
                float blend=Mathf.SmoothStep(0,1,Mathf.InverseLerp(start,complete,p.z));
                var delta=new Vector3(x-p.x,y-p.y,newZ-p.z)*blend;
                if(delta.magnitude>.72f*length)
                    throw new InvalidOperationException("所需前足位移过大，请先调整鞋底、鞋码或休止姿势。");
                if(delta.sqrMagnitude<=length*length*1e-12f) continue;
                marked[v]=true;
                field[v]=delta;
                side.MarkedVertices++;
            }
            PreserveThinFaces(skin,skinFaces,eligible,field,length);
            for(int v=0;deltas!=null && v<skin.Length;v++)
            {
                if(!eligible[v] || !marked[v]) continue;
                var delta=field[v];
                deltas[v]=frame.Right*delta.x+frame.Up*delta.y+frame.Forward*delta.z;
            }
            for(int i=0;i<skinFaces.Length;i+=3)
                if(marked[skinFaces[i]] || marked[skinFaces[i+1]] || marked[skinFaces[i+2]]) side.Triangles++;
            if(side.Triangles==0) throw new InvalidOperationException("鞋腔内没有可调整的受权足部面。");
            return side;
        }

        // Sparse sock meshes often contain a nearly collinear edge across the shoe mouth.
        // Restore a small positive projected area with a local, minimum-displacement correction.
        internal static void PreserveThinFaces(Vector3[] positions,int[] triangles,bool[] eligible,Vector3[] field,float length)
        {
            var changed=new Dictionary<int,Vector3>();
            var coincident=new Dictionary<Vector3,List<int>>();
            for(int v=0;v<positions.Length;v++)
            {
                if(!eligible[v] || field[v].Equals(Vector3.zero)) continue;
                if(!coincident.TryGetValue(positions[v],out var group))
                    coincident.Add(positions[v],group=new List<int>());
                group.Add(v);
            }
            for(int pass=0;pass<6;pass++)
            {
                bool any=false;
                for(int k=0;k<triangles.Length;k+=3)
                {
                    int a=triangles[k],b=triangles[k+1],c=triangles[k+2];
                    if(field[a].Equals(Vector3.zero) && field[b].Equals(Vector3.zero) && field[c].Equals(Vector3.zero)) continue;
                    var ab=positions[b]-positions[a];var ac=positions[c]-positions[a];
                    var de=field[b]-field[a];var df=field[c]-field[a];
                    var n=Vector3.Cross(ab,ac);
                    double size=n.sqrMagnitude;
                    if(size==0) continue;
                    double d=Vector3.Dot(n,Vector3.Cross(ab,df)+Vector3.Cross(de,ac))/size;
                    double q=Vector3.Dot(n,Vector3.Cross(de,df))/size;
                    double t=q>0?Math.Max(0,Math.Min(1,-d/(2*q))):(d+q<0?1:0);
                    if(1+t*(d+t*q)>.025) continue;
                    float longest=Mathf.Max(ab.sqrMagnitude,ac.sqrMagnitude,(ac-ab).sqrMagnitude);
                    if(size>longest*longest*.02 || t<.001) continue;
                    var normal=n/Mathf.Sqrt((float)size);
                    var atA=positions[a]+field[a]*(float)t;
                    var atB=positions[b]+field[b]*(float)t;
                    var atC=positions[c]+field[c]*(float)t;
                    var ga=coincident.ContainsKey(positions[a])?Vector3.Cross(atB-atC,normal):Vector3.zero;
                    var gb=coincident.ContainsKey(positions[b])?Vector3.Cross(atC-atA,normal):Vector3.zero;
                    var gc=coincident.ContainsKey(positions[c])?Vector3.Cross(atA-atB,normal):Vector3.zero;
                    float sum=ga.sqrMagnitude+gb.sqrMagnitude+gc.sqrMagnitude;
                    if(sum<=0) continue;
                    float amount=(.10f*Mathf.Sqrt((float)size)-Vector3.Dot(normal,Vector3.Cross(atB-atA,atC-atA)))/(sum*(float)t);
                    bool Nudge(int vertex,Vector3 grad)
                    {
                        if(grad.Equals(Vector3.zero)) return false;
                        var adjusted=field[vertex]+grad*amount;
                        if(!changed.TryGetValue(vertex,out var initial)) initial=field[vertex];
                        if((adjusted-initial).sqrMagnitude>length*length*.0064f) return false;
                        foreach(var v in coincident[positions[vertex]])
                        {
                            if(!changed.ContainsKey(v)) changed[v]=field[v];
                            field[v]=adjusted;
                        }
                        return true;
                    }
                    Nudge(a,ga); Nudge(b,gb); Nudge(c,gc);
                    any=true;
                }
                if(!any) return;
            }
        }

        private static void ToMeshDeltas(SkinnedMeshRenderer skin,Result data)
        {
            var mesh=skin.sharedMesh;
            var weights=mesh.GetAllBoneWeights();var counts=mesh.GetBonesPerVertex();
            var bones=skin.bones;var bind=mesh.bindposes;
            if(bones.Length!=bind.Length) throw new InvalidOperationException("足部骨与绑定矩阵数量不同。");
            var matrices=new Matrix4x4[bones.Length];
            for(int i=0;i<bones.Length;i++) if(bones[i]) matrices[i]=bones[i].localToWorldMatrix*bind[i];
            int cursor=0;
            for(int i=0;i<counts.Length;i++)
            {
                int end=cursor+counts[i];
                if(!data.Marked[i]) {cursor=end;continue;}
                var map=Matrix4x4.zero;
                float total=0;
                for(;cursor<end;cursor++)
                {
                    var w=weights[cursor]; if(w.weight<=0) continue;
                    total+=w.weight;
                    var m=matrices[w.boneIndex];
                    for(int r=0;r<3;r++) for(int c=0;c<3;c++) map[r,c]+=m[r,c]*w.weight;
                }
                map.m33=1;
                double norms=(double)((Vector3)map.GetColumn(0)).magnitude*((Vector3)map.GetColumn(1)).magnitude*((Vector3)map.GetColumn(2)).magnitude;
                if(total<=0 || !Finite(map.determinant) || Math.Abs(map.determinant)<=1e-7*norms)
                    throw new InvalidOperationException("足部权重矩阵退化，请换休止姿势后复核。");
                var moved=map.inverse.MultiplyVector(data.Deltas[i]*total);
                if(!Finite(moved.x) || !Finite(moved.y) || !Finite(moved.z)) throw new InvalidOperationException("足部形态位移无效。");
                data.Deltas[i]=moved;
            }
        }
    }
}
