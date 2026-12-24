using System;
using System.Collections.Generic;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // Bins on dyadic grids. The chosen pitch is at least the patch extent,
    // so even very large elements occupy no more than four buckets apiece.
    public sealed class IsoPointIndex
    {
        readonly SlabSnapshot slab;
        readonly int layer;
        readonly IsoBalance balance;
        readonly Dictionary<int,List<Entry>> buckets=new Dictionary<int,List<Entry>>();
        int levels;

        struct Entry
        {
            public IsoPatch Patch;
            public int Priority;
        }

        public IsoPointIndex(SlabSnapshot host,int component,IsoBalance audit)
        {slab=host;layer=component;balance=audit;}

        static int Cell(double t,int n)
        {return Math.Max(0,Math.Min(n-1,(int)(t*n)));}
        static int Key(int n,int x,int y)
        {return n*n+n*y+x;}

        public void Add(IsoPatch p,int priority)
        {
            var c=p.Cell;
            double extent=Math.Max((c.X1-c.X0)/slab.Length,(c.Y1-c.Y0)/slab.Width);
            int n=1;
            while(n<1024 && extent*n<=.5)n*=2;
            levels|=n;
            int right=Cell(c.X1/slab.Length,n),top=Cell(c.Y1/slab.Width,n);
            var entry=new Entry{Patch=p,Priority=priority};
            for(int y=Cell(c.Y0/slab.Width,n);y<=top;y++)
                for(int x=Cell(c.X0/slab.Length,n);x<=right;x++)
                {
                    int key=Key(n,x,y);
                    List<Entry> list;
                    if(!buckets.TryGetValue(key,out list))buckets.Add(key,list=new List<Entry>(2));
                    list.Add(entry);
                }
        }

        double Score(IsoPatch p)
        {return p.Cell.Value(layer)-(balance==null?0:balance.Provided(p));}

        public IsoPatch At(double x,double y)
        {
            if(!(x>=0 && x<=slab.Length && y>=0 && y<=slab.Width))return null;
            foreach(var h in slab.Openings)
                if(x>=h.X0 && x<=h.X1 && y>=h.Y0 && y<=h.Y1)return null;
            int priority=-1;
            IsoPatch best=null;
            for(int n=1;n<=levels;n*=2)
            {
                if((levels&n)==0)continue;
                List<Entry> list;
                if(!buckets.TryGetValue(Key(n,Cell(x/slab.Length,n),Cell(y/slab.Width,n)),out list))continue;
                foreach(var e in list)
                {
                    if(e.Priority<priority || !e.Patch.Contains(x,y))continue;
                    if(e.Priority>priority || best==null || Score(e.Patch)>Score(best))
                    {priority=e.Priority;best=e.Patch;}
                }
            }
            return best;
        }
    }
}