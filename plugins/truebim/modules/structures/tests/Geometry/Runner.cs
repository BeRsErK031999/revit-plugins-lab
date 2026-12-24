using System;
using System.Linq;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Revit;

internal static class GeometryRunner
{
    const double Z = -153.25;
    const double H = 200;
    const double Complete = 6000 * 4000 * H;
    const double Cut = Complete - 600 * 400 * H;
    static int checks;
    static int rejected;

    static PointMm[] Box(double x, double y, double length, double width, double elevation)
    {
        return new[] { new PointMm(x, y, elevation), new PointMm(x + length, y, elevation),
                       new PointMm(x + length, y + width, elevation), new PointMm(x, y + width, elevation) };
    }

    static PointMm Pose(PointMm p, double degrees)
    {
        double angle = degrees * Math.PI / 180;
        return new PointMm(132547.375 + p.X * Math.Cos(angle) - p.Y * Math.Sin(angle),
                          -723881.125 + p.X * Math.Sin(angle) + p.Y * Math.Cos(angle), p.Z);
    }

    static PointMm[] Permute(PointMm[] loop, int index, double angle)
    {
        return Enumerable.Range(0, 4)
            .Select(i => Pose(loop[(index + (index < 4 ? i : 4 - i)) % 4], angle)).ToArray();
    }

    static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception("FAILED: " + description);
        checks++;
    }

    static bool Near(double a, double b) { return Math.Abs(a - b) <= 1e-6; }

    static bool Same(PointMm a, PointMm b)
    {
        return Near(a.X, b.X) && Near(a.Y, b.Y) && Near(a.Z, b.Z);
    }

    static void Reject(string scenario, PointMm[][] upper, PointMm[][] lower, double volume)
    {
        try { SlabGeometry.Parse("test", "test", upper, lower, volume); }
        catch (InvalidOperationException ex)
        {
            Check(!String.IsNullOrWhiteSpace(ex.Message), "diagnostic " + scenario);
            ++rejected;
            return;
        }
        throw new Exception("Expected rejection: " + scenario);
    }

    static void Permutations(double angle, bool square)
    {
        int length = square ? 4000 : 6000;
        var upper = Box(0, 0, length, 4000, Z + H);
        var lower = Box(0, 0, length, 4000, Z);
        var upperHole = Box(1200, 800, 600, 400, Z + H);
        var lowerHole = Box(1200, 800, 600, 400, Z);
        SlabSnapshot previous = null;
        for (int seed = 0; seed < 8; ++seed)
        {
            var hi = new[] { Permute(upper, seed, angle), Permute(upperHole, (seed + 1) % 8, angle) };
            var lo = new[] { Permute(lower, 7 - seed, angle), Permute(lowerHole, (seed + 4) % 8, angle) };
            if (seed % 2 == 0) Array.Reverse(hi);
            else Array.Reverse(lo);
            double volume = ((double)length * 4000 - 600 * 400) * H;
            var slab = SlabGeometry.Parse("abc", "slab", hi, lo, volume);
            Check(slab.Key == "abc" && slab.Name == "slab", "identity");
            Check(Near(slab.Length, length) && Near(slab.Width, 4000), "dimensions");
            Check(Near(slab.Thickness, H) && Near(slab.Origin.Z, Z), "elevation");
            Check(Near(slab.AxisX.X * slab.AxisY.Y - slab.AxisX.Y * slab.AxisY.X, 1), "right-handed");
            if (previous != null)
            {
                Check(Same(previous.AxisX, slab.AxisX) && Same(previous.AxisY, slab.AxisY), "stable axes");
                Check(Same(previous.Origin, slab.Origin), "stable origin");
            }
            previous = slab;
            var o = slab.Opening;
            Check(o != null && Near((o.X1 - o.X0) * (o.Y1 - o.Y0), 240000), "opening area");
            if (!square && angle == 30)
            {
                Check(Near(o.X0, 1200) && Near(o.X1, 1800) && Near(o.Y0, 800) && Near(o.Y1, 1200),
                    "no mirrored hole");
            }
            foreach (var corner in Box(o.X0, o.Y0, o.X1 - o.X0, o.Y1 - o.Y0, H))
                Check(upperHole.Any(p => Same(Pose(p, angle), slab.ToWorld(corner))), "hole round trip");
            foreach (var corner in Box(0, 0, slab.Length, slab.Width, 0))
                Check(lower.Any(p => Same(Pose(p, angle), slab.ToWorld(corner))), "outer round trip");
        }
    }

    static void CheckPolygons()
    {
        var top = new[] {
            new PointMm(0,0,Z+H),new PointMm(6000,0,Z+H),new PointMm(6000,4000,Z+H),
            new PointMm(4000,4000,Z+H),new PointMm(4000,1400,Z+H),
            new PointMm(2000,1400,Z+H),new PointMm(2000,4000,Z+H),new PointMm(0,4000,Z+H)
        };
        var bottom=top.Select(p=>new PointMm(p.X,p.Y,Z)).Reverse().ToArray();
        var hole=Box(450,1700,600,600,Z+H);
        var holeB=Box(450,1700,600,600,Z);
        const double volume=H*(6000.0*4000-2000*2600-600*600);
        foreach(double angle in new double[]{0,30,90,135,333})
        {
            SlabSnapshot reference=null;
            for(int i=0;i<top.Length;i++)
            {
                var up=top.Skip(i).Concat(top.Take(i)).Select(p=>Pose(p,angle)).ToArray();
                if(i%2==1)Array.Reverse(up);
                var slab=SlabGeometry.Parse("u","U",new[]{Permute(hole,i,angle),up},
                    new[]{bottom.Select(p=>Pose(p,angle)).ToArray(),Permute(holeB,7-i,angle)},volume);
                Check(!slab.IsRectangular && slab.Outline.Count==8 && slab.Openings.Count==1,"U shape");
                Check(Near(slab.Length,6000) && Near(slab.Width,4000),"U bounding box");
                Check(Near(SlabOutline.SignedArea(slab.Outline),18800000),"U area");
                foreach(var corner in slab.Outline)
                    Check(bottom.Any(p=>Same(Pose(p,angle),slab.ToWorld(corner))),"U round trip");
                if(reference!=null)
                    Check(reference.Outline.Zip(slab.Outline,Same).All(x=>x),"U canonical ordering");
                reference=slab;
            }
        }
        var skew=new[] { top[0],top[1],top[3],top[7] };
        var bevel=SlabGeometry.Parse("t","T",new[]{skew},
            new[]{skew.Select(p=>new PointMm(p.X,p.Y,Z)).ToArray()},H*20000000.0);
        Check(!bevel.IsRectangular && bevel.Outline.Count==4 && Near(bevel.Length,6000),"four-sided bevel");
        var tri=new[]{top[0],top[1],top[7]};
        var triangle=SlabGeometry.Parse("tri","Triangle",new[]{tri},
            new[]{tri.Select(p=>new PointMm(p.X,p.Y,Z)).ToArray()},H*12000000.0);
        Check(!triangle.IsRectangular && triangle.Outline.Count==3,"triangle");
        Reject("U opening crosses notch",new[]{top,Box(1700,1700,2500,600,Z+H)},
            new[]{bottom,Box(1700,1700,2500,600,Z)},H*(18800000.0-2500*600));
        Reject("U opening outside",new[]{top,Box(2200,1700,600,600,Z+H)},
            new[]{bottom,Box(2200,1700,600,600,Z)},volume);
        var changed=(PointMm[])bottom.Clone();
        changed[2]=new PointMm(2001,1400,Z);
        Reject("U shifted internal corner",new[]{top},new[]{changed},H*18800000.0);
        Reject("U volume mismatch",new[]{top},new[]{bottom},Complete);
    }

    static int Main()
    {
        try
        {
            foreach (double a in new double[] { 0, 30, 45, 70, 90, 135, 180, 208, 270, 333 })
            {
                Permutations(a, false);
                Permutations(a, true);
            }

            var top = Box(0, 0, 6000, 4000, Z + H);
            var bot = Box(0, 0, 6000, 4000, Z);
            var hole = Box(1200, 800, 600, 400, Z + H);
            var holeB = Box(1200, 800, 600, 400, Z);
            var arc=SlabGeometry.Curved(new[]{hole,top},0,1,2);
            Check(arc.Loop==0 && arc.First==1 && arc.Last==2 && arc.Message.Contains("Внутренний"),"inner curve diagnostic");
            var edge=SlabGeometry.Curved(new[]{top,hole},0,3,4);
            Check(edge.Message.Contains("Наружный") && edge.Loops[0][3].Y==4000,"outside curve diagnostic");
            var step=new[]{hole[0],hole[1],hole[2],new PointMm(1500,1200,Z+H),
                new PointMm(1500,1000,Z+H),new PointMm(1200,1000,Z+H)};
            try
            {
                SlabGeometry.Parse("test","step",new[]{top,step},new[]{bot,holeB},Cut);
                throw new Exception("Stepped hole accepted");
            }
            catch(UnsupportedContour problem)
            {
                Check(problem.Loop==1 && problem.Message.Contains("ступенчатый") && problem.Last==6,"stepped hole marked");
            }
            var split = new[] { top[0], new PointMm(300, 0, Z + H), top[1], top[2], top[3] };
            var slab = SlabGeometry.Parse("simple", "simple", new[] { split }, new[] { bot }, Complete);
            Check(slab.Opening == null && Near(slab.Length, 6000) && Near(slab.Width, 4000), "split edge");

            Reject("missing face", null, new[] { bot }, Complete);
            Reject("empty loop", new[] { new PointMm[0] }, new[] { bot }, Complete);
            Reject("mismatched loop counts", new[] { top, hole, hole }, new[] { bot }, Cut);
            var second=Box(3500,800,600,400,Z+H);
            var secondB=Box(3500,800,600,400,Z);
            var multi=SlabGeometry.Parse("test","two",new[]{second,top,hole},new[]{holeB,bot,secondB},
                (6000.0*4000-2*600*400)*H);
            Check(multi.Openings.Count==2 && Near(multi.Openings[1].X0,3500),"two aligned holes in different order");
            Reject("duplicate holes",new[]{top,hole,hole},new[]{bot,holeB,holeB},(6000.0*4000-2*600*400)*H);
            Reject("recess", new[] { top, hole }, new[] { bot }, Cut);
            Reject("hidden void", new[] { top }, new[] { bot }, Complete - 1e6);
            Reject("misaligned hole", new[] { top, hole }, new[] { bot, Box(1201, 800, 600, 400, Z) }, Cut);
            Reject("edge contact", new[] { top, Box(0, 800, 600, 400, Z + H) },
                                  new[] { bot, Box(0, 800, 600, 400, Z) }, Cut);
            Reject("external contour", new[] { top, Box(6100, 800, 600, 400, Z + H) },
                                        new[] { bot, Box(6100, 800, 600, 400, Z) }, Cut);
            Reject("volume NaN", new[] { top }, new[] { bot }, double.NaN);
            Reject("coordinate NaN", new[] { Box(0, 0, double.NaN, 4000, Z + H) }, new[] { bot }, Complete);
            Reject("zero thickness", new[] { top }, new[] { top }, Complete);
            Reject("reversed height", new[] { bot }, new[] { top }, Complete);
            Reject("self intersection", new[] { new[] { top[0], top[2], top[1], top[3] } }, new[] { bot }, Complete);
            Reject("duplicate", new[] { new[] { top[0], top[1], top[1], top[2], top[3] } }, new[] { bot }, Complete);
            Reject("slope", new[] { new[] { top[0], top[1], top[2], new PointMm(0, 4000, Z + H + 1) } },
                   new[] { bot }, Complete);
            Reject("different top and bottom", new[] { new[] { top[0], top[1], top[2], new PointMm(50, 4000, Z + H) } },
                   new[] { bot }, Complete);
            Reject("non-parallel jamb", new[] { top, new[] { hole[0], hole[1], hole[2], new PointMm(1300, 1200, Z + H) } },
                   new[] { bot, holeB }, Cut);
            CheckPolygons();
            Console.WriteLine("Geometry PASS: {0} assertions, 200 transformed cases, {1} expected rejections.", checks, rejected);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
