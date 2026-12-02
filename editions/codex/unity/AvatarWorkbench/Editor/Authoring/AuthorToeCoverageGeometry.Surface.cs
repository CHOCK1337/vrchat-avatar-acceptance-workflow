using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarWorkbench.Authoring
{
    internal static partial class AuthorToeCoverageGeometry
    {
        private const int SliceCount = 19;

        // Coordinates are transverse, dorsal and distal in the foot's own frame.
        private struct CrossSection
        {
            internal float XMin, XMax, Floor, Top;
            internal bool Valid;

            internal void Include(Vector3 a,Vector3 b,float z)
            {
                if ((a.z < z && b.z < z) || (a.z > z && b.z > z) || a.z == b.z) return;
                var hit=Vector3.LerpUnclamped(a,b,(z-a.z)/(b.z-a.z));
                if(!Valid) {XMin=XMax=hit.x; Floor=Top=hit.y; Valid=true;}
                else
                {
                    XMin=Mathf.Min(XMin,hit.x); XMax=Mathf.Max(XMax,hit.x);
                    Floor=Mathf.Min(Floor,hit.y); Top=Mathf.Max(Top,hit.y);
                }
            }
        }

        private struct HitColumn
        {
            internal int Count;
            internal float Top, Second, Third, Bottom;

            internal void Include(float height,float epsilon)
            {
                if(Count==0) { Count=1; Top=Bottom=height; return; }
                if(Mathf.Abs(height-Top)<=epsilon || Mathf.Abs(height-Bottom)<=epsilon ||
                    Count>=3 && Mathf.Abs(height-Second)<=epsilon) return;
                if(Count==1)
                {
                    Second=Mathf.Min(height,Top); Top=Mathf.Max(height,Top); Bottom=Second; Count=2; return;
                }
                if(Count==2) Third=Mathf.Min(Bottom,height);
                if(height>Top) {Third=Second;Second=Top;Top=height;}
                else if(height>Second) {Third=Second;Second=height;}
                else if(height>Third) Third=height;
                Bottom=Mathf.Min(Bottom,height);
                Count++;
            }

            internal bool Roof(CrossSection foot,float length,out bool layered)
            {
                var thickness=foot.Top-foot.Floor;
                if (Top > foot.Top + .45f*length)
                {
                    layered=false;
                    return false;
                }
                // An upper above the insole can still be slightly below the skin when toes visibly clip.
                // Require separately hit levels and a distinct cavity to accept this lower roof.
                layered=Count>=3 && Top-Second > length*.065f && Top >= foot.Floor-length*.15f;
                return layered || Count>=2 && Top>=foot.Floor+Mathf.Max(thickness*.48f,length*.025f);
            }
        }

        private struct RoofSlice
        {
            internal float Z;
            internal CrossSection Section;
            internal bool Covered, Layered, LowerShell;
        }

        internal static Side MeasureSide(Frame frame, Vector3[] skin,int[] skinTriangles,bool[] eligible,
            Vector3[] shoe,int[] shoeTriangles,float openingBias,bool[] marked,Vector3[] worldDeltas=null)
        {
            float length=frame.Length;
            float front=float.NegativeInfinity,shoeFront=float.NegativeInfinity;
            foreach(int v in skinTriangles) front=Mathf.Max(front,skin[v].z);
            foreach(int v in shoeTriangles) shoeFront=Mathf.Max(shoeFront,shoe[v].z);
            float end=Mathf.Min(front,shoeFront);
            if(end<ToeRegionStart*length || front-shoeFront>length*.25f || front>length*3)
                throw new InvalidOperationException("鞋尖与受权前足的轴向范围对不上，请检查鞋码、鞋的左右侧和趾骨位置。");
            var rows=new RoofSlice[SliceCount];
            float start=.35f*length, stop=start+(end-start)*.94f;
            float step=(stop-start)/(SliceCount-1);
            for(int i=0;i<rows.Length;i++)
            {
                var z=start+i*step;
                var section=Slice(skin,skinTriangles,z);
                var row=new RoofSlice {Z=z,Section=section};
                if(section.Valid && section.Top-section.Floor>length*.006f && section.XMax-section.XMin>length*.025f)
                {
                    int covered=0,layered=0,lowerShell=0;
                    for(int n=0;n<5;n++)
                    {
                        float x=Mathf.Lerp(section.XMin,section.XMax,.2f+n*.15f);
                        var column=Column(shoe,shoeTriangles,x,z,length);
                        if(column.Roof(section,length,out var hasCavity)) covered++;
                        if(hasCavity) layered++;
                        if(column.Count==2 && column.Top-column.Bottom>.12f*length &&
                            column.Top>=section.Floor-.3f*length &&
                            column.Top<section.Floor+Mathf.Max((section.Top-section.Floor)*.48f,.025f*length))
                            lowerShell++;
                    }
                    row.Covered=covered>=3;
                    row.Layered=layered>=3;
                    row.LowerShell=lowerShell>=3;
                }
                rows[i]=row;
            }
            int last=rows.Length-1;
            while(last>=0 && !rows[last].Covered) last--;
            if(last<0 || stop-rows[last].Z>length*.17f)
            {
                int continuous=0;
                foreach(var row in rows)
                {
                    continuous=row.Z>=length && row.LowerShell ? continuous+1 : 0;
                    if(continuous>=3)
                        throw new InvalidOperationException("前掌下方只确认到较低的鞋外壳，缺少独立内底和上鞋面的采样。请对照原版鞋口并分开检查身体和袜层，或从手动副本接手。");
                }
                throw new InvalidOperationException("鞋尖附近缺少连续、足够宽的上鞋面，可能是露趾或选中了鞋底。");
            }
            int first=last;
            while(first>0 && rows[first-1].Covered) first--;
            int cavities=0;
            for(int i=first;i<=last;i++) if(rows[i].Layered) cavities++;
            bool mouth=false;
            for(int i=1;i<first;i++) if(rows[i].Section.Valid && rows[i-1].Section.Valid &&
                !rows[i].Covered && !rows[i-1].Covered) mouth=true;
            if(rows[last].Z-rows[first].Z<length*.18f || last-first<2 || (!mouth && cavities<3))
                throw new InvalidOperationException("足尖只测到短带、薄底或无法确认鞋口的表面，请手动复核。");

            return FitCavity(frame,skin,skinTriangles,eligible,shoe,shoeTriangles,openingBias,marked,worldDeltas,rows,first,last,front);
        }

        private static CrossSection Slice(Vector3[] points,int[] triangles,float z)
        {
            var result=new CrossSection();
            for(int i=0;i<triangles.Length;i+=3)
            {
                var a=points[triangles[i]]; var b=points[triangles[i+1]]; var c=points[triangles[i+2]];
                result.Include(a,b,z); result.Include(b,c,z); result.Include(c,a,z);
            }
            return result;
        }

        private static HitColumn Column(Vector3[] p,int[] indices,float x,float z,float length)
        {
            var hit=new HitColumn();
            for(int i=0;i<indices.Length;i+=3)
            {
                var a=p[indices[i]]; var b=p[indices[i+1]]; var c=p[indices[i+2]];
                if(x<a.x && x<b.x && x<c.x || x>a.x && x>b.x && x>c.x ||
                    z<a.z && z<b.z && z<c.z || z>a.z && z>b.z && z>c.z) continue;
                double bx=(double)b.x-a.x, bz=(double)b.z-a.z, cx=(double)c.x-a.x,cz=(double)c.z-a.z;
                double determinant=bx*cz-bz*cx;
                if(determinant==0d) continue;
                double dx=(double)x-a.x,dz=(double)z-a.z;
                double u=(dx*cz-dz*cx)/determinant,v=(bx*dz-bz*dx)/determinant;
                if(u< -1e-7 || v< -1e-7 || u+v>1d+1e-7) continue;
                hit.Include((float)(a.y+u*((double)b.y-a.y)+v*((double)c.y-a.y)),length*.003f);
            }
            return hit;
        }
    }
}
