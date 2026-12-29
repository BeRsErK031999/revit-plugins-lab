using System;
using System.Collections.Generic;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs
{
    // One workspace per grid direction, with all coordinates in (along, across)
    // order. Half-open crossing tests make a vertex shared by two edges count
    // exactly once on a crossing, and zero or twice at an extremum.
    internal sealed class PolygonStrip
    {
        internal struct Span : IComparable<Span>
        {
            internal readonly double Start, End;
            internal Span(double start, double end) { Start=start; End=end; }
            public int CompareTo(Span other) { return Start.CompareTo(other.Start); }
        }

        struct Edge
        {
            internal readonly double U0,V0,U1,V1;
            internal Edge(PointMm a,PointMm b,bool alongX)
            {
                if ((alongX ? a.Y > b.Y : a.X > b.X)) { var swap=a; a=b; b=swap; }
                U0=alongX?a.X:a.Y; V0=alongX?a.Y:a.X;
                U1=alongX?b.X:b.Y; V1=alongX?b.Y:b.X;
            }
            internal double At(double v) { return U0+(v-V0)*(U1-U0)/(V1-V0); }
        }

        const double Eps=SlabValidator.Epsilon;
        readonly Edge[] edges;
        readonly List<double> crossings;
        readonly List<Span> cuts;
        internal readonly List<Span> Pieces;
        internal int Skipped {get; private set;}

        internal PolygonStrip(SlabSnapshot slab,bool alongX)
        {
            int n=slab.Outline.Count;
            edges=new Edge[n];
            for(int i=0;i<n;i++)edges[i]=new Edge(slab.Outline[i],slab.Outline[(i+1)%n],alongX);
            crossings=new List<double>(n);
            cuts=new List<Span>(n);
            Pieces=new List<Span>(n/2);
        }

        // Erode by a rectangle with half sizes endCover and sideCover+radius.
        // On oblique faces this is conservative. It also clips a bar whose
        // centre line alone would miss a nearby reentrant corner.
        internal void Slice(double p,double sideClearance,double endCover)
        {
            Pieces.Clear();
            crossings.Clear();
            cuts.Clear();
            double low=p-sideClearance, high=p+sideClearance;
            foreach(var e in edges)
            {
                if(e.V0<=p && p<e.V1)crossings.Add(e.At(p));
                if(sideClearance==0 || e.V1<=low+Eps || e.V0>=high-Eps)continue;
                double from=e.V0>=low?e.U0:e.At(low);
                double to=e.V1<=high?e.U1:e.At(high);
                cuts.Add(new Span(Math.Min(from,to),Math.Max(from,to)));
            }
            if(crossings.Count==0)return;
            SlabValidator.Require((crossings.Count&1)==0,"Slab","Не удалось замкнуть сечение плиты.");
            crossings.Sort();
            cuts.Sort();
            int first=0;
            for(int i=0;i<crossings.Count;i+=2)
            {
                double start=crossings[i], end=crossings[i+1];
                if(end<=start+Eps)continue;
                int before=Pieces.Count;
                while(first<cuts.Count && cuts[first].End<=start+Eps)first++;
                for(int j=first;j<cuts.Count && cuts[j].Start<end && start<end;j++)
                {
                    if(cuts[j].End<=start)continue;
                    Add(start,cuts[j].Start,endCover);
                    start=Math.Max(start,cuts[j].End);
                }
                Add(start,end,endCover);
                if(Pieces.Count==before)Skipped++;
            }
        }

        void Add(double a,double b,double cover)
        {
            if(b-a>2*cover+Eps)Pieces.Add(new Span(a+cover,b-cover));
        }
    }
}
