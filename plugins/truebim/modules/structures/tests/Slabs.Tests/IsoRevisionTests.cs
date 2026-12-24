using System;
using System.IO;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;

namespace TrueBIM.Structures.Slabs.Tests
{
    internal static class IsoRevisionTests
    {
        static void Check(bool ok,string detail)
        {if(!ok)throw new Exception("Iso comparison. "+detail);}
        static void Reject(Action action)
        {
            try{action();}catch(InvalidDataException){return;}
            throw new Exception("Accepted mismatched revisions");
        }
        static IsoFace Face(int id,double x,double area,double z=0,bool aligned=true,bool verified=true)
        {
            return new IsoFace(id,z,new[]{x,x+1000,x+1000,x},new[]{0d,0,1000,1000},
                area,8,7,6,verified,aligned);
        }
        public static void Run()
        {
            var none=CancellationToken.None;
            var now=new[]{Face(1,0,5),Face(2,1000,2),Face(3,2000,3),Face(4,3000,6)};
            var old=new[]{Face(22,1000,5),Face(3,-1000,4),Face(4,3000,6,0,false,false),
                new IsoFace(9,0,new[]{1000d,1000,0,0},new[]{1000d,0,0,1000},3,8,7,6,true)};
            var map=IsoMap.WholeLevel(now,0,none);
            var change=new IsoRevision(map,now,old,none);
            Check(change.Matched==2 && change.Added==1 && change.Removed.Count==1,"mesh correspondence");
            Check(change.Current.Registration.X==-1000 && change.Current.Slab.Length==5000,"deleted boundary clipped");
            var p=change.Current.Patches;
            Check(change.Previous(p[0]).Id==9 && change.Delta(p[0],0)==2 && change.Bin(p[0],0)==2,"increase or reversed vertices");
            Check(change.Delta(p[1],0)==-3 && change.Bin(p[1],0)==1,"decrease");
            Check(change.Bin(p[1],1)==0 && change.Delta(p[1],1)==0,"unchanged direction");
            Check(change.Bin(p[2],0)==4 && double.IsNaN(change.Delta(p[2],0)),"new element counted as growth");
            Check(change.Bin(p[3],0)==5 && double.IsNaN(change.Delta(p[3],0)),"rotated axes");
            var removed=change.Removed.Single();
            Check(change.IsRemoved(removed) && change.Bin(removed,0)==3 && double.IsNaN(change.Delta(removed,0)),"deleted element");
            Reject(()=>new IsoRevision(map,now,new[]{Face(1,0,3,200)},none));
            Reject(()=>new IsoRevision(map,now,new[]{Face(1,20,3)},none));
            Reject(()=>new IsoRevision(map,now,new[]{Face(1,0,4),Face(2,0,2)},none));
            Check(new IsoRevision(map,now,new[]{Face(1,0,4,0,true,false)},none).Unverified,"unverified prior ASP");
            var slab=new SlabSnapshot("k","Test",1000,4000,200,new RectMm(100,100,300,300),
                new PointMm(0,0,0),new PointMm(1,0,0),new PointMm(0,1,0));
            var turned=IsoMap.Create(slab,now,new IsoRegistration(4000,0,0,1),none);
            var diff=new IsoRevision(turned,now,old,none);
            var first=turned.Patches.Single(x=>x.Id==1);
            Check(diff.Delta(first,0)==0 && diff.Delta(first,1)==2,"quarter turn changed axes");
            var index=new IsoPointIndex(slab,1,null);
            foreach(var q in turned.Patches)index.Add(q,0);
            Check(index.At(200,200)==null && index.At(-1,500)==null && index.At(0,4000)==first,"opening or boundary");
            for(int y=0;y<4000;y+=113)for(int x=0;x<1000;x+=79)
                Check(index.At(x,y)==turned.At(x,y,1),"index differs from direct search");
            bool stopped=false;
            try{new IsoRevision(map,now,old,new CancellationToken(true));}
            catch(OperationCanceledException){stopped=true;}
            Check(stopped,"cancellation ignored");
        }
    }
}