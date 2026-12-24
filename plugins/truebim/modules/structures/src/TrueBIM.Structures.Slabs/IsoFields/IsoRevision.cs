using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // Match whole polygons in a common frame. A changed mesh must not create
    // a fictitious increase from zero, even when element IDs are reused.
    public sealed class IsoRevision
    {
        public readonly IsoMap Current;
        public readonly bool Unverified;
        public readonly int Matched, Added;
        public readonly IReadOnlyList<IsoPatch> Removed;
        readonly Dictionary<IsoPatch,IsoPatch> pairs=new Dictionary<IsoPatch,IsoPatch>();

        public IsoRevision(IsoMap map,IReadOnlyList<IsoFace> current,IReadOnlyList<IsoFace> previous,
            CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            Current=map;
            var t=map.Registration;
            bool whole=map.Slab.Key=="LIRA:All";
            double x0=t.X,y0=t.Y,x1=x0+map.Slab.Length,y1=y0+map.Slab.Width;
            bool level=false;
            foreach(var face in previous)
            {
                cancel.ThrowIfCancellationRequested();
                if(face.Z!=t.Z)continue;
                level=true;
                if(!whole)break;
                for(int i=0;i<face.X.Length;i++)
                {
                    x0=Math.Min(x0,face.X[i]);x1=Math.Max(x1,face.X[i]);
                    y0=Math.Min(y0,face.Y[i]);y1=Math.Max(y1,face.Y[i]);
                }
            }
            if(!level)throw new InvalidDataException("В прошлой ревизии нет выбранной отметки. Уточните Z и единицы.");
            // Build the union envelope first so deleted cells at the edge stay visible.
            if(whole && (x0<t.X || y0<t.Y || x1>t.X+map.Slab.Length || y1>t.Y+map.Slab.Width))
            {
                var bounds=new SlabSnapshot("LIRA:All","Этаж",x1-x0,y1-y0,1,null,
                    new PointMm(x0,y0,t.Z-1),new PointMm(1,0,0),new PointMm(0,1,0));
                t=new IsoRegistration(x0,y0,t.Z,0);
                Current=IsoMap.Create(bounds,current,t,cancel);
            }
            var prior=IsoMap.Create(Current.Slab,previous,t,cancel);
            Unverified=Current.Unverified>Current.Rotated || prior.Unverified>prior.Rotated;
            var index=new Dictionary<Polygon,IsoPatch>(prior.Patches.Count);
            foreach(var p in prior.Patches)
            {
                cancel.ThrowIfCancellationRequested();
                var key=new Polygon(p);
                if(index.ContainsKey(key))throw Duplicated();
                index.Add(key,p);
            }
            var seen=new HashSet<Polygon>();
            foreach(var p in Current.Patches)
            {
                cancel.ThrowIfCancellationRequested();
                var key=new Polygon(p);
                if(!seen.Add(key))throw Duplicated();
                IsoPatch old;
                if(!index.TryGetValue(key,out old)){Added++;continue;}
                pairs.Add(p,old);index.Remove(key);
                if(p.AxisAligned && old.AxisAligned)Matched++;
            }
            if(Matched==0)throw new InvalidDataException("Нет совпадающих КЭ с общими осями. Проверьте начало координат, ориентацию, отметку и разбиение.");
            Removed=new List<IsoPatch>(index.Values).AsReadOnly();
            foreach(var p in Removed)pairs.Add(p,null);
        }

        static InvalidDataException Duplicated()
        {return new InvalidDataException("На одной отметке есть одинаковые контуры КЭ. Исключите дубли перед сравнением.");}

        public bool IsRemoved(IsoPatch p)
        {IsoPatch prior;return pairs.TryGetValue(p,out prior) && prior==null;}

        public IsoPatch Previous(IsoPatch p)
        {IsoPatch prior;return pairs.TryGetValue(p,out prior)?prior:null;}

        public double Delta(IsoPatch p,int layer)
        {
            var old=Previous(p);
            if(old==null || !old.AxisAligned || !p.AxisAligned)return double.NaN;
            return p.Cell.Value(layer)-old.Cell.Value(layer);
        }

        // Stable, decrease, increase, previous only, current only, incompatible axes.
        public int Bin(IsoPatch p,int layer)
        {
            IsoPatch old;
            if(!p.AxisAligned)return 5;
            if(!pairs.TryGetValue(p,out old))return 4;
            if(old==null)return 3;
            if(!old.AxisAligned)return 5;
            double d=p.Cell.Value(layer)-old.Cell.Value(layer);
            return Math.Abs(d)<1e-9?0:d<0?1:2;
        }

        // IsoMap already makes winding consistent. Canonicalise the starting
        // vertex and use the mesh check's 0.00001 mm resolution.
        struct Polygon : IEquatable<Polygon>
        {
            readonly PointMm[] vertices;
            readonly int start,hash;
            static long Key(double x){return (long)Math.Round(x/0.00001);}
            public Polygon(IsoPatch patch)
            {
                vertices=patch.Vertices;start=0;hash=vertices.Length;
                for(int i=1;i<vertices.Length;i++)
                {
                    var p=vertices[i];var best=vertices[start];
                    if(Key(p.X)<Key(best.X) || Key(p.X)==Key(best.X) && Key(p.Y)<Key(best.Y))start=i;
                }
                unchecked
                {
                    for(int i=0;i<vertices.Length;i++)
                    {
                        var v=vertices[(start+i)%vertices.Length];
                        hash=hash*397^Key(v.X).GetHashCode();
                        hash=hash*397^Key(v.Y).GetHashCode();
                    }
                }
            }
            public bool Equals(Polygon other)
            {
                int n=vertices.Length;
                if(other.vertices.Length!=n)return false;
                for(int i=0;i<n;i++)
                {
                    var a=vertices[(start+i)%n];var b=other.vertices[(other.start+i)%n];
                    if(Key(a.X)!=Key(b.X)||Key(a.Y)!=Key(b.Y))return false;
                }
                return true;
            }
            public override bool Equals(object obj){return obj is Polygon && Equals((Polygon)obj);}
            public override int GetHashCode(){return hash;}
        }
    }
}