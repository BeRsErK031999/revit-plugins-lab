using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using TrueBIM.Structures.Core;
using Edge=TrueBIM.Structures.Slabs.IsoFields.IsoDxfGeometry.Edge;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // Match unordered endpoint pairs in XYZ once per segment. Keep exact
    // matches first. Nearby candidates must have a nearby midpoint, even
    // if numeric noise reverses the order of the endpoints.
    public sealed class IsoEdgeComparison
    {
        const double Tolerance=.1;
        readonly bool[][] shared;
        public int Common {get;private set;}
        public int WithinTolerance {get;private set;}
        public int FirstOnly {get{return shared[0].Length-Common;}}
        public int SecondOnly {get{return shared[1].Length-Common;}}
        public bool Matched(int source,int index){return shared[source][index];}

        static PointMm Middle(Edge e)
        { return new PointMm((e.A.X+e.B.X)*.5,(e.A.Y+e.B.Y)*.5,(e.A.Z+e.B.Z)*.5); }
        static double Squared(PointMm a,PointMm b)
        {
            double x=a.X-b.X,y=a.Y-b.Y,z=a.Z-b.Z;
            return x*x+y*y+z*z;
        }

        static double Error(Edge a,Edge b)
        {
            return Math.Min(Math.Max(Squared(a.A,b.A),Squared(a.B,b.B)),
                Math.Max(Squared(a.A,b.B),Squared(a.B,b.A)));
        }

        void Match(int i,int j)
        {
            shared[0][i]=shared[1][j]=true;
            Common++;
        }

        void Exact(IReadOnlyList<Edge> a,IReadOnlyList<Edge> b,CancellationToken cancel)
        {
            var index=new Dictionary<Edge,int>(a.Count);
            for(int i=0;i<a.Count;i++)
            {
                if((i&1023)==0)cancel.ThrowIfCancellationRequested();
                index.Add(a[i],i);
            }
            for(int j=0;j<b.Count;j++)
            {
                if((j&1023)==0)cancel.ThrowIfCancellationRequested();
                int i;
                if(index.TryGetValue(b[j],out i))Match(i,j);
            }
        }

        public IsoEdgeComparison(IsoDxfGeometry first,IsoDxfGeometry second,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if(first.Units==0 || second.Units==0)
                throw new InvalidDataException("Подтвердите единицы обоих DXF перед сравнением.");
            shared=new[]{new bool[first.Edges.Count],new bool[second.Edges.Count]};
            Exact(first.Edges,second.Edges,cancel);
            if(FirstOnly==0 || SecondOnly==0)return;
            var index=new Dictionary<(long,long,long),int>(FirstOnly);
            int[] next=new int[first.Edges.Count];
            for(int i=0;i<first.Edges.Count;i++)
            {
                if((i&1023)==0)cancel.ThrowIfCancellationRequested();
                if(shared[0][i])continue;
                var p=Middle(first.Edges[i]);
                var key=((long)Math.Floor(p.X),(long)Math.Floor(p.Y),(long)Math.Floor(p.Z));
                index.TryGetValue(key,out next[i]);
                index[key]=i+1;
            }
            int budget=8000000; // bound pathological files with many concentric segments
            for(int j=0;j<second.Edges.Count;j++)
            {
                if((j&1023)==0)cancel.ThrowIfCancellationRequested();
                if(shared[1][j])continue;
                var edge=second.Edges[j];
                var p=Middle(edge);
                int found=-1;
                double best=Tolerance*Tolerance;
                for(long x=(long)Math.Floor(p.X-Tolerance);x<=p.X+Tolerance;x++)
                for(long y=(long)Math.Floor(p.Y-Tolerance);y<=p.Y+Tolerance;y++)
                for(long z=(long)Math.Floor(p.Z-Tolerance);z<=p.Z+Tolerance;z++)
                {
                    int id;
                    if(!index.TryGetValue((x,y,z),out id))continue;
                    for(int i=id-1;i>=0;i=next[i]-1)
                    {
                        if((budget&1023)==0)cancel.ThrowIfCancellationRequested();
                        if(--budget<0)throw new InvalidDataException("Слишком много близких отрезков. Выберите один этаж DXF.");
                        if(shared[0][i])continue;
                        double error=Error(first.Edges[i],edge);
                        if(error>best)continue;
                        best=error;found=i;
                    }
                }
                if(found>=0){Match(found,j);WithinTolerance++;}
            }
        }
    }
}
