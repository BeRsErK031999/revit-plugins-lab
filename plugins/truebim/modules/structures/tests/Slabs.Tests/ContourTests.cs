using System;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.Tests
{
    static class ContourTests
    {
        static SlabSnapshot Host(params RectMm[] holes)
        {
            var sample=Samples.Slab();
            return new SlabSnapshot("key","Test",6000,4000,240,sample.Origin,sample.AxisX,sample.AxisY,holes);
        }

        static void Check(bool value,string label)
        {
            if(!value)throw new Exception(label);
        }

        static void CompensationBoundary(int cut, double diameter, double trim, int rows)
        {
            // The opening starts and ends halfway between axes of the top X mesh.
            var hole = new RectMm(1800, 6050, 3000, 6050 + cut * 100);
            var slab = Samples.Slab(hole, 6000, hole.Y1 + 6050, 400);
            var grid = new GridSpec(true, new BarTypeSpec("main", "Main", diameter, 4 * diameter), 100, 100);
            var trimType = new BarTypeSpec("trim", "Trim", trim, 4 * trim);
            var frame = Samples.Frame(FrameMode.Compensation, 60, 200, 40, 120, trimType);
            var off = Samples.Disabled;
            foreach (bool group in new[] { false, true })
            {
                var settings = new SlabSettings(grid, off, off, off, 25, 25, 50, true, true, 2, 25,
                    frame, 100, null, group);
                Check(OpeningCompensation.CutCount(slab, settings, hole, grid, true) == cut, "Interrupted axes");
                var plan = SlabEngine.Build(slab, settings, CancellationToken.None);
                if (rows > 128)
                {
                    Check(!plan.IsValid && plan.Errors.Any(e => e.StartsWith("[Frame.Type]")), "Compensation row limit");
                    continue;
                }
                string label = "Rows per side for " + cut + " x " + diameter + " with trim " + trim;
                Check(plan.IsValid, label + " " + string.Join(", ", plan.Errors));
                var bars = plan.Bars.Where(b => b.Group == "Frame").ToArray();
                Check(bars.Count(b => b.Points[0].Y < hole.Y0) == rows &&
                      bars.Count(b => b.Points[0].Y > hole.Y1) == rows &&
                      plan.Elements.Where(b => b.Group == "Frame").Sum(b => b.Positions) == 2 * rows, label);
            }
        }

        internal static void Run()
        {
            CompensationBoundary(98, 18, 14, 81);
            CompensationBoundary(98, 17.9999, 14, 81);
            CompensationBoundary(98, 18.0001, 14, 82);
            CompensationBoundary(50, 22, 10, 121);
            CompensationBoundary(64, 20, 10, 128);
            CompensationBoundary(65, 20, 10, 130);
            Check(Math.Abs(SteelReference.Area(12)*5-5.654866776)<1e-8,"Area by spacing");
            var lengths=SteelReference.Lengths(12,435,1,1,false);
            Check(lengths[0]==522 && lengths[1]==522 && lengths[2]==627,"Anchorage and lap");
            var minima=SteelReference.Lengths(8,350,1,.1,true);
            Check(minima[1]==200 && minima[2]==250,"Detailing minima");
            try { SteelReference.Lengths(12,435,1,1.1,false);throw new Exception("Invalid ratio"); }
            catch(ArgumentOutOfRangeException){}
            var a=Samples.Hole;
            var b=new RectMm(3600,800,4200,1200);
            var slab=Host(b,a);
            var plan=Samples.Good(slab,Samples.Config());
            Check(plan.Bars.Count==120 && slab.Openings[0]==a,"Ordered cut list");
            var row=plan.Bars.Where(t=>t.Group=="TopX" && t.Points[0].Y==900).ToArray();
            Check(row.Length==3 && row[1].Points[0].X==1825 && row[1].Points[1].X==3575,"Pier segment");
            var frame=Samples.Frame(FrameMode.Compensation,35,200,40,60);
            var config=Samples.Config(frame:frame);
            var comp=Samples.Good(slab,config);
            // 2x12 cut per X layer, 3x12 per Y. Two bars of 10 per X side, three per Y side.
            Check(comp.Bars.Count(t=>t.Group=="Frame")==40,"Compensation per opening, layer and side");
            var large=new BarTypeSpec("large","large",30,90);
            Check(OpeningCompensation.Compare(slab,config,new[]{large,Samples.D10,Samples.Steel},
                CancellationToken.None)==Samples.Steel,"Rank by total nominal volume, exclude invalid cover");
            Check(OpeningCompensation.Compare(slab,config,new[]{large},CancellationToken.None)==null,
                "Do not suggest types outside the allowed set");
            var thin=new BarTypeSpec("rib","rib",12,48,Guid.Empty,8);
            var low=Samples.Config(new GridSpec(true,thin,200,100),frame);
            Check(Samples.Good(slab,low).Bars.Count(t=>t.Group=="Frame")==16,"Nominal diameter for areas");
            var g=Samples.Grid();
            var grouped=new SlabSettings(g,g,g,g,20,20,50,true,true,2,25,Samples.None,100,null,true);
            var sets=Samples.Good(Host(),grouped);
            Check(sets.Elements.Count==4 && sets.Elements.Sum(p=>p.Positions)==100,"Four native Rebar sets");
            var pieces=Samples.Good(slab,grouped);
            Check(pieces.Bars.Count==120 && pieces.Elements.Sum(p=>p.Positions)==pieces.Bars.Count,"Partial runs");
            int current=0;
            foreach(var item in pieces.Elements)
                for(int member=0;member<item.Positions;member++)
                {
                    var actual=pieces.Bars[current++];
                    for(int i=0;i<2;i++)
                    {
                        var p=item.Points[i];var q=actual.Points[i];bool x=item.Group.EndsWith("X");
                        Check(q.X==p.X+(x?0:item.Pitch*member) && q.Y==p.Y+(x?item.Pitch*member:0)
                            && q.Z==p.Z,"Array member must match preview");
                    }
                }
            var off=Samples.Disabled;
            var custom=new System.Collections.Generic.Dictionary<int,FrameSpec>{{1,Samples.None}};
            var partly=new SlabSettings(g,g,g,g,20,20,50,true,true,2,25,frame,100,null,false,custom);
            custom.Clear();
            var one=Samples.Good(slab,partly);
            Check(one.Bars.Count(t=>t.Group=="Frame")==20 && one.Warnings.Count>=2,"Individual framing, isolated settings");
            var onlyTop=new SlabSettings(g,off,off,off,20,20,50,true,true,2,25,frame,100);
            Check(Samples.Good(slab,onlyTop).Bars.Where(t=>t.Group=="Frame").All(t=>t.Points[0].Z==180),
                "Only interrupted layers get compensation");
            Check(!SlabEngine.Build(Host(a,a),config,CancellationToken.None).IsValid,"Coincident holes");
            var close=Host(a,new RectMm(1980,800,2480,1200));
            Check(!SlabEngine.Build(close,config,CancellationToken.None).IsValid,"Overlapping frame envelopes");
            var edge=Samples.Frame(FrameMode.U,60,280,200,60);
            var both=new SlabSettings(g,g,g,g,20,20,50,true,true,2,25,frame,100,edge);
            var full=Samples.Good(slab,both);
            Check(full.Bars.Any(p=>p.Key.StartsWith("Edge:") && p.Points.Count==4),"Outer edge U");
            Check(full.Bars.All(p=>p.Points.All(t=>t.X>=50 && t.X<=5950 && t.Y>=50 && t.Y<=3950)),
                "Perimeter bounds");
            var dimensions=new SideDimensions[4];
            dimensions[0]=new SideDimensions(45,180);
            var revised=new FrameSpec(FrameMode.Compensation,Samples.D10,35,200,40,60,dimensions);
            dimensions[0]=new SideDimensions(10,180);
            var adjusted=Samples.Good(Host(a),Samples.Config(frame:revised));
            var left=adjusted.Bars.Single(p=>p.Key=="Frame:X0:0:T");
            var right=adjusted.Bars.Single(p=>p.Key=="Frame:X1:0:T");
            Check(left.Points[0].X==1155 && left.Length==760 && right.Points[0].X==1835 && right.Length==800,
                "Per-side dimensions are immutable and inherited independently");
            var bad=new FrameSpec(FrameMode.U,Samples.D10,35,200,200,60,dimensions);
            Check(!SlabEngine.Build(Host(a),Samples.Config(frame:bad),CancellationToken.None).IsValid,
                "Override cannot violate opening cover");
            var fromGrid=new FrameSpec(FrameMode.U,Samples.D10,60,280,0,60,followMesh:true);
            var mesh=new SlabSettings(g,Samples.Grid(150),Samples.Grid(250),g,20,20,50,true,true,2,25,Samples.None,100,fromGrid);
            var around=Samples.Good(Host(),mesh);
            var x0=around.Bars.Where(t=>t.Key.StartsWith("Edge:X0:")).ToArray();
            var y0=around.Bars.Where(t=>t.Key.StartsWith("Edge:Y0:")).ToArray();
            Check(x0[1].Points[0].Y-x0[0].Points[0].Y==200 && y0[1].Points[0].X-y0[0].Points[0].X==150,
                "Perimeter follows the tighter incoming grid on each face");
            var missing=new SlabSettings(g,off,g,off,20,20,50,true,true,2,25,Samples.None,100,fromGrid);
            Check(!SlabEngine.Build(Host(),missing,CancellationToken.None).IsValid,"Missing transverse mesh");
            for(int i=1;i<200;i++)
            {
                var test=new GridSpec(true,Samples.Steel,100+i,100);
                var settings=Samples.Config(test);
                int actual=OpeningCompensation.CutCount(slab,settings,a,test,true);
                int expected=0;
                for(double y=100;y<=4000-56;y+=test.Step)
                    if(GridLayout.Clip(true,y,a,25,31).Split)expected++;
                Check(actual==expected,"Cut counting agrees with clipping");
            }
        }
    }
}
