using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;

namespace TrueBIM.Structures.Slabs.Tests
{
    internal static class IsoSteelTests
    {
        private static readonly IsoCell Full = new IsoCell(0, 0, 6000, 4000, 4, 3, 2, 1);
        private const double Steel12 = Math.PI * 12 * 12 / 4 * 10;

        public static void Run()
        {
            Uniform();
            Peak();
            Opening();
            Invalid();
            Limits();
            RandomFields();
        }

        private static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception("IsoSteel: " + message);
        }

        private static void Near(double a, double b)
        {
            if (!(Math.Abs(a - b) < 1e-6)) throw new Exception("IsoSteel: expected " + b + ", got " + a);
        }

        private static IsoSteelResult Build(IReadOnlyList<IsoCell> cells, SlabSnapshot slab = null,
            bool groups = true, BarTypeSpec type = null, double step = 200, double minimum = 60,
            CancellationToken token = default(CancellationToken))
        {
            return IsoSteel.Build(slab ?? Samples.Slab(), cells, type ?? Samples.Steel, step, minimum,
                30, 30, 30, 2, groups, token, 11);
        }

        private static void Rejected(IsoSteelResult r, string field)
        {
            Check(!r.Plan.IsValid && r.Plan.Bars.Count == 0 && r.Plan.Elements.Count == 0 && r.Layers.Count == 0,
                "Invalid layout exposed partial geometry");
            Check(r.Plan.Errors.Count > 0 && r.Plan.Errors[0].StartsWith("[" + field + "]"),
                "Expected field " + field + " in " + string.Join(", ", r.Plan.Errors));
        }

        // Match every writer position to the physical preview, including split rows.
        private static void Verified(IsoSteelResult r)
        {
            var plan = r.Plan;
            Check(plan.IsValid, string.Join(", ", plan.Errors));
            Check(plan.HostKey == "key" && plan.Revision == 11, "Layout identity");
            Check(r.Layers.Count == 4 && r.Layers.Sum(s => s.Bars) == plan.Bars.Count &&
                r.Layers.Sum(s => s.Elements) == plan.Elements.Count, "Layer counts");
            Near(r.Layers.Sum(s => s.LengthMm), plan.Bars.Sum(b => b.Length));
            var keys = new HashSet<string>();
            int pos = 0;
            foreach (var e in plan.Elements)
            {
                bool x = e.Group.EndsWith("X", StringComparison.Ordinal);
                Check(e.Positions > 0 && e.Positions <= 1000, "Invalid native array size");
                for (int j = 0; j < e.Positions; j++)
                {
                    var b = plan.Bars[pos++];
                    Check(keys.Add(b.Key) && b.Group == e.Group && b.Type == e.Type, "Duplicate or wrong axis");
                    for (int k = 0; k < 2; k++)
                    {
                        Near(b.Points[k].X, e.Points[k].X + (x ? 0 : j * e.Pitch));
                        Near(b.Points[k].Y, e.Points[k].Y + (x ? j * e.Pitch : 0));
                        Near(b.Points[k].Z, e.Points[k].Z);
                    }
                }
            }
            Check(pos == plan.Bars.Count, "Missing writer positions");
        }

        private static void Uniform()
        {
            var r = Build(new[] { Full }, Samples.Slab(angle: 0.43));
            Verified(r);
            Check(r.Plan.Bars.Count == 104 && r.Plan.Elements.Count == 4, "Uniform grid counts");
            string[] names = { "TopX", "TopY", "BottomX", "BottomY" };
            double[] z = { 164, 150, 36, 50 };
            for (int i = 0; i < 4; i++)
            {
                var s = r.Layers[i];
                bool x = i % 2 == 0;
                Check(s.Group == names[i] && s.Axes == (x ? 21 : 31), "Direction");
                Near(s.PeakRequired, 4 - i);
                Near(s.MaxPitch, (x ? 3928.0 / 20 : 5928.0 / 30));
                Near(s.MinPitch, s.MaxPitch);
                Near(s.ProvidedAtPeak, Steel12 / s.MaxPitch);
                var e = r.Plan.Elements[i];
                Near(e.Points[0].Z, z[i]);
                Near(e.Points[0].X, x ? 30 : 36);
                Near(e.Points[0].Y, x ? 36 : 30);
                Near(e.Length, x ? 5940 : 3940);
            }
        }

        private static void Peak()
        {
            var patch = new IsoCell(2900, 1750, 2900.5, 2225, 12, 0, 0, 0);
            var cells = new[] { Full, patch };
            var r = Build(cells);
            Verified(r);
            var s = r.Layers[0];
            Check(s.Axes > 21 && s.Axes < 30 && s.MaxPitch > 180, "Peak should be local");
            Check(r.Layers.Skip(1).Sum(v => v.Axes) == 83, "Peak changed unrelated layers");
            Near(s.PeakRequired, 12);
            CheckPitch(r, cells);
            var reversed = Build(new[] { patch, Full });
            Verified(reversed);
            Check(reversed.Plan.Bars.Select(b => b.Points[0]).SequenceEqual(r.Plan.Bars.Select(b => b.Points[0])),
                "Overlaps depend on import order");
            var d = Build(cells, type: new BarTypeSpec("d14", "d14", 14, 48, Guid.Empty, 12));
            Verified(d);
            Near(d.Plan.Bars[0].Points[0].Z, 163);
            CheckPitch(d, cells);
            Near(d.Layers[0].ProvidedAtPeak, 12);
            var narrow = new[] { Full, new IsoCell(80, 1777, 81, 1777.01, 12, 0, 0, 0) };
            var n = Build(narrow);
            Verified(n);
            CheckPitch(n, narrow);
            var varied = Enumerable.Range(0, 40).Select(i =>
                new IsoCell(0, i * 100, 6000, (i + 1) * 100, 9.0 + i / 1000.0, 3, 2, 1)).ToArray();
            var merged = Build(varied);
            Verified(merged);
            CheckPitch(merged, varied);
            Check(merged.Layers[0].Elements == 1 && merged.Layers[0].Axes == 33, "Unnecessary array split");
        }

        private static void Opening()
        {
            var tiles = new[] {
                new IsoCell(0, 0, 6000, 800, 3, 3, 3, 3),
                new IsoCell(0, 800, 1200, 1200, 3, 3, 3, 3),
                new IsoCell(1800, 800, 6000, 1200, 3, 3, 3, 3),
                new IsoCell(0, 1200, 6000, 4000, 3, 3, 3, 3),
                new IsoCell(1200, 800, 1800, 1200, 500, 500, 500, 500)
            };
            var slab = Samples.Slab(Samples.Hole);
            var r = Build(tiles, slab);
            Verified(r);
            var singles = Build(tiles, slab, false);
            Verified(singles);
            Check(r.Layers.All(s => s.PeakRequired == 3 && s.Bars > s.Axes), "Opening included in peak or uncut");
            Check(singles.Plan.Bars.Count == singles.Plan.Elements.Count &&
                singles.Plan.Bars.Select(b => b.Key).OrderBy(k => k)
                .SequenceEqual(r.Plan.Bars.Select(b => b.Key).OrderBy(k => k)), "Grouping changed the layout");
            foreach (var b in r.Plan.Bars)
            {
                var a = b.Points[0]; var end = b.Points[1];
                bool x = a.Y == end.Y;
                Check(x ? a.Y <= 764 || a.Y >= 1236 || end.X <= 1170 || a.X >= 1830 :
                    a.X <= 1164 || a.X >= 1836 || end.Y <= 770 || a.Y >= 1230, "Opening clearance");
            }
            Verified(Build(tiles.Take(4).ToArray(), slab));
            Rejected(Build(tiles.Take(4).ToArray()), "As");
            Rejected(Build(tiles.Skip(1).ToArray(), slab), "As");
            Rejected(Build(new[] { Full, new IsoCell(1199.99, 800, 1800, 1200, 500, 0, 0, 0) }, slab), "TopX");
            var pair = new SlabSnapshot("key", "Test", 6000, 4000, 200, slab.Origin, slab.AxisX, slab.AxisY,
                new[] { new RectMm(3600, 800, 4400, 1200), Samples.Hole });
            var multiple = Build(new[] { Full }, pair);
            Verified(multiple);
            Check(multiple.Plan.Bars.Any(b => b.Group == "TopX" && b.Points[0].X == 1830 && b.Points[1].X == 3570),
                "Missing middle segment between openings");
        }

        private static void Invalid()
        {
            Rejected(Build(null), "As");
            Rejected(Build(new IsoCell[0]), "As");
            Rejected(Build(new[] { Full, null }), "As");
            Rejected(Build(new[] { new IsoCell(0, 0, 6000, 4000, 0, 0, 0, 0) }), "As");
            Rejected(Build(new[] { new IsoCell(0, 0, 6000, 4000, 4, double.NaN, 0, 0) }), "As");
            Rejected(Build(new[] { new IsoCell(0, 0, 6000, 4000, 4, 2, -1, 0) }), "As");
            Rejected(Build(new[] { new IsoCell(0, 0, 6000.1, 4000, 4, 2, 0, 0) }), "As");
            Rejected(Build(new[] { new IsoCell(0, 0, 2999.99, 4000, 4, 2, 0, 0),
                new IsoCell(3000, 0, 6000, 4000, 4, 2, 0, 0) }), "As");
            Rejected(Build(new[] { Full }, minimum: 10), "Step");
            Rejected(Build(new[] { Full }, step: double.NaN), "Step");
            Rejected(Build(new[] { Full }, Samples.Slab(height: 110)), "Thickness");
            Rejected(Build(new[] { Full }, type: new BarTypeSpec("d", "d", 12, 48, Guid.Empty, double.NaN)), "Type");
            Rejected(Build(new[] { Full, new IsoCell(100, 100, 500, 500, 1, 1, 1, 19) }), "BottomY");
            Rejected(Build(new[] { new IsoCell(0, 0, 6000, 4000, 18, 3, 2, 1) }), "TopX");
            Verified(Build(new[] { Full, new IsoCell(100, 1000, 500, 2500, 18, 0, 0, 0) }));
            bool cancelled = false;
            try { Build(new[] { Full }, token: new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "Ignored cancellation");
        }

        private static void Limits()
        {
            Verified(Build(Enumerable.Repeat(Full, 100000).ToArray()));
            Rejected(Build(new IsoCell[100001]), "As");
            const double length = 12478 * 200 + 72;
            var r = Build(new[] { new IsoCell(0, 0, length, 4000, 4, 3, 2, 1) }, Samples.Slab(length: length));
            Verified(r);
            Check(r.Plan.Bars.Count == 25000, "Budget must count physical positions");
            Check(r.Plan.Elements.Any(b => b.Positions == 1000), "Native array split");
            Rejected(Build(new[] { new IsoCell(0, 0, length + 1, 4000, 4, 3, 2, 1) },
                Samples.Slab(length: length + 1)), "Count");
        }

        private static void RandomFields()
        {
            var random = new Random(43011);
            for (int i = 0; i < 32; i++)
            {
                var cells = new List<IsoCell> { Full };
                for (int j = 0; j < 20; j++)
                {
                    double x = random.NextDouble() * 5500, y = random.NextDouble() * 3500;
                    cells.Add(new IsoCell(x, y, x + 0.01 + 499 * random.NextDouble(), y + 0.01 + 499 * random.NextDouble(),
                        random.Next(13), random.Next(13), random.Next(13), random.Next(13)));
                }
                var r = Build(cells);
                Check(r.Plan.IsValid, string.Join(", ", r.Plan.Errors));
                CheckPitch(r, cells);
            }
        }

        // Independent, direct check against all source rectangles on an uncut slab.
        private static void CheckPitch(IsoSteelResult r, IList<IsoCell> cells)
        {
            for (int i = 0; i < 4; i++)
            {
                bool x = i % 2 == 0;
                var s = r.Layers[i];
                Near(s.PeakRequired, cells.Max(c => c.Value(i)));
                Check(s.ProvidedAtPeak >= s.PeakRequired - 1e-7 && s.MinPitch >= 60 - 1e-7 &&
                    s.MaxPitch <= 200 + 1e-7, "Pitch range or peak");
                var axes = r.Plan.Bars.Where(b => b.Group == s.Group)
                    .Select(b => x ? b.Points[0].Y : b.Points[0].X).OrderBy(a => a).ToArray();
                for (int j = 1; j < axes.Length; j++)
                {
                    double a = axes[j - 1], b = axes[j];
                    double required = cells.Where(c => x ? c.Y0 < b && c.Y1 > a : c.X0 < b && c.X1 > a)
                        .Max(c => c.Value(i));
                    Check(Steel12 / (b - a) + 1e-7 >= required, "Insufficient As " + s.Group);
                }
            }
        }
    }
}
