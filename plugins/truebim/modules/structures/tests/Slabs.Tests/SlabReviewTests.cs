using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.Tests
{
    internal static class SlabReviewTests
    {
        static void Check(bool ok,string detail) {if(!ok)throw new Exception("Slab review: "+detail);}
        static readonly CancellationToken None=CancellationToken.None;
        static SlabSnapshot Host(IEnumerable<RectMm> holes)
        {
            var h=Samples.Slab(angle:Math.PI/7);
            return new SlabSnapshot(h.Key,h.Name,12000,8000,300,h.Origin,h.AxisX,h.AxisY,holes);
        }

        static SlabSettings Input(FrameSpec frame,OpeningPolicy rules=null,IDictionary<int,FrameSpec> custom=null)
        {
            var g=Samples.Grid();
            return new SlabSettings(g,g,g,g,20,20,50,true,true,2,25,frame,100,null,true,custom,rules);
        }

        static void CheckChanges()
        {
            var openings=Enumerable.Range(0,21).Select(i=>{
                double x=500+(i%7)*1500,y=500+(i/7)*1800;
                return new RectMm(x,y,x+400,y+500);
            }).ToArray();
            SlabSnapshot previous=null;
            foreach(int count in new[]{12,14,21})
            {
                var host=Host(openings.Skip(21-count).Reverse());
                var f=Samples.Frame(FrameMode.Straight,z:72);
                var result=Samples.Good(host,Input(f));
                Check(result.Bars.Count(b=>b.Group=="Frame")==8*count,"all openings at "+count);
                if(previous!=null)
                {
                    for(int i=0;i<previous.Openings.Count;i++)
                    {
                        int id=OpeningIdentity.Match(previous,i,host);
                        Check(id>=0 && host.Openings[id]==previous.Openings[i],"renumbered opening");
                    }
                    Check(OpeningIdentity.Match(host,0,previous)==-1,"added opening");
                }
                previous=host;
            }
            var changed=Host(new[]{new RectMm(501,500,901,1000)});
            Check(OpeningIdentity.Match(previous,0,changed)==-1,"moved opening is not inherited");
            var one=Host(new[]{new RectMm(500,500,900,1000,"stable")});
            var replaced=Host(new[]{new RectMm(500,500,900,1000,"new")});
            Check(OpeningIdentity.Match(one,0,replaced)==-1,"new element at the same coordinates");
            Check(OpeningIdentity.Match(one,0,one)==0,"matching opening identifier and geometry");
        }

        static void Rows()
        {
            for(int count=1;count<=3;count++)
            {
                var sides=new SideDimensions[4];
                sides[0]=new SideDimensions(45,180,count,35);
                var scheme=new FrameSpec(FrameMode.Straight,Samples.D10,35,200,0,60,sides);
                var plan=Samples.Good(Host(new[]{Samples.Hole}),Input(scheme));
                var rows=plan.Bars.Where(b=>b.Key.StartsWith("Frame:X0:")).ToArray();
                Check(rows.Length==2*count && plan.Bars.Count(b=>b.Group=="Frame")==6+2*count,"manual count");
                for(int i=0;i<count;i++)
                {
                    Check(rows[i*2].Points[0].X==1155-i*35 && rows[i*2+1].Points[0].X==1155-i*35 &&
                        rows[i*2].Points[0].Z==72 && rows[i*2+1].Points[0].Z==228,"manual offsets");
                }
            }
            var invalid=new SideDimensions[4];
            invalid[2]=new SideDimensions(null,null,2,9);
            var failure=SlabEngine.Build(Host(new[]{Samples.Hole}),
                Input(new FrameSpec(FrameMode.Straight,Samples.D10,35,200,0,60,invalid)),None);
            Check(!failure.IsValid && failure.Errors[0].StartsWith("[Frame.Side2.Pitch]") &&
                failure.Bars.Count==0 && failure.Elements.Count==0 && failure.Diagnostic.Sketch.Count>0,
                "diagnostic paths are separate");
        }

        static void Piers()
        {
            var host=Host(new[]{Samples.Hole,new RectMm(2100,800,2700,1200)});
            var straight=Samples.Frame(FrameMode.Straight,z:60);
            var clash=SlabEngine.Build(host,Input(straight),None);
            Check(!clash.IsValid && clash.Diagnostic.Opening!=clash.Diagnostic.Other &&
                clash.Diagnostic.First!=null && clash.Diagnostic.Second!=null && clash.Diagnostic.Location.HasValue &&
                !clash.Errors[0].Contains("Frame:"),"real pair");
            var high=Samples.Frame(FrameMode.Straight,z:100);
            var pinned=new Dictionary<int,FrameSpec>{{1,high}};
            var different=Samples.Good(host,Input(straight,null,pinned));
            Check(different.Bars.Count(b=>b.Group=="Frame")==16,"same plan, separate elevations");
            var gap=new OpeningPolicy(null,31,false,null,null);
            Check(!SlabEngine.Build(host,Input(straight,gap,pinned),None).IsValid,"requested clearance");
            var merge=new OpeningPolicy(null,0,true,200,1900);
            var merged=Samples.Good(host,Input(straight,merge));
            Check(merged.Bars.Count(b=>b.Group=="Frame")==12 &&
                merged.Bars.Count(b=>b.Group=="Frame" && b.Length==1900)==4,"collinear continuous framing");
            foreach(var bad in new[]{new OpeningPolicy(null,0,true,201,1900),new OpeningPolicy(null,0,true,200,1899),
                new OpeningPolicy(null,0,true,null,1900)})
                Check(!SlabEngine.Build(host,Input(straight,bad),None).IsValid,"missing anchor / stock limit");
            var grid=Host(Enumerable.Range(0,9).Select(i=>{
                double x=1000+(i%3)*1000,y=1000+(i/3)*1000;
                return new RectMm(x,y,x+400,y+400);
            }));
            foreach(double threshold in new[]{599d,600,601})
            {
                var rule=new OpeningPolicy(threshold,0,false,null,null);
                var result=SlabEngine.Build(grid,Input(straight,rule),None);
                Check(result.IsValid==(threshold<=600),"3x3 threshold "+threshold);
                if(!result.IsValid)
                {
                    Check(result.Errors[0].Contains("600"),"pier measurement");
                    var assignments=Enumerable.Range(0,9).ToDictionary(i=>i,i=>straight);
                    Samples.Good(grid,Input(straight,rule,assignments));
                }
            }
            var edge=Samples.Frame(FrameMode.U,60,280,200,40);
            var g=Samples.Grid();
            var diagnostic=SlabEngine.Build(host,new SlabSettings(g,g,g,g,20,20,50,true,true,2,25,Samples.None,100,edge),None);
            Check(!diagnostic.IsValid && !diagnostic.Errors[0].Contains("Bottom") && diagnostic.Errors[0].Contains("ось №"),
                "named grid conflict");
        }

        static SlabSettings Edges(bool enabled,double leg=160,double height=65,bool follow=false)
        {
            var g=Samples.Grid();
            return new SlabSettings(g,g,g,g,20,20,50,true,true,2,25,Samples.None,100,
                new FrameSpec(FrameMode.U,Samples.D10,55,leg,200,height,null,follow,enabled));
        }

        static void Diagonal()
        {
            var h=Samples.Slab(angle:Math.PI/7);
            var outline=new[]{new PointMm(0,0,0),new PointMm(6000,0,0),new PointMm(6000,3000,0),
                new PointMm(5000,4000,0),new PointMm(0,4000,0)};
            Func<IEnumerable<PointMm>,RectMm[],SlabSnapshot> make=(poly,holes)=>new SlabSnapshot(h.Key,h.Name,
                6000,4000,240,h.Origin,h.AxisX,h.AxisY,holes,poly);
            var host=make(outline,new RectMm[0]);
            var refusal=SlabEngine.Build(host,Edges(false),None);
            Check(!refusal.IsValid && refusal.Diagnostic.OutlineEdge==2,"skew requires opt-in");
            var follow=SlabEngine.Build(host,Edges(true,follow:true),None);
            Check(!follow.IsValid && follow.Diagnostic.OutlineEdge==2,"ambiguous step");
            var noisy=outline.ToArray();
            noisy[3]=new PointMm(5000-1e-8,4000,0);
            Check(Samples.Good(make(noisy,new RectMm[0]),Edges(true)).Bars
                .First(b=>b.Key.StartsWith("Edge:P2:")).Points[1].Z==77,"stable layer at 45 degrees");
            foreach(var ring in new[]{outline,outline.Reverse().ToArray()})
            {
                var plan=Samples.Good(make(ring,new RectMm[0]),Edges(true));
                var skew=plan.Bars.Where(b=>b.Points.Count==4 && Math.Abs(b.Points[0].Y-b.Points[1].Y)>1 &&
                    Math.Abs(b.Points[0].X-b.Points[1].X)>1).ToArray();
                Check(skew.Length==7,"diagonal row count");
                foreach(var bar in skew)
                {
                    var web=bar.Points[1];var end=bar.Points[0];
                    Check(Math.Abs((9000-web.X-web.Y)/Math.Sqrt(2)-55)<1e-6 &&
                        Math.Abs((9000-end.X-end.Y)/Math.Sqrt(2)-215)<1e-6,"edge normal and offset");
                    Check(web.Z==77 && bar.Points[2].Z==163,"skew layer");
                }
                Check(Math.Abs(Math.Abs(skew[1].Points[1].X-skew[0].Points[1].X)*Math.Sqrt(2)-200)<1e-6,
                    "pitch along edge");
            }
            var near=make(outline,new[]{new RectMm(5310,3300,5390,3390)});
            var pier=SlabEngine.Build(near,Edges(true),None);
            Check(!pier.IsValid && pier.Diagnostic.Other==0,"skew leg in opening "+string.Join(" ",pier.Errors));
            Check(!SlabEngine.Build(host,Edges(true,4500),None).IsValid,"far edge");
            Check(!SlabEngine.Build(host,Edges(true,height:30),None).IsValid,"3D collision");
            var a=new BarPath("a","Frame",Samples.D10,new[]{new PointMm(0,0,0),new PointMm(300,300,0)},424);
            var parallel=new BarPath("b","Frame",Samples.D10,new[]{new PointMm(0,100,0),new PointMm(300,400,0)},424);
            var c=new BarPath("c","Frame",Samples.D10,new[]{new PointMm(0,100,0),new PointMm(300,-200,0)},424);
            Check(BarClearance.FirstConflict(new[]{a,parallel},None)==null && BarClearance.FirstConflict(new[]{a,c},None)!=null,
                "oblique overlap of boxes and real axes");
        }
        internal static void Run() {Rows();Piers();CheckChanges();Diagonal();}
    }
}
