using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.Slabs.Tests
{
    internal static class CageReviewTests
    {
        static void Require(bool ok, string why)
        {
            if (!ok) throw new Exception(why);
        }
        static void Reject(Action action)
        {
            try { action(); } catch (ArgumentException) { return; }
            throw new Exception("Invalid release accepted");
        }

        public static void Run()
        {
            var section = new VerticalSection(400, 400, 3000, new RectMm[0]);
            var p = new VerticalSettings { Main = new BarTypeSpec("main", "Long", 16, 64),
                Cross = new BarTypeSpec("cross", "Links", 8, 32), Cage = true, Cover = 30,
                CrossStep = 200, RowsX = 10, RowsY = 4, TieBend = 32 };
            var model = VerticalLayout.Build(section, p);
            var pair = CageGap.Measure(model);
            double clearance = (400.0 - 2 * (30 + 4 + 20)) / 9 - 16;
            Require(Math.Abs(pair.Millimeters - clearance) < 1e-8 && !pair.Meets(clearance + 0.1) &&
                pair.Meets(clearance) && pair.Meets(clearance - 0.1), "Incorrect surface gap");
            Reject(delegate { pair.Meets(0); });
            var range = new RiseRange(p.Main, 500, 50);
            Require(range.Min == 48 && range.Max == 442, "Incorrect bend interval");
            range.Validate(48); range.Validate(442);
            Reject(delegate { range.Validate(1500); });
            Reject(delegate { range.Validate(47.99); });
            Reject(delegate { range.Validate(442.01); });
            Reject(delegate { new RiseRange(p.Main, 500, 0); });
            p.RowsX = 4; p.RowsY = 3; p.Pins = true; p.PinEvery = 1; p.PinRows = 2; p.PinTail = 70;
            model = VerticalLayout.Build(section, p);
            int levels = model.Count(b => b.Group == "Tie");
            Require(model.Count(b => b.Group == "Pin") == 2 * (levels / 2), "Wrong pin count");
            Require(CageGap.Measure(model).Millimeters > 70, "Gap includes pin instead of main bars");
            p.CagePin = new BarTypeSpec("link", "Separate", 10, 40);
            var independent = VerticalLayout.Build(section, p);
            Require(independent.Where(b => b.Group == "Pin").All(b => b.Type.Key == "link") &&
                independent.Where(b => b.Group == "Tie").All(b => b.Type.Key == "cross"), "Independent link and tie types");
            p.CagePin = null;
            var first = model.First(b => b.Group == "Main");
            var key = VerticalLayout.PositionKey(first.Points[0]);
            var shifts = new Dictionary<string, AxisShift> { { key, new AxisShift(40, 0, 240) } };
            p.AxisShifts = shifts;
            p.Releases = new Dictionary<string, double> { { key, 1000 } };
            var shifted = VerticalLayout.Build(section, p).First(b => b.Group == "Main");
            Require(shifted.Points.Count == 4 && shifted.Points[3].Z == 4000 &&
                shifted.Points[3].X == first.Points[0].X + 40 && shifted.Length > 3970, "Shifted release");
            shifts[key] = new AxisShift(-100, 0, 240);
            Reject(delegate { VerticalLayout.Build(section, p); });
            shifts[key] = new AxisShift(125, 0, 240);
            p.Extension = 1000;
            Reject(delegate { VerticalLayout.Build(section, p); });
            p.Extension = 0;
            shifts[key] = new AxisShift(40, 0, 1200);
            Reject(delegate { VerticalLayout.Build(section, p); });
            Reject(delegate { new AxisShift(12, 12, 240); });
        }
    }
}
