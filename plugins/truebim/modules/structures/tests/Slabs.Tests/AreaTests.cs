using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Revit.Area;

namespace TrueBIM.Structures.Slabs.Tests
{
    internal static class AreaTests
    {
        private static AreaLayout.Rod X(double y, double a, double b, double z = 174)
        {
            return new AreaLayout.Rod(new PointMm(a, y, z), new PointMm(b, y, z), "12", 200);
        }

        private static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Invalid generated area passed geometry checks.");
        }

        internal static void Run()
        {
            var plate = new SlabSnapshot("host", "Test", 1000, 1000, 200,
                new RectMm(300, 400, 700, 600), new PointMm(),
                new PointMm(1, 0, 0), new PointMm(0, 1, 0));
            var type = new BarTypeSpec("12", "Ø12", 12, 48);
            var active = new GridSpec(true, type, 200, 0);
            var off = new GridSpec(false, null, 0, 0);
            var request = new AreaRequest(new AreaChoice("Test", "A"), true, new[] { active, off, off, off });
            var cover = new double[] { 20, 20, 20 };
            request.Check(plate, cover);
            var rods = new List<AreaLayout.Rod> { X(100, 20, 980), X(300, 980, 20), X(500, 20, 280),
                X(500, 720, 980), X(700, 20, 980), X(900, 20, 980) };
            Func<AreaLayout> build = () => new AreaLayout(plate, request, cover, rods);
            var approved = build();
            if (approved.Plan.Bars.Count != 6 || approved.Plan.Bars.Any(p => p.Group != "TopX"))
                throw new Exception("Wrong quantity or layer.");
            rods.Reverse();
            approved.Compare(build());
            rods[0] = X(895, 20, 980);
            Reject(() => approved.Compare(build()));
            rods[0] = X(905, 20, 980);
            Reject(() => build()); // step exceeded
            rods[0] = X(900, 20, 980, 180);
            Reject(() => build()); // top cover
            rods[0] = X(900, 20, 980, 26);
            Reject(() => build()); // wrong side
            rods[0] = X(900, 20, 980);
            rods[2] = X(500, 20, 980);
            Reject(() => build()); // bar across opening
            rods.RemoveAt(2);
            Reject(() => build()); // missing tail
            Reject(() => new AreaLayout.Rod(new PointMm(2, 0, 40), new PointMm(8, 8, 40), "12", 200));
            Reject(() => new AreaRequest(request.System, false, new[] { off, off, off, off }).Check(plate, cover));
        }
    }
}
