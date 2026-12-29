using System;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.Tests
{
    internal static class PolygonTests
    {
        static PointMm P(double x,double y) { return new PointMm(x,y,0); }
        static readonly PointMm[] U = {
            P(0,0),P(6000,0),P(6000,4000),P(4000,4000),
            P(4000,1400),P(2000,1400),P(2000,4000),P(0,4000)
        };

        static SlabSnapshot Slab(PointMm[] ring,params RectMm[] holes)
        {
            var host=Samples.Slab(angle:Math.PI/6);
            return new SlabSnapshot(host.Key,host.Name,6000,4000,240,host.Origin,host.AxisX,host.AxisY,holes,ring);
        }

        static void Check(bool ok,string reason)
        {
            if(!ok)throw new Exception("Polygon: "+reason);
        }

        static void Reject(SlabSnapshot slab,SlabSettings settings,string field)
        {
            var plan=SlabEngine.Build(slab,settings,CancellationToken.None);
            Check(!plan.IsValid && plan.Bars.Count==0 && plan.Errors.Any(e=>e.StartsWith("["+field+"]")),
                field+" expected, got "+string.Join(", ",plan.Errors));
        }

        static BarPath[] Row(LayoutPlan plan,double y)
        {
            return plan.Bars.Where(t=>t.Group=="TopX" && t.Points[0].Y==y).ToArray();
        }

        static void Heights()
        {
            var g=Samples.Grid();
            var slab=Samples.Slab(Samples.Hole,height:240);
            foreach(bool edge in new[]{false,true})
            {
                var f=edge?Samples.Frame(FrameMode.U,60,280,200,40):Samples.Frame(FrameMode.U,35,200,200,40);
                var input=new SlabSettings(g,g,g,g,20,20,50,true,true,2,25,edge?Samples.None:f,100,edge?f:null);
                var plan=SlabEngine.Build(slab,input,CancellationToken.None);
                Check(!plan.IsValid && OffsetSearch.CanSearch(slab,input,plan),"missing adjustment");
                var proposal=OffsetSearch.Find(slab,input,plan,CancellationToken.None);
                Check(proposal!=null && proposal.Field==(edge?"Edge.ZInset":"Frame.ZInset") &&
                    proposal.Before==40 && proposal.After==51 && f.ZInset==40,"nearest safe single-field adjustment");
                var issue=edge?"[Clash] Edge:X0:0 и BottomX:0":"[Clash] Frame:X0:0 и TopY:7";
                var clash=new LayoutPlan(new BarPath[0],new[]{issue},new string[0],slab.Key,1);
                Check(OffsetSearch.Find(slab,input,clash,CancellationToken.None).After==51,"clash keys");
                try
                {
                    OffsetSearch.Find(slab,input,plan,new CancellationToken(true));
                    throw new Exception("Offset search ignored cancellation");
                }
                catch(OperationCanceledException) { }
            }
            var noRoom=Samples.Slab(Samples.Hole,height:90);
            var invalid=Samples.Config(frame:Samples.Frame(FrameMode.U,z:40));
            Check(!OffsetSearch.CanSearch(noRoom,invalid,SlabEngine.Build(noRoom,invalid,CancellationToken.None)),
                "height impossible even without the mesh");
            var good=Samples.Config(frame:Samples.Frame(FrameMode.U,z:55));
            Check(!OffsetSearch.CanSearch(slab,good,Samples.Good(slab,good)),"already valid");
            var tooDeep=Samples.Config(frame:Samples.Frame(FrameMode.U,z:150));
            var correction=OffsetSearch.Find(slab,tooDeep,SlabEngine.Build(slab,tooDeep,CancellationToken.None),CancellationToken.None);
            Check(correction!=null && correction.After==94,"nearest reduced inset");
            var two=Slab(U,new RectMm(450,1700,1050,2300),new RectMm(4550,1700,5150,2300));
            var fixedFrames=new System.Collections.Generic.Dictionary<int,FrameSpec>{{0,invalid.Frame}};
            var pinned=new SlabSettings(g,g,g,g,20,20,50,true,true,2,25,good.Frame,100,null,false,fixedFrames);
            var blocked=SlabEngine.Build(two,pinned,CancellationToken.None);
            Check(!blocked.IsValid && !OffsetSearch.CanSearch(two,pinned,blocked),"pinned opening cannot be adjusted");
            var pinnedClash=new LayoutPlan(new BarPath[0],new[]{"[Clash] Frame:X0:0 и TopY:0"},new string[0],two.Key,1);
            Check(!OffsetSearch.CanSearch(two,pinned,pinnedClash),"clash on pinned opening");
            fixedFrames[0]=good.Frame;
            var mixed=new SlabSettings(g,g,g,g,20,20,50,true,true,2,25,invalid.Frame,100,null,false,fixedFrames);
            var eligible=SlabEngine.Build(two,mixed,CancellationToken.None);
            var solution=OffsetSearch.Find(two,mixed,eligible,CancellationToken.None);
            Check(solution!=null && mixed.ForOpening(0).ZInset==55 && mixed.ForOpening(1).ZInset==40,
                "only common frame is eligible in a mixed set");
        }

        public static void Run()
        {
            Heights();
            var data=U.ToArray();
            var host=Slab(data);
            data[0]=P(10,10);
            Check(!host.IsRectangular && host.Outline[0].X==0 && Samples.Slab().IsRectangular,"snapshot");
            var simple=Samples.Good(host,Samples.Config());
            Check(simple.Bars.Count==126,"U-shaped plate");
            var lower=Row(simple,1300);
            var upper=Row(simple,1500);
            Check(lower.Length==1 && lower[0].Length==5800 && upper.Length==2 &&
                upper[0].Points[1].X==1900 && upper[1].Points[0].X==4100,"end cover at reentrant corner");
            Check(simple.Bars.Single(b=>b.Group=="TopY" && b.Points[0].X==2100).Points[1].Y==1300,
                "Y cover at internal return");
            var reverse=Samples.Good(Slab(U.Reverse().ToArray()),Samples.Config());
            Check(simple.Bars.Select(t=>t.Length).SequenceEqual(reverse.Bars.Select(t=>t.Length)),"winding");
            var narrow=Samples.Grid(1000,335);
            Check(Row(Samples.Good(host,Samples.Config(narrow,side:50)),1335).Length==1,"full span");
            Check(Row(Samples.Good(host,Samples.Config(narrow,side:60)),1335).Length==2,
                "cache must invalidate when the side cover changes without changing the row count");
            Check(Row(Samples.Good(host,Samples.Config(Samples.Grid(1000,344))),1344).Length==1,
                "tangent contact at exact side cover");

            var hole=new RectMm(450,1700,1050,2300);
            var pierced=Slab(U,hole);
            var g=Samples.Grid();
            var grouped=new SlabSettings(g,g,g,g,20,20,50,true,true,2,25,Samples.None,100,null,true);
            var pieces=Samples.Good(pierced,grouped);
            var cut=Row(pieces,1900);
            Check(pieces.Bars.Count==140 && pieces.Elements.Sum(t=>t.Positions)==140 &&
                cut.Length==3 && cut[0].Points[1].X==425 && cut[1].Points[0].X==1075 &&
                cut[1].Points[1].X==1900 && cut[2].Points[0].X==4100,"multiple cuts and native arrays");
            var section=GridLayout.Section(pierced,true,1900);
            Check(section.Count==3 && section[0].End==450 && section[1].Start==1050 &&
                section[1].End==2000 && section[2].Start==4000 && section[2].End==6000,"section voids");
            foreach(var mode in new[]{FrameMode.Straight,FrameMode.Compensation,FrameMode.U})
            {
                var config=Samples.Config(frame:Samples.Frame(mode,40,160,40,65));
                var framed=Samples.Good(pierced,config);
                Check(framed.Bars.Any(b=>b.Group=="Frame"),"frame "+mode);
            }
            Reject(Slab(U,new RectMm(950,1700,1750,2300)),Samples.Config(frame:
                Samples.Frame(FrameMode.Straight,40,300,200,65)),"Frame.Extension");
            var perimeter=new SlabSettings(g,g,g,g,20,20,50,true,true,2,25,Samples.None,100,
                Samples.Frame(FrameMode.U,55,160,200,65));
            var outside=Samples.Good(host,perimeter).Bars.Where(b=>b.Group=="Frame").ToArray();
            Check(outside.Select(b=>b.Key.Substring(0,b.Key.LastIndexOf(':'))).Distinct().Count()==8,
                "all eight edges framed");
            Check(outside.Any(b=>b.Points[1].Y==1345 && b.Points[0].Y==1185) &&
                outside.Any(b=>b.Points[1].X==1945 && b.Points[0].X==1785) &&
                outside.Any(b=>b.Points[1].X==4055 && b.Points[0].X==4215),
                "inward legs at the three notch edges");
            Check(outside.Where(b=>b.Points[0].X!=b.Points[1].X).All(b=>b.Points[0].Z==77) &&
                outside.Where(b=>b.Points[0].Y!=b.Points[1].Y).All(b=>b.Points[0].Z==65),
                "U legs on perpendicular edges separated by diameter plus gap");
            var fromMesh=new SlabSettings(g,Samples.Grid(150),g,g,20,20,50,true,true,2,25,Samples.None,100,
                new FrameSpec(FrameMode.U,Samples.D10,55,160,0,65,followMesh:true));
            var notch=Samples.Good(host,fromMesh).Bars.Where(b=>b.Group=="Frame" && b.Points[1].Y==1345).ToArray();
            Check(notch.Length>1 && notch[1].Points[1].X-notch[0].Points[1].X==150,
                "reentrant edge follows tighter incoming mesh");
            var cw=Samples.Good(Slab(U.Reverse().ToArray()),perimeter);
            Check(cw.Bars.Count(b=>b.Group=="Frame")==outside.Length,"winding-independent stirrups");
            Reject(host,new SlabSettings(g,g,g,g,20,20,50,true,true,2,25,Samples.None,100,
                Samples.Frame(FrameMode.U,55,1450,200,65)),"Edge.Extension");
            Reject(Slab(U,new RectMm(2150,1550,2600,1700)),Samples.Config(),"Opening");
            Reject(Slab(U,new RectMm(1700,1550,4200,1700)),Samples.Config(),"Opening");
            Reject(Slab(U,new RectMm(1520,1550,1950,1700)),Samples.Config(),"OpeningCover");
            Reject(Slab(new[]{P(0,0),P(6000,4000),P(0,4000),P(6000,0)}),Samples.Config(),"Slab");
            Reject(Slab(new[]{P(0,0),P(6000,0),P(3000,0),P(0,4000)}),Samples.Config(),"Slab");

            var bevel=Slab(new[]{P(0,0),P(6000,0),P(4000,4000),P(0,4000)});
            Reject(bevel,perimeter,"Edge");
            var sloped=Samples.Good(bevel,Samples.Config());
            foreach(var b in sloped.Bars)
            {
                var end=b.Points[1];
                var alongX=b.Group.EndsWith("X");
                double x=end.X+(alongX?100:56), y=end.Y+(alongX?56:100);
                Check(x+.5*y<=6000.000001 && x<=6000.000001 && y<=4000.000001,"skew face clearance");
            }
            var lShape=Slab(new[]{P(0,0),P(6000,0),P(6000,2000),P(3000,2000),P(3000,4000),P(0,4000)});
            Check(Row(Samples.Good(lShape,Samples.Config()),2100).Single().Points[1].X==2900,"L-outline");
        }
    }
}
