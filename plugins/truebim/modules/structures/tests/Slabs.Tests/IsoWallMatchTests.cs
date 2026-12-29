using System;
using System.IO;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    internal static class IsoWallMatchTests
    {
        static void Check(bool valid, string detail)
        {
            if (!valid) throw new Exception("Wall alignment. " + detail);
        }

        public static void Run()
        {
            const string asp = "examples/As-demo.asp", csv = "examples/As-demo-report.csv";
            var token = CancellationToken.None;
            var walls = IsoWalls.Open(asp, csv, token);
            var zero = new PointMm(0,0,0);
            var window = new RectMm(1000,1000,2000,2000);
            var shape = new VerticalSection(3000,200,3000,new[] { window });
            // A 90 degree turn plus translation in all three axes and two
            // different normal orientations in the same source.
            var first = new IsoWallTarget("1",shape,new PointMm(12000,5000,3500),90);
            var next = new IsoWallTarget("2",new VerticalSection(5000,200,3000,new RectMm[0]),
                new PointMm(12000,8000,3500),90+Math.Atan2(4,3)*180/Math.PI);
            var last = new IsoWallTarget("3",new VerticalSection(3000,200,3000,new RectMm[0]),
                new PointMm(8000,5000,3500),90);
            var targets = new[] { first,next,last };
            var result = IsoWallMatch.Create(walls,targets,zero,0,token);
            Check(result.All(t=>t.Ready) && result[0].Cells.Count==8 && result[1].Cells.Count==1 &&
                result[2].Cells.Count==1, "two angles and an opening");
            var p = result[0].Cells.First(c=>c.Panel.Id==walls.Panels[0].Id);
            Check(p.Reversed && p.VerticalAxis==1 && p.Value(false,WallFace.Positive)==1 &&
                p.Value(false,WallFace.Negative)==4 && p.Value(true,WallFace.Maximum)==6,"reverse normal");
            var world = p.Point(0,WallFace.Positive);
            Check(Math.Abs(world.X-11900)<1e-6 && world.Z==3500 && world.Y==5000,"on actual face");
            Check(!result[2].Cells[0].Reversed && result[2].Cells[0].Value(false,WallFace.Positive)==7 &&
                result[2].Cells[0].Value(false,WallFace.Maximum)==9,"forward normal");
            Check(result[1].Cells[0].Value(true,WallFace.Maximum)==8,"slanted plan");
            var extra = new IsoWallTarget("4",shape,first.Start,90);
            Check(IsoWallMatch.Create(walls,new[]{ first,extra },zero,0,token).All(c=>!c.Ready && c.Cells.Count==0),"ambiguous");
            Check(IsoWallMatch.Create(walls,targets,new PointMm(0,0,500),0,token).All(c=>!c.Ready),"wrong elevation");
            var missing = new IsoWallTarget("5",last.Shape,first.Start,90);
            Check(!IsoWallMatch.Create(walls,new[]{ missing },zero,0,token)[0].Ready,"missing opening");
            var displaced = new IsoWallTarget("6",new VerticalSection(3000,200,3000,new[] {
                new RectMm(500,500,1500,1500) }),first.Start,90);
            Check(IsoWallMatch.Create(walls,new[]{ displaced },zero,0,token)[0].Error.Contains("проём"),"opening mismatch");
            var thick = new IsoWallTarget("7",new VerticalSection(3000,230,3000,new[] { window }),first.Start,90);
            Check(IsoWallMatch.Create(walls,new[]{ thick },zero,0,token)[0].Error.Contains("Толщина"),"wrong thickness");
            try { IsoWallMatch.Create(IsoWalls.Open(asp,null,token),targets,zero,0,token); throw new Exception("unverified"); }
            catch (InvalidDataException ex) { Check(ex.Message.Contains("CSV"),"required table"); }
            try { IsoWallMatch.Create(walls,targets,zero,0,new CancellationToken(true)); throw new Exception("cancellation"); }
            catch (OperationCanceledException) { }
            Console.WriteLine("PASS  Matched wall faces in Revit coordinates, rotated selection, openings and guards");
        }
    }
}
