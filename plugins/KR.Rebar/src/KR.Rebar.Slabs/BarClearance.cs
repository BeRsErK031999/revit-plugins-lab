using System;
using System.Collections.Generic;
using System.Threading;
using KR.Rebar.Core;

namespace KR.Rebar.Slabs
{
    // Axis-aligned legs in slab coordinates. Bounds include the model radius.
    // Include the inside quadrant of every bend, not just its tangent lines.
    public static class BarClearance
    {
        private struct Box
        {
            internal double X0,Y0,Z0,X1,Y1,Z1,R;
            internal int Id;
            internal Box(PointMm a,PointMm b,double radius,int id)
            {
                Id=id;R=radius;
                X0=Math.Min(a.X,b.X)-R; X1=Math.Max(a.X,b.X)+R;
                Y0=Math.Min(a.Y,b.Y)-R; Y1=Math.Max(a.Y,b.Y)+R;
                Z0=Math.Min(a.Z,b.Z)-R; Z1=Math.Max(a.Z,b.Z)+R;
            }
            internal bool Overlaps(Box b)
            {
                const double e=SlabValidator.Epsilon;
                return Z1>b.Z0+e && Z0<b.Z1-e && X1>b.X0+e && X0<b.X1-e && Y1>b.Y0+e && Y0<b.Y1-e;
            }
            internal void Grow(Box b)
            {
                X0=Math.Min(X0,b.X0);Y0=Math.Min(Y0,b.Y0);Z0=Math.Min(Z0,b.Z0);
                X1=Math.Max(X1,b.X1);Y1=Math.Max(Y1,b.Y1);Z1=Math.Max(Z1,b.Z1);
            }
            internal bool Conflict(Box b)
            {
                double d=R+b.R;
                double x=Math.Max(0,Math.Max(X0-b.X1,b.X0-X1)+d);
                double y=Math.Max(0,Math.Max(Y0-b.Y1,b.Y0-Y1)+d);
                double z=Math.Max(0,Math.Max(Z0-b.Z1,b.Z0-Z1)+d);
                d-=SlabValidator.Epsilon;
                return x*x+y*y+z*z<d*d;
            }
        }

        private sealed class Tree
        {
            private static readonly IComparer<Box> ByX=Comparer<Box>.Create((a,b)=>(a.X0+a.X1).CompareTo(b.X0+b.X1));
            private static readonly IComparer<Box> ByY=Comparer<Box>.Create((a,b)=>(a.Y0+a.Y1).CompareTo(b.Y0+b.Y1));
            private static readonly IComparer<Box> ByZ=Comparer<Box>.Create((a,b)=>(a.Z0+a.Z1).CompareTo(b.Z0+b.Z1));
            private readonly Box bounds;
            private readonly Tree left,right;
            private readonly int first,end;

            internal Tree(Box[] data,int from,int to,CancellationToken cancel)
            {
                cancel.ThrowIfCancellationRequested();
                first=from;end=to;
                var union=data[from];
                double x=union.X0+union.X1,y=union.Y0+union.Y1,z=union.Z0+union.Z1,dx=0,dy=0,dz=0;
                for(int i=from+1;i<to;i++)
                {
                    Box q=data[i];union.Grow(q);
                    dx=Math.Max(dx,Math.Abs(q.X0+q.X1-x));
                    dy=Math.Max(dy,Math.Abs(q.Y0+q.Y1-y));
                    dz=Math.Max(dz,Math.Abs(q.Z0+q.Z1-z));
                }
                bounds=union;
                if(to-from<=10)return;
                // Separate layers before splitting long bars in plan.
                Array.Sort(data,from,to-from,dz>2*data[from].R?ByZ:dx>=dy?ByX:ByY);
                int mid=(from+to)/2;
                left=new Tree(data,from,mid,cancel);
                right=new Tree(data,mid,to,cancel);
            }
            internal int Find(Box[] data,int index)
            {
                if(end<=index+1 || !bounds.Overlaps(data[index]))return -1;
                if(left!=null)
                {
                    int hit=left.Find(data,index);
                    return hit>=0?hit:right.Find(data,index);
                }
                Box a=data[index];
                for(int i=Math.Max(index+1,first);i<end;i++)
                    if(a.Id!=data[i].Id && a.Overlaps(data[i]) && a.Conflict(data[i]))return i;
                return -1;
            }
        }

        public static string FirstConflict(IReadOnlyList<BarPath> bars,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            int size=0;
            foreach(var b in bars)size+=2*b.Points.Count-3;
            if(size<2)return null;
            var pieces=new Box[size];int next=0;
            for(int i=0;i<bars.Count;i++)
            {
                var bar=bars[i];
                for(int j=1;j<bar.Points.Count;j++)
                {
                    pieces[next++]=new Box(bar.Points[j-1],bar.Points[j],bar.Type.Diameter*.5,i);
                    if(j+1>=bar.Points.Count)continue;
                    double radius=(bar.Type.Diameter+bar.Type.BendDiameter)*.5;
                    var a=bar.Points[j-1];var corner=bar.Points[j];var b=bar.Points[j+1];
                    var inside=new PointMm(corner.X+radius*(Math.Sign(a.X-corner.X)+Math.Sign(b.X-corner.X)),
                        corner.Y+radius*(Math.Sign(a.Y-corner.Y)+Math.Sign(b.Y-corner.Y)),
                        corner.Z+radius*(Math.Sign(a.Z-corner.Z)+Math.Sign(b.Z-corner.Z)));
                    pieces[next++]=new Box(corner,inside,bar.Type.Diameter*.5,i);
                }
            }
            var tree=new Tree(pieces,0,size,token);
            for(int i=0;i<size;i++)
            {
                if((i&127)==0)token.ThrowIfCancellationRequested();
                int j=tree.Find(pieces,i);
                if(j<0)continue;
                var a=pieces[i];var b=pieces[j];
                return string.Format("Возможное пересечение {0} и {1}. Зона X {2:0.#}, Y {3:0.#}, Z {4:0.#} мм. Проверьте слои и отступы.",
                    bars[a.Id].Key,bars[b.Id].Key,(Math.Max(a.X0,b.X0)+Math.Min(a.X1,b.X1))/2,
                    (Math.Max(a.Y0,b.Y0)+Math.Min(a.Y1,b.Y1))/2,(Math.Max(a.Z0,b.Z0)+Math.Min(a.Z1,b.Z1))/2);
            }
            return null;
        }
        internal static void RequireClear(IReadOnlyList<BarPath> bars,CancellationToken token)
        {
            var issue=FirstConflict(bars,token);
            if(issue!=null)throw new LayoutError("Clash",issue);
        }
    }
}
