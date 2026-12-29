using System;
using System.Collections.Generic;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs
{
    // Axial and diagonal legs in slab coordinates. Bounds include model radius.
    // Include the inside quadrant of every bend, not just its tangent lines.
    public static class BarClearance
    {
        private struct Box
        {
            internal double X0,Y0,Z0,X1,Y1,Z1,R;
            internal int Id, Arc, Hole;
            // Endpoints are recoverable from the box except for the slope sign.
            internal bool Diagonal,Negative,Prism;
            internal Box(PointMm a,PointMm b,double radius,int id)
            {
                Id=id;R=radius;Arc=0;Hole=-1;
                Diagonal=a.X!=b.X && a.Y!=b.Y;
                Negative=(a.X<b.X)!=(a.Y<b.Y);
                Prism=false;
                X0=Math.Min(a.X,b.X)-R; X1=Math.Max(a.X,b.X)+R;
                Y0=Math.Min(a.Y,b.Y)-R; Y1=Math.Max(a.Y,b.Y)+R;
                Z0=Math.Min(a.Z,b.Z)-R; Z1=Math.Max(a.Z,b.Z)+R;
            }
            internal bool Overlaps(Box b,double gap=0)
            {
                const double e=SlabValidator.Epsilon;
                return Z1+gap>b.Z0+e && Z0-gap<b.Z1-e && X1+gap>b.X0+e && X0-gap<b.X1-e && Y1+gap>b.Y0+e && Y0-gap<b.Y1-e;
            }
            internal void Grow(Box b)
            {
                X0=Math.Min(X0,b.X0);Y0=Math.Min(Y0,b.Y0);Z0=Math.Min(Z0,b.Z0);
                X1=Math.Max(X1,b.X1);Y1=Math.Max(Y1,b.Y1);Z1=Math.Max(Z1,b.Z1);
            }
            internal bool Conflict(Box b,double gap=0)
            {
                double d=R+b.R;
                double x=Math.Max(0,Math.Max(X0-b.X1,b.X0-X1)+d);
                double y=Math.Max(0,Math.Max(Y0-b.Y1,b.Y0-Y1)+d);
                double z=Math.Max(0,Math.Max(Z0-b.Z1,b.Z0-Z1)+d);
                d+=gap-SlabValidator.Epsilon;
                return x*x+y*y+z*z<d*d;
            }
            internal PointMm Start {get{return new PointMm(X0+R,Negative?Y1-R:Y0+R,0);}}
            internal PointMm End {get{return new PointMm(X1-R,Negative?Y0+R:Y1-R,0);}}
            internal bool LinesConflict(Box b,double gap)
            {
                // Every leg is horizontal in XY or vertical in Z. The shortest
                // 3D distance separates into planar and axial distances.
                double r=R+b.R;
                double dz=Math.Max(0,Math.Max(Z0-b.Z1,b.Z0-Z1)+r);
                double limit=r+gap-SlabValidator.Epsilon;
                if(dz>=limit)return false;
                return EdgeCover.Near(Start,End,b.Start,b.End,Math.Sqrt(limit*limit-dz*dz),0);
            }
        }

        static PointMm Toward(PointMm p,PointMm q,double radius)
        {
            double x=q.X-p.X,y=q.Y-p.Y,z=q.Z-p.Z;
            double scale=radius/Math.Sqrt(x*x+y*y+z*z);
            return new PointMm(p.X+x*scale,p.Y+y*scale,p.Z+z*scale);
        }

        // Quarter-circles are monotone on both local axes. Each exact subarc
        // is inside the box through its two endpoints. Unresolved contact at
        // the depth limit remains a refusal, never a false clearance.
        static PointMm ArcPoint(BarPath bar,int j,double angle)
        {
            var p=bar.Points[j];
            double radius=(bar.Type.Diameter+bar.Type.BendDiameter)*.5;
            var q=Toward(p,bar.Points[j-1],radius*(1-Math.Sin(angle)));
            var r=Toward(p,bar.Points[j+1],radius*(1-Math.Cos(angle)));
            return new PointMm(q.X+r.X-p.X,q.Y+r.Y-p.Y,q.Z+r.Z-p.Z);
        }
        static bool Refine(IReadOnlyList<BarPath> bars,Box a,Box b,double gap,
            double lo,double hi,double from,double to,int depth)
        {
            if(!a.Conflict(b,gap))return false;
            if(a.Arc==0 && b.Arc==0)
                return a.Prism || b.Prism || !(a.Diagonal || b.Diagonal) || a.LinesConflict(b,gap);
            if(depth==0)return true;
            if(a.Arc==0 || (b.Arc!=0 && hi-lo<to-from))
                return Refine(bars,b,a,gap,from,to,lo,hi,depth);
            double mid=(lo+hi)*.5;
            var bar=bars[a.Id];
            var p=ArcPoint(bar,a.Arc,mid);
            var left=new Box(ArcPoint(bar,a.Arc,lo),p,a.R,a.Id){Arc=a.Arc};
            var right=new Box(p,ArcPoint(bar,a.Arc,hi),a.R,a.Id){Arc=a.Arc};
            return Refine(bars,left,b,gap,lo,mid,from,to,depth-1) ||
                   Refine(bars,right,b,gap,mid,hi,from,to,depth-1);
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
            internal int Find(Box[] data,in Box a,int start,IReadOnlyList<BarPath> bars,double gap)
            {
                if(end<=start || !bounds.Overlaps(a,gap))return -1;
                if(left!=null)
                {
                    int hit=left.Find(data,a,start,bars,gap);
                    return hit>=0?hit:right.Find(data,a,start,bars,gap);
                }
                for(int i=Math.Max(start,first);i<end;i++)
                {
                    var b=data[i];
                    if(a.Id==b.Id)continue;
                    double required=a.Hole>=0 && b.Hole>=0 && a.Hole!=b.Hole?gap:0;
                    if(a.Overlaps(b,required) &&
                        Refine(bars,a,b,required,0,Math.PI*.5,0,Math.PI*.5,16))return i;
                }
                return -1;
            }
        }

        public static string FirstConflict(IReadOnlyList<BarPath> bars,CancellationToken token)
        {
            var hit=Detect(bars,null,token);
            return hit==null?null:hit.Message;
        }

        internal static void RequireSlabClear(IReadOnlyList<BarPath> bars,SlabSettings settings,CancellationToken token)
        {
            var hit=Detect(bars,settings,token);
            if(hit!=null)throw hit;
        }

        // Query a proposed layout with individual segments owned by other hosts.
        // Do not compare incoming bars to each other or rebuild the tree per bar.
        internal sealed class SegmentIndex
        {
            readonly IReadOnlyList<BarPath> bars;
            readonly Box[] pieces;
            readonly Tree tree;
            internal readonly PointMm Min, Max;

            internal SegmentIndex(IReadOnlyList<BarPath> paths, double? closedTieBend)
            {
                bars = paths;
                pieces = Pieces(paths, null, true, closedTieBend);
                tree = new Tree(pieces, 0, pieces.Length, CancellationToken.None);
                var area = pieces[0];
                for (int i = 1; i < pieces.Length; i++) area.Grow(pieces[i]);
                Min = new PointMm(area.X0, area.Y0, area.Z0);
                Max = new PointMm(area.X1, area.Y1, area.Z1);
            }

            internal BarPath Hit(PointMm a, PointMm b, double diameter)
            {
                var incoming = new Box(a, b, diameter / 2, -1);
                int hit = tree.Find(pieces, incoming, 0, bars, 0);
                return hit < 0 ? null : bars[pieces[hit].Id];
            }
        }

        static Box[] Pieces(IReadOnlyList<BarPath> bars,SlabSettings settings,bool vertical,double? closedTieBend=null)
        {
            bool Closed(BarPath p) => vertical && p.Group=="Tie" && p.Points.Count==5;
            int size=0;
            foreach(var b in bars)size+=2*b.Points.Count-3+(Closed(b)?1:0);
            if(size<1)return Array.Empty<Box>();
            var pieces=new Box[size];int next=0;
            for(int i=0;i<bars.Count;i++)
            {
                var bar=bars[i];
                int hole=settings==null?-1:PierDesign.Hole(bar.Key);
                bool rounded=bar.Points.Count==4 && (settings!=null || (vertical && bar.Group!="Main"));
                // Revit may rotate the seam to any of the four corners. Include
                // the closing corner and use the stirrup bend for its envelope.
                bool closed=Closed(bar);
                double bend=closed && closedTieBend.HasValue?closedTieBend.Value:bar.Type.BendDiameter;
                double radius=(bar.Type.Diameter+bend)*.5;
                for(int j=1;j<bar.Points.Count;j++)
                {
                    var start=bar.Points[j-1];var end=bar.Points[j];
                    if(rounded && j>1)start=Toward(start,end,radius);
                    if(rounded && j+1<bar.Points.Count)end=Toward(end,start,radius);
                    pieces[next++]=new Box(start,end,bar.Type.Diameter*.5,i){Hole=hole};
                    if(j+1>=bar.Points.Count && !closed)continue;
                    var a=bar.Points[j-1];var corner=bar.Points[j];var b=bar.Points[j+1<bar.Points.Count?j+1:1];
                    var inside=new PointMm(corner.X+radius*(Math.Sign(a.X-corner.X)+Math.Sign(b.X-corner.X)),
                        corner.Y+radius*(Math.Sign(a.Y-corner.Y)+Math.Sign(b.Y-corner.Y)),
                        corner.Z+radius*(Math.Sign(a.Z-corner.Z)+Math.Sign(b.Z-corner.Z)));
                    // Legacy non-slab callers supply unknown bends: retain the
                    // entire bounding prism, not an inferred diagonal chord.
                    pieces[next++]=new Box(corner,inside,bar.Type.Diameter*.5,i){Arc=rounded?j:0,Hole=hole,Diagonal=false,Prism=!rounded};
                }
            }
            return pieces;
        }

        static LayoutError Detect(IReadOnlyList<BarPath> bars,SlabSettings settings,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var pieces=Pieces(bars,settings,false);
            int size=pieces.Length;
            if(size<2)return null;
            var tree=new Tree(pieces,0,size,token);
            double gap=settings==null || settings.OpeningRules==null?0:settings.OpeningRules.Gap;
            for(int i=0;i<size;i++)
            {
                if((i&127)==0)token.ThrowIfCancellationRequested();
                int j=tree.Find(pieces,pieces[i],i+1,bars,gap);
                if(j<0)continue;
                var a=pieces[i];var b=pieces[j];
                var location=new PointMm((Math.Max(a.X0,b.X0)+Math.Min(a.X1,b.X1))/2,
                    (Math.Max(a.Y0,b.Y0)+Math.Min(a.Y1,b.Y1))/2,(Math.Max(a.Z0,b.Z0)+Math.Min(a.Z1,b.Z1))/2);
                var first=bars[a.Id];var second=bars[b.Id];
                string field="Clash";
                if(settings!=null && (first.Group=="Frame")!=(second.Group=="Frame"))
                {
                    int hole=Math.Max(a.Hole,b.Hole);
                    field=hole<0?"Edge.ZInset":settings.Overrides!=null && settings.Overrides.ContainsKey(hole)?"Frame":"Frame.ZInset";
                }
                string reason=gap>0 && a.Hole>=0 && b.Hole>=0 && a.Hole!=b.Hole
                    ?"Не выдержан просвет "+gap.ToString("0.###")+" мм":"Возможное пересечение";
                return new LayoutError(field,string.Format("{0}. {1} и {2}. Зона X {3:0.#}, Y {4:0.#}, Z {5:0.#} мм. Проверьте слои и отступы.",
                    reason,settings==null?first.Key:Describe(first),settings==null?second.Key:Describe(second),location.X,location.Y,location.Z))
                    {First=first,Second=second,Location=location,Opening=a.Hole,Other=b.Hole};
            }
            return null;
        }
        static string Describe(BarPath bar)
        {
            string[] keys=bar.Key.Split(':');
            int hole=PierDesign.Hole(bar.Key);
            if(keys.Length<2)return bar.Key;
            if(bar.Group!="Frame")
            {
                int axis;
                return keys[0].Replace("Top","Верх ").Replace("Bottom","Низ ")+
                    (int.TryParse(keys[1],out axis)?", ось №"+(axis+1):"");
            }
            int side=hole>0?2:1;
            string name=keys[side].Replace("X0","слева").Replace("X1","справа")
                .Replace("Y0","снизу").Replace("Y1","сверху");
            int index;
            if(name.StartsWith("P",StringComparison.Ordinal) && int.TryParse(name.Substring(1),out index))
                name="грань №"+(index+1);
            string id=keys[side+1].TrimStart('R');
            string detail=bar.Points.Count==4 && int.TryParse(id,out index)?", скоба №"+(index+1):
                (keys.Length>side+2 && int.TryParse(id,out index)?", ряд №"+(keys[side+1][0]=='R'?index:index+1):"")+
                (keys[keys.Length-1]=="B"?", низ":", верх");
            return (hole<0?"Торец":"Проём №"+(hole+1))+", "+name+detail;
        }
        internal static void RequireClear(IReadOnlyList<BarPath> bars,CancellationToken token)
        {
            var issue=FirstConflict(bars,token);
            if(issue!=null)throw new LayoutError("Clash",issue);
        }
    }
}
