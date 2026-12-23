using System;
using System.IO;
using System.Linq;
using System.Threading;
using KR.Rebar.Core;
using KR.Rebar.Slabs.IsoFields;

namespace KR.Rebar.Slabs.Tests
{
    internal static class IsoUpgradeTests
    {
        static readonly CancellationToken None=CancellationToken.None;
        static readonly BarTypeSpec D=Samples.Steel;
        static void Check(bool ok,string issue){if(!ok)throw new Exception("IsoUpgrade: "+issue);}
        static void Eq(double actual,double value){Check(Math.Abs(actual-value)<1e-6,actual+" != "+value);}
        static readonly IsoCell Full=new IsoCell(0,0,6000,4000,4,3,2,1);
        static IsoSteelResult Add(IsoCell peak,double tail=500,SlabSnapshot slab=null)
        {
            return IsoSteel.BuildLocal(slab??Samples.Slab(),new[]{Full,peak},D,200,70,30,30,30,2,tail,None);
        }
        internal static void Local()
        {
            var peak=new IsoCell(2000,1100,2800,1600,10,3,2,1);
            var result=Add(peak);
            Check(result.Plan.IsValid,string.Join(" ",result.Plan.Errors));
            var extra=result.Plan.Bars.Where(b=>b.Group==IsoSteel.ExtraPrefix+"TopX").ToArray();
            Check(extra.Length>=3 && result.Layers[0].ProvidedAtPeak>=10,"local coverage");
            foreach(var bar in extra)
            {
                Eq(bar.Points[0].X,1500);Eq(bar.Points[1].X,3300);Eq(bar.Length,1800);
                Check(bar.Points[0].Y>900 && bar.Points[0].Y<1800,"overlong zone");
            }
            Check(result.Plan.Elements.Sum(e=>e.Positions)==result.Plan.Bars.Count,"element count");
            var reversed=Add(new IsoCell(2000,1000,2500,1400,4,3,2,9));
            Check(reversed.Plan.IsValid && reversed.Plan.Bars.Any(b=>b.Group=="Extra.BottomY" &&
                b.Points[0].Y==500 && b.Points[1].Y==1900),"lower Y");
            Check(!Add(peak,0).Plan.IsValid && !Add(peak,double.NaN).Plan.IsValid,"invalid tail");
            Check(!Add(new IsoCell(100,900,500,1400,10,3,2,1)).Plan.IsValid,"edge tail");
            Check(!Add(new IsoCell(1900,950,2200,1150,10,3,2,1),500,Samples.Slab(Samples.Hole)).Plan.IsValid,"hole tail");
            Check(!Add(new IsoCell(3000,1200,3500,1800,40,3,2,1)).Plan.IsValid,"too dense");
            var cells=new[]{Full,peak,new IsoCell(2950,1100,3100,1600,9,3,2,1)};
            var model=Samples.Slab();
            var options=new IsoOptions(200,70,30,30,30,2,true,500,false,0,0,true,0);
            var ranked=options.Evaluate(model,cells,new[]{D,Samples.D10},None);
            Check(ranked.Length==4 && ranked[0].Problem==null && ranked.All(t=>t.Problem!=null ||
                t.MassKg>=ranked[0].MassKg),"mass ranking");
            var local=ranked.Single(r=>r.Type==D && r.Extension>0);
            Check(local.Problem==null && local.ExtraCount==extra.Length,"merge close peaks");
            Eq(local.MassKg,local.Steel.Plan.Bars.Sum(b=>b.Length)*Math.PI*36*0.00000785);
            Check(local.Steel.Plan.Bars.Where(b=>b.Group=="Extra.TopX").All(b=>b.Length==2100),"merged extent");
            var auto=new IsoOptions(200,70,30,30,30,2,true,0,true,435,1,true,1);
            var choices=auto.Evaluate(model,cells,new[]{D},None);
            Check(choices.All(t=>t.Problem==null) && choices[0].Steel.Plan.Bars.Count<=choices[1].Steel.Plan.Bars.Count &&
                choices.Any(t=>t.Extension==522),"book and bar count");
            bool cancelled=false;
            try{auto.Evaluate(model,cells,new[]{D},new CancellationToken(true));}
            catch(OperationCanceledException){cancelled=true;}
            Check(cancelled,"cancel");
        }

        static BarPath Line(string name,double p,double z=170,double from=30,double to=5970,BarTypeSpec type=null)
        {
            return new BarPath(name,"TopX",type??D,new[]{new PointMm(from,p,z),new PointMm(to,p,z)},to-from);
        }
        internal static void Clearance()
        {
            var bar=Line("A",300);
            Check(BarClearance.FirstConflict(new[]{bar,Line("B",312)},None)==null,"touching");
            Check(BarClearance.FirstConflict(new[]{bar,Line("B",311)},None)!=null,"parallel penetration");
            var cross=new BarPath("C","TopY",D,new[]{new PointMm(400,0,174),new PointMm(400,1000,174)},1000);
            Check(BarClearance.FirstConflict(new[]{bar,cross},None)!=null,"crossing bars");
            var bend=new BarPath("U","Frame",D,new[]{new PointMm(0,0,0),new PointMm(200,0,0),
                new PointMm(200,0,150),new PointMm(0,0,150)},520);
            var hidden=new BarPath("D","TopY",D,new[]{new PointMm(183,-50,17),new PointMm(183,50,17)},100);
            Check(BarClearance.FirstConflict(new[]{bend,hidden},None)!=null,"bend envelope");
            var dense=Enumerable.Range(0,10000).Select(i=>Line(i.ToString(),i*100,170+(i%13)*.001)).ToArray();
            Check(BarClearance.FirstConflict(dense,None)==null,"dense separated");
        }

        static IsoFace Face(int id,double x0,double y0,double x1,double y1,double demand)
        {
            return new IsoFace(id,0,new[]{x0,x1,x1,x0},new[]{y0,y0,y1,y1},demand,3,2,1,true);
        }
        static IsoMap Map(SlabSnapshot host,params IsoFace[] faces)
        {return IsoMap.Create(host,faces,new IsoRegistration(0,0,0,0),None);}
        static void Reject(Action action)
        {
            bool refused=false;
            try{action();}catch(InvalidDataException){refused=true;}
            Check(refused,"unsafe comparison accepted");
        }
        internal static void Audit()
        {
            var host=Samples.Slab();
            var all=Face(1,0,0,6000,4000,4);
            var map=Map(host,all,Face(2,1000,110,2000,290,8),Face(3,4000,120,5000,270,4));
            var rods=new[]{Line("A",100),Line("B",300)};
            var survey=new IsoSurvey(host,rods,0,None);
            var balance=survey.Compare(map,0,0,None);
            Eq(balance.Provided(map.Patches[1]),Math.PI*36/20);
            Check(balance.Deficit==1 && balance.Unknown==1 && balance.Reserve==1,"bins");
            Check(survey.Compare(map,1,0,None).Deficit==3,"missing Y");
            Check(survey.Compare(map,0,1600,None).Unknown>balance.Unknown,"trim changes result");
            Reject(()=>survey.Compare(Map(host,Face(1,0,0,5900,4000,2)),0,0,None));
            var conflict=new IsoSurvey(host,new[]{rods[0],Line("dup",101)},0,None);
            Reject(()=>conflict.Compare(map,0,0,None));
            var other=Line("other",100,130,30,5970,Samples.D10);
            foreach(var set in new[]{new[]{rods[0],rods[1],other},new[]{other,rods[1],rods[0]}})
                Eq(new IsoSurvey(host,set,0,None).Compare(map,0,0,None).Provided(map.Patches[1]),Math.PI*25/20);
            var hole=Samples.Slab(new RectMm(500,250,600,450),1000,1000);
            var patches=Map(hole,Face(1,0,0,1000,1000,4),Face(2,100,200,550,240,8));
            var actual=new IsoSurvey(hole,new[]{Line("1",200,170,10,990),Line("2",600,170,10,990),
                Line("3",1,170,10,990),Line("4",300,170,10,990),Line("5",400,1,10,990)},0,None);
            var split=actual.Compare(patches,0,0,None);
            Check(split.Partial && actual.Skipped==3 && split.Deficit==1,"partial holes and outside steel");
            Eq(split.Provided(patches.Patches[1]),Math.PI*36/40);
        }
    }
}
