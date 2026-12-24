using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // The local slab origin is a specific corner, not its bounding box in world axes.
    public sealed class IsoRegistration
    {
        public readonly double X,Y,Z;
        public readonly int Turn;
        public IsoRegistration(double x,double y,double z,int quarterTurns)
        {
            if(!(Math.Abs(x)<=1e10 && Math.Abs(y)<=1e10 && Math.Abs(z)<=1e10) ||
                quarterTurns<0 || quarterTurns>3)throw new InvalidDataException("Проверьте начало координат и оси.");
            X=x;Y=y;Z=z;Turn=quarterTurns;
        }
        public PointMm Local(double x,double y,double z)
        {
            double u=x-X,v=y-Y;
            switch(Turn)
            {
                case 0: return new PointMm(u,v,z-Z);
                case 1: return new PointMm(v,-u,z-Z);
                case 2: return new PointMm(-u,-v,z-Z);
                default: return new PointMm(-v,u,z-Z);
            }
        }
        public int Component(int layer){return layer^(Turn&1);}
    }

    public sealed class IsoPatch
    {
        public readonly int Id;
        public readonly PointMm[] Vertices;
        public readonly IsoCell Cell;
        public readonly bool AxisAligned;
        public readonly double Area;
        internal IsoPatch(int id,PointMm[] vertices,IsoCell cell,double area,bool aligned)
        { Id=id;Vertices=vertices;Cell=cell;Area=area;AxisAligned=aligned; }
        public bool Contains(double x,double y)
        {
            if(x<Cell.X0 || y<Cell.Y0 || x>Cell.X1 || y>Cell.Y1)return false;
            for(int i=0;i<Vertices.Length;i++)
                if(IsoMap.Cross(Vertices[i],Vertices[(i+1)%Vertices.Length],new PointMm(x,y,0)) < -1e-7)return false;
            return true;
        }
    }

    public sealed class IsoMap
    {
        public readonly SlabSnapshot Slab;
        public readonly IsoRegistration Registration;
        public readonly IReadOnlyList<IsoPatch> Patches;
        public readonly IReadOnlyList<IsoCell> Cells;
        public readonly string BlockReason;
        public readonly bool HasSlopingEdges;
        public readonly double[] Peaks;
        public readonly int Unverified,Rotated;
        private const double Epsilon=0.00001;
        private IsoMap(SlabSnapshot slab,IsoRegistration transform,List<IsoPatch> patches,
            int unverified,bool slopes,string reason)
        {
            Slab=slab;Registration=transform;Patches=patches.AsReadOnly();
            Cells=Array.AsReadOnly(patches.Select(f=>f.Cell).ToArray());
            BlockReason=reason;Unverified=unverified;HasSlopingEdges=slopes;
            Rotated=patches.Count(p=>!p.AxisAligned);
            Peaks=Enumerable.Range(0,4).Select(k=>patches.Where(p=>p.AxisAligned)
                .Select(p=>p.Cell.Value(k)).DefaultIfEmpty(0).Max()).ToArray();
        }
        internal static double Cross(PointMm a,PointMm b,PointMm p)
        {return (b.X-a.X)*(p.Y-a.Y)-(b.Y-a.Y)*(p.X-a.X);}
        private static double Snap(double x,double limit)
        {return Math.Abs(x)<Epsilon?0:Math.Abs(x-limit)<Epsilon?limit:x;}
        private static double Delta(PointMm p,int side,RectMm r)
        {return side==0?p.X-r.X0:side==1?r.X1-p.X:side==2?p.Y-r.Y0:r.Y1-p.Y;}
        internal static PointMm[] Clip(PointMm[] p,RectMm s)
        {
            for(int side=0;side<4 && p.Length>=3;side++)
            {
                bool inside=true;
                for(int i=0;i<p.Length && inside;i++)inside=Delta(p[i],side,s)>=0;
                if(inside)continue;
                var list=new List<PointMm>(p.Length+2);
                var a=p[p.Length-1];double da=Delta(a,side,s);
                foreach(var b in p)
                {
                    double db=Delta(b,side,s);
                    if((da<0 && db>0)||(da>0 && db<0))
                    {
                        double u=da/(da-db);
                        list.Add(new PointMm(s.X0+Snap(a.X+(b.X-a.X)*u-s.X0,s.X1-s.X0),
                            s.Y0+Snap(a.Y+(b.Y-a.Y)*u-s.Y0,s.Y1-s.Y0),0));
                    }
                    if(db>=0)list.Add(b);
                    a=b;da=db;
                }
                p=list.ToArray();
            }
            return p;
        }
        private static double Area(PointMm[] p)
        {
            double area=0;
            for(int i=2;i<p.Length;i++)area+=Cross(p[0],p[i-1],p[i]);
            return area/2;
        }
        internal static double ConcreteArea(IsoPatch p,SlabSnapshot slab)
        {
            double result=p.Area;
            var c=p.Cell;
            foreach(var h in slab.Openings)
                if(h.X0<c.X1 && h.X1>c.X0 && h.Y0<c.Y1 && h.Y1>c.Y0)
                    result-=Area(Clip(p.Vertices,h));
            return Math.Max(0,result);
        }
        private static bool Hole(RectMm h,double l,double b,double r,double t)
        {return l>=h.X0-Epsilon && b>=h.Y0-Epsilon && r<=h.X1+Epsilon && t<=h.Y1+Epsilon;}

        // Signed edges of a conforming mesh must cancel in the slab interior.
        // This is checked before projecting non-rectangular cells onto axis-aligned strips.
        private struct Edge : IEquatable<Edge>
        {
            readonly long a,b,c,d;
            internal Edge(PointMm p,PointMm q)
            {
                a=(long)Math.Round(p.X/Epsilon);b=(long)Math.Round(p.Y/Epsilon);
                c=(long)Math.Round(q.X/Epsilon);d=(long)Math.Round(q.Y/Epsilon);
            }
            public bool Equals(Edge e){return a==e.a&&b==e.b&&c==e.c&&d==e.d;}
            public override bool Equals(object obj){return obj is Edge&&Equals((Edge)obj);}
            public override int GetHashCode()
            {unchecked{return (((a.GetHashCode()*397)^b.GetHashCode())*397^c.GetHashCode())*397^d.GetHashCode();}}
        }
        private static bool Conforming(SlabSnapshot s,List<IsoPatch> patches,CancellationToken cancel)
        {
            var edges=new Dictionary<Edge,int>();
            double left=0;
            foreach(var patch in patches)
            {
                cancel.ThrowIfCancellationRequested();
                var a=patch.Vertices.Last();
                foreach(var b in patch.Vertices)
                {
                    if(a.X==0 && b.X==0)left+=a.Y-b.Y;
                    else if(!(a.X==s.Length&&b.X==s.Length) && !(a.Y==0&&b.Y==0) &&
                        !(a.Y==s.Width&&b.Y==s.Width) &&
                        !s.Openings.Any(h=>Hole(h,Math.Min(a.X,b.X),Math.Min(a.Y,b.Y),Math.Max(a.X,b.X),Math.Max(a.Y,b.Y))))
                    {
                        bool forward=a.X==b.X?a.Y<b.Y:a.X<b.X;
                        var id=forward?new Edge(a,b):new Edge(b,a);
                        int n;edges.TryGetValue(id,out n);n+=forward?1:-1;
                        if(n==0)edges.Remove(id);else edges[id]=n;
                    }
                    a=b;
                }
            }
            return edges.Count==0 && Math.Abs(left-s.Width)<=Epsilon;
        }
        // The entire level can be visualised without a Revit floor. Identity
        // registration keeps every DXF vertex at its original LIRA XYZ.
        public static IsoMap WholeLevel(IReadOnlyList<IsoFace> faces,double z,CancellationToken cancel)
        {
            double x0=double.MaxValue,y0=double.MaxValue,x1=double.MinValue,y1=double.MinValue;
            foreach(var face in faces)
            {
                cancel.ThrowIfCancellationRequested();
                if(face.Z!=z)continue;
                for(int i=0;i<face.X.Length;i++)
                {
                    x0=Math.Min(x0,face.X[i]);x1=Math.Max(x1,face.X[i]);
                    y0=Math.Min(y0,face.Y[i]);y1=Math.Max(y1,face.Y[i]);
                }
            }
            if(!(x1>x0 && y1>y0))throw new InvalidDataException("Нет горизонтальных КЭ на этой отметке.");
            var bounds=new SlabSnapshot("LIRA:All","Этаж",x1-x0,y1-y0,1,null,
                new PointMm(x0,y0,z-1),new PointMm(1,0,0),new PointMm(0,1,0));
            return Create(bounds,faces,new IsoRegistration(x0,y0,z,0),cancel);
        }

        public static IsoMap Create(SlabSnapshot s,IReadOnlyList<IsoFace> faces,IsoRegistration t,CancellationToken cancel)
        {
            if(s==null || !(s.Length>0 && s.Width>0))throw new InvalidDataException("Проверьте габариты плиты.");
            if(!s.IsRectangular)throw new InvalidDataException("Привязка изополей требует прямоугольной плиты.");
            var patches=new List<IsoPatch>();
            bool slopes=false;int unverified=0;
            foreach(var f in faces)
            {
                cancel.ThrowIfCancellationRequested();
                if(f.Z!=t.Z)continue;
                var v=new PointMm[f.X.Length];
                for(int k=0;k<v.Length;k++)
                {
                    var p=t.Local(f.X[k],f.Y[k],f.Z);
                    v[k]=new PointMm(Snap(p.X,s.Length),Snap(p.Y,s.Width),0);
                }
                if(v.All(q=>q.X<=0)||v.All(q=>q.Y<=0)||v.All(q=>q.X>=s.Length)||v.All(q=>q.Y>=s.Width))continue;
                if(Area(v)<0)Array.Reverse(v);
                for(int k=0;k<v.Length;k++)
                    if(Cross(v[k],v[(k+1)%v.Length],v[(k+2)%v.Length])<=0)
                        throw new InvalidDataException("Невыпуклый или вырожденный элемент "+f.Id+". Проверьте порядок узлов.");
                var poly=Clip(v,s.Contours[0]);
                double area=Area(poly);
                if(poly.Length<3 || area<=1e-8)continue;
                double l=poly.Min(p=>p.X), b=poly.Min(p=>p.Y), r=poly.Max(p=>p.X), u=poly.Max(p=>p.Y);
                if(s.Openings.Any(h=>Hole(h,l,b,r,u)))continue;
                if(Math.Abs((r-l)*(u-b)-area)>1e-7)slopes=true;
                if(!f.Verified)unverified++;
                var cell=new IsoCell(l,b,r,u,f.Value(t.Component(0)),f.Value(t.Component(1)),
                    f.Value(t.Component(2)),f.Value(t.Component(3)));
                patches.Add(new IsoPatch(f.Id,poly,cell,area,f.AxisAligned));
                if(patches.Count>100000 && s.Key!="LIRA:All")throw new InvalidDataException("На плиту приходится больше 100 000 ячеек. Разделите выгрузку.");
            }
            if(patches.Count==0)throw new InvalidDataException("На выбранной отметке поле не пересекает плиту. Проверьте начало осей и единицы.");
            int rotated=patches.Count(p=>!p.AxisAligned);
            var problems=new List<string>();
            if(rotated>0)problems.Add("Повёрнутые оси у "+rotated+" КЭ. Нужны As в общих осях.");
            if(unverified>rotated)problems.Add("ASP без сверки. Проверьте четыре As по отчёту ЛИРА.");
            if(s.Key!="LIRA:All" && slopes && !Conforming(s,patches,cancel))
                problems.Add("У сетки со скосами есть несогласованные грани или разрывы. Проверьте исходные элементы.");
            string reason=string.Join(" ",problems);
            return new IsoMap(s,t,patches,unverified,slopes,reason);
        }

        public IsoPatch At(double x,double y,int layer)
        {
            if(Slab.Openings.Any(h=>x>=h.X0&&x<=h.X1&&y>=h.Y0&&y<=h.Y1))return null;
            IsoPatch best=null;
            foreach(var p in Patches)
                if(p.Contains(x,y))
                {
                    if(!p.AxisAligned)return p;
                    if(best==null || p.Cell.Value(layer)>best.Cell.Value(layer))best=p;
                }
            return best;
        }
    }
}
