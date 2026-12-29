using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.Tests
{
    internal static class Program
    {
        private static int passed;

        public static int Main(string[] args)
        {
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
            if (args.Length > 1 || (args.Length == 1 && args[0] != "--perf" && args[0] != "--tests"))
            {
                Console.Error.WriteLine("Usage: Slabs.Tests.exe [--tests|--perf]");
                return 2;
            }
            try
            {
                if (args.Length == 0 || args[0] == "--tests") RunTests();
                if (args.Length == 0 || args[0] == "--perf") Benchmark.Run();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("FAIL after {0} checks: {1}", passed, ex);
                return 1;
            }
        }

        private static void Verify(string name, Action test)
        {
            test();
            passed++;
            Console.WriteLine("PASS  {0}", name);
        }

        private static void Assert(bool condition, string reason)
        {
            if (!condition) throw new Exception(reason);
        }

        private static void Equal(double expected, double actual)
        {
            Assert(Math.Abs(actual - expected) <= 1e-6,
                "Expected " + expected.ToString("R") + " but got " + actual.ToString("R"));
        }

        private static void Rejected(SlabSnapshot slab, SlabSettings settings, string field)
        {
            var p = SlabEngine.Build(slab, settings, CancellationToken.None);
            Assert(!p.IsValid && p.Bars.Count == 0 && p.Errors.Any(e => e.StartsWith("[" + field)),
                "Expected rejection in " + field + ". Got: " + string.Join(", ", p.Errors));
        }

        private static void RunTests()
        {
            Verify("CAD two-point alignment, inverse, validation and round trip", IsoFields.CadTests.Registration);
            Verify("CAD six-direction manifest, header and missing map", IsoFields.CadTests.Files);
            Verify("CAD grips on a notched slab and shared edges", IsoFields.CadTests.Grips);
            Verify("CAD wall pairing, ambiguity and grip round trip", IsoFields.CadTests.Pairing);
            Verify("CAD derivative reload, revised source and preview cleanup", IsoFields.CadTests.Derivative);
            Verify("LIRA ASP input and independent control", IsoFields.AspTests.Run);
            Verify("Spatial DXF output and elevation legends", IsoFields.IsoDxfTests.Run);
            Verify("LIRA routes, palettes, demand and 3D walls", IsoFields.IsoRomanTests.Run);
            Verify("As units, registration, mesh integrity and source locking", IsoTests.Run);
            Verify("Strip projection and spacing from four As fields", IsoSteelTests.Run);
            Verify("Local reinforcement, optimisation and anchorage", IsoUpgradeTests.Local);
            Verify("3D bar clearance and bend zones", IsoUpgradeTests.Clearance);
            Verify("Read-only observed As, coverage and openings", IsoUpgradeTests.Audit);
            Verify("Polygon clipping and cover", TrueBIM.Structures.Slabs.Tests.PolygonTests.Run);
            Verify("Openings, compensation and slab edges", ContourTests.Run);
            Verify("Slab review: diagnostic paths, 3D clashes, merging, pier limits, 12/14/21 openings",SlabReviewTests.Run);
            Verify("Area geometry and preview integrity", AreaTests.Run);
            Verify("Vertical reinforcement", VerticalTests.Run);
            Verify("Wall layout and grouping", WallRevisionTests.Run);
            Verify("Wall T joint: 18 opposing U-bars, 18 pylon ties and unchanged owner", WallJointTests.Run);
            Verify("Cage clearances, pins and release heights", CageReviewTests.Run);
            Verify("Opening rows, piers, spacing and anchorage", OpeningReviewTests.Run);
            Verify("Sheet numbering and output", SheetsTests.Run);
            Verify("Team exchange and statistics", TeamTests.Run);
            Verify("Reference: 100 bars, 460 m, all coordinates", Reference);
            Verify("Pre-expanded exclusion: 110 segments, 455.2 m, cut points", Clipping);
            Verify("Grid spacing, variable diameters, layer order, residual interval", Layers);
            Verify("Production aperture: end gap and parallel clearance", CutWithCover);
            Verify("Tangency to inflated opening vs overlap", Tangency);
            Verify("Rotation 30 degrees, translation, inverse coordinates", Rotation);
            Verify("Straight framing: all eight axes, offsets and end extensions", Straight);
            Verify("Vertical U framing: all sides, leg directions, lengths and spacing", UShape);
            Verify("U starts centred for non-multiple pitch and short edges", Centred);
            Verify("Frame conflicts, insufficient concrete or radius", RejectFrame);
            Verify("Missing framing policy and explicit opt-out", MissingFrame);
            Verify("Input validation, finite numbers, missing type and counts", RejectGrid);
            Verify("Invalid host, edge contact, clipped sliver and bad basis", RejectGeometry);
            Verify("Cancellation is propagated to caller", Cancellation);
            Verify("Repeated inputs and immutable results", Repeat);
            Verify("Cached and fresh grids agree across edits, input revisions and hosts", Reuse);
            Verify("Parallel revisions cannot contaminate one another", ParallelEdits);
            Verify("Public constructors snapshot caller-owned arrays", DefensiveCopies);
            Console.WriteLine("PASS  {0} test groups", passed);
        }

        private static void Reference()
        {
            LayoutPlan p = Samples.Good(Samples.Slab(), Samples.Config());
            Equal(100, p.Bars.Count);
            Equal(460000, p.Bars.Sum(b => b.Length));
            foreach (string group in new[] { "BottomX", "BottomY", "TopX", "TopY" })
            {
                bool x = group.EndsWith("X");
                bool top = group.StartsWith("Top");
                double z = x ? 26 : 40;
                if (top) z = 200 - z;
                int index = 0;
                foreach (BarPath bar in p.Bars.Where(b => b.Group == group))
                {
                    Equal(2, bar.Points.Count);
                    PointMm a = bar.Points[0], b = bar.Points[1];
                    double at = 100 + 200 * index;
                    Equal(x ? 100 : at, a.X); Equal(x ? at : 100, a.Y);
                    Equal(x ? 5900 : at, b.X); Equal(x ? at : 3900, b.Y);
                    Equal(z, a.Z); Equal(z, b.Z);
                    Equal(x ? 5800 : 3800, bar.Length);
                    index++;
                }
                Equal(x ? 20 : 30, index);
            }
        }

        private static void Clipping()
        {
            var plan = Samples.Good(Samples.Slab(), Samples.Config());
            int count = 0, cutX = 0, cutY = 0;
            double total = 0;
            foreach (BarPath b in plan.Bars)
            {
                bool x = b.Group.EndsWith("X");
                double at = x ? b.Points[0].Y : b.Points[0].X;
                var cut = GridLayout.Clip(x, at, Samples.Hole, 0, 0);
                bool hit = x ? (at == 900 || at == 1100) : (at == 1300 || at == 1500 || at == 1700);
                Assert(cut.Split == hit, "Wrong axis clipped: " + b.Key);
                count++;
                if (!cut.Split) { total += b.Length; continue; }
                if (x) cutX++; else cutY++;
                Equal(x ? 1200 : 800, cut.FirstEnd);
                Equal(x ? 1800 : 1200, cut.SecondStart);
                total += cut.FirstEnd - 100 + (x ? 5900 : 3900) - cut.SecondStart;
                count++;
            }
            Equal(4, cutX); Equal(6, cutY);
            Equal(110, count);
            Equal(455200, total);
            // На тех же осях нет дополнительных стержней в полосе радиуса.
            var full = Samples.Good(Samples.Slab(Samples.Hole), Samples.Config(opening: 0));
            Equal(110, full.Bars.Count); Equal(total, full.Bars.Sum(b => b.Length));
        }

        private static void Layers()
        {
            var y = new GridSpec(true, Samples.D10, 300, 120);
            var model = new SlabSettings(Samples.Grid(230), y, Samples.Disabled, Samples.Grid(400),
                18, 19, 40, false, true, 3, 0, Samples.None);
            var p = Samples.Good(Samples.Slab(), model);
            var xs = p.Bars.Where(b => b.Group == "TopX").ToList();
            var ys = p.Bars.Where(b => b.Group == "TopY").ToList();
            Equal(17, xs.Count); Equal(20, ys.Count);
            Equal(3780, xs.Last().Points[0].Y); Equal(5820, ys.Last().Points[0].X);
            Equal(163, xs[0].Points[0].Z); Equal(177, ys[0].Points[0].Z);
            Equal(25, p.Bars.First(b => b.Group == "BottomY").Points[0].Z);
            Equal(15, p.Bars.Count(b => b.Group == "BottomY"));
            Equal(0, p.Bars.Count(b => b.Group == "BottomX"));
            Equal(40, xs[0].Points[0].X);

            var changed = new SlabSettings(Samples.Grid(240), y, Samples.Disabled, Samples.Grid(400),
                18, 19, 40, false, true, 3, 0, Samples.None);
            var after = Samples.Good(Samples.Slab(), changed);
            Assert(!p.Bars.Where(b => b.Group == "TopX").SelectMany(b => b.Points)
                .SequenceEqual(after.Bars.Where(b => b.Group == "TopX").SelectMany(b => b.Points)),
                "A pitch change did not move the edited grid");
            Assert(p.Bars.Where(b => b.Group != "TopX").SelectMany(b => b.Points)
                .SequenceEqual(after.Bars.Where(b => b.Group != "TopX").SelectMany(b => b.Points)),
                "An independent direction changed");
        }

        private static void CutWithCover()
        {
            var p = Samples.Good(Samples.Slab(Samples.Hole), Samples.Config());
            Equal(110, p.Bars.Count); Equal(454700, p.Bars.Sum(b => b.Length));
            foreach (BarPath bar in p.Bars)
            {
                PointMm a = bar.Points[0], b = bar.Points[1];
                bool x = bar.Group.EndsWith("X");
                if (x && a.Y > 769 && a.Y < 1231) Equal(0, Math.Min(Math.Abs(b.X - 1175), Math.Abs(a.X - 1825)));
                if (!x && a.X > 1169 && a.X < 1831) Equal(0, Math.Min(Math.Abs(b.Y - 775), Math.Abs(a.Y - 1225)));
            }
        }

        private static void Tangency()
        {
            Assert(!GridLayout.Clip(true, 769, Samples.Hole, 25, 31).Split, "Parallel tangent should be kept");
            Assert(GridLayout.Clip(true, 769.01, Samples.Hole, 25, 31).Split, "Clearance zone not clipped");
            Assert(!GridLayout.Clip(false, 1831, Samples.Hole, 25, 31).Split, "Opposite tangent should be kept");
            Assert(GridLayout.Clip(false, 1830.99, Samples.Hole, 25, 31).Split, "Incorrect upper clipping");
            // Сравниваем с независимым условием для 80 смещённых проёмов:
            // каждому отрезку достаточно одного полного зазора по X или Y.
            var random = new Random(24);
            for (int i = 0; i < 80; i++)
            {
                int x = random.Next(300, 4500), y = random.Next(300, 2800);
                var opening = new RectMm(x, y, x + random.Next(10, 1000), y + random.Next(10, 800));
                var plan = Samples.Good(Samples.Slab(opening), Samples.Config(Samples.Grid(random.Next(50, 350))));
                foreach (BarPath path in plan.Bars)
                {
                    var a = path.Points[0]; var b = path.Points[1];
                    double rx = a.X == b.X ? 6 : 0, ry = a.Y == b.Y ? 6 : 0;
                    Assert(b.X + rx <= opening.X0 - 25 || a.X - rx >= opening.X1 + 25 ||
                        b.Y + ry <= opening.Y0 - 25 || a.Y - ry >= opening.Y1 + 25, "Bar in aperture band");
                    Assert(a.X >= 50 + rx && b.X <= 5950 - rx && a.Y >= 50 + ry && b.Y <= 3950 - ry,
                        "Bar outside slab clearance");
                }
            }
        }

        private static void Rotation()
        {
            var slab = Samples.Slab(Samples.Hole, angle: Math.PI / 6);
            var check = Samples.Good(slab, Samples.Config());
            Equal(454700, check.Bars.Sum(b => b.Length));
            foreach (var p in check.Bars.SelectMany(b => b.Points))
            {
                var world = slab.ToWorld(p);
                double x = world.X - 2400, y = world.Y + 6300;
                Equal(p.X, Math.Sqrt(3) / 2 * x + 0.5 * y);
                Equal(p.Y, -0.5 * x + Math.Sqrt(3) / 2 * y);
                Equal(p.Z, world.Z - 3800);
            }
        }

        private static List<BarPath> Framing(FrameSpec frame)
        {
            return Samples.Good(Samples.Slab(Samples.Hole), Samples.Config(frame: frame))
                .Bars.Where(b => b.Group == "Frame").ToList();
        }

        private static void Straight()
        {
            var bars = Framing(Samples.Frame(FrameMode.Straight));
            Equal(8, bars.Count);
            Equal(7200, bars.Sum(b => b.Length));
            foreach (var b in bars)
            {
                Equal(2, b.Points.Count);
                var a = b.Points[0]; var end = b.Points[1];
                Equal(a.Z, end.Z);
                if (a.X == end.X)
                {
                    Equal(67, Math.Min(a.Z, 200 - a.Z));
                    Equal(600, a.Y); Equal(1400, end.Y); Equal(335, Math.Abs(a.X - 1500));
                }
                else
                {
                    Equal(55, Math.Min(a.Z, 200 - a.Z));
                    Equal(1000, a.X); Equal(2000, end.X); Equal(235, Math.Abs(a.Y - 1000));
                }
            }
        }

        private static void UShape()
        {
            var paths = Framing(Samples.Frame(FrameMode.U));
            Equal(10, paths.Count);
            foreach (var bar in paths)
            {
                Equal(4, bar.Points.Count);
                var a = bar.Points[0]; var b = bar.Points[1];
                var c = bar.Points[2]; var d = bar.Points[3];
                Equal(a.X, d.X); Equal(a.Y, d.Y);
                Equal(b.X, c.X); Equal(b.Y, c.Y);
                Equal(55, a.Z); Equal(a.Z, b.Z);
                Equal(145, c.Z); Equal(c.Z, d.Z);
                if (a.X == b.X)
                {
                    Equal(235, Math.Abs(b.Y - 1000)); Equal(435, Math.Abs(a.Y - 1000));
                    Assert(a.X == 1300 || a.X == 1500 || a.X == 1700, "Incorrect X station");
                }
                else
                {
                    Equal(335, Math.Abs(b.X - 1500)); Equal(535, Math.Abs(a.X - 1500));
                    Assert(a.Y == 900 || a.Y == 1100, "Incorrect Y station");
                }
                Equal(200, Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y));
                Equal(2 * 175 + 40 + Math.PI * 25, bar.Length);
            }
        }

        private static void Centred()
        {
            var bars = Framing(Samples.Frame(FrameMode.U, step: 450));
            Equal(6, bars.Count);
            Equal(2, bars.Count(b => b.Points[1].Y == 1000));
            Equal(2, bars.Count(b => b.Points[1].X == 1275));
            Equal(2, bars.Count(b => b.Points[1].X == 1725));
        }

        private static void RejectFrame()
        {
            var slab = Samples.Slab(Samples.Hole);
            foreach (FrameSpec f in new[]
            {
                Samples.Frame(FrameMode.U, extension: 25),
                Samples.Frame(FrameMode.U, extension: 1500),
                Samples.Frame(FrameMode.U, step: 0),
                Samples.Frame(FrameMode.U, step: 1),
                Samples.Frame(FrameMode.U, offset: 29),
                Samples.Frame(FrameMode.U, offset: 1200),
                Samples.Frame(FrameMode.U, z: 30),
                Samples.Frame(FrameMode.U, z: 80),
                Samples.Frame(FrameMode.U, type: new BarTypeSpec("d","d",10,0)),
                Samples.Frame(FrameMode.Straight, z: 30),
                Samples.Frame(FrameMode.Straight, z: 85),
                Samples.Frame(FrameMode.Straight, extension: 1200),
                Samples.Frame((FrameMode)99)
            }) Rejected(slab, Samples.Config(frame: f), "Frame");
            Rejected(Samples.Slab(), Samples.Config(frame: Samples.Frame(FrameMode.U)), "Frame");
        }

        private static void MissingFrame()
        {
            var g = Samples.Grid();
            var settings = new SlabSettings(g, g, g, g, 20, 20, 50, true, true, 2, 25, null);
            var slab = Samples.Slab(Samples.Hole);
            Rejected(slab, settings, "Frame");
            Equal(1, Samples.Good(slab, Samples.Config()).Warnings.Count);
            Equal(0, Samples.Good(Samples.Slab(), settings).Warnings.Count);
        }

        private static void RejectGrid()
        {
            var slab = Samples.Slab();
            foreach (double step in new[] { -1, 0, 0.0000001, 10, double.PositiveInfinity, double.NaN, 1e15 })
                Rejected(slab, Samples.Config(Samples.Grid(step)), "BottomX.Step");
            foreach (double first in new[] { -1, 50, 3950, 5500, double.PositiveInfinity, double.NaN })
                Rejected(slab, Samples.Config(Samples.Grid(first: first)), "BottomX.First");
            Rejected(slab, Samples.Config(new GridSpec(true, null, 200, 100)), "BottomX.Type");
            Rejected(slab, Samples.Config(side: 60, end: 50), "EndCover");
            Rejected(slab, Samples.Config(Samples.Disabled), "Grids");
            Rejected(Samples.Slab(height: 90), Samples.Config(), "Thickness");
            Rejected(Samples.Slab(length: 5e6), Samples.Config(Samples.Grid(20)), "Count");
            Rejected(slab, null, "Settings");
        }

        private static void RejectGeometry()
        {
            Rejected(null, Samples.Config(), "Slab");
            foreach (double length in new[] { 0, -1, double.NaN, double.PositiveInfinity, 1e18 })
                Rejected(Samples.Slab(length: length), Samples.Config(), "Slab");
            Rejected(Samples.Slab(new RectMm(0, 1000, 1500, 2000)), Samples.Config(), "Opening");
            Rejected(Samples.Slab(new RectMm(100, 50, double.NaN, 2000)), Samples.Config(), "Opening");
            Rejected(Samples.Slab(new RectMm(125.1, 800, 1500, 2000)), Samples.Config(), "BottomX");
            Rejected(new SlabSnapshot("k", "n", 6000, 4000, 200, null, new PointMm(),
                new PointMm(1,0,0), new PointMm(0,-1,0)), Samples.Config(), "Slab");
        }

        private static void Cancellation()
        {
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                try { SlabEngine.Build(Samples.Slab(), Samples.Config(), cts.Token); }
                catch (OperationCanceledException ex)
                {
                    Assert(ex.CancellationToken == cts.Token, "Different cancellation token");
                    return;
                }
                throw new Exception("Cancellation ignored");
            }
        }

        private static void Repeat()
        {
            var slab = Samples.Slab(Samples.Hole);
            var config = Samples.Config(frame: Samples.Frame(FrameMode.U));
            var p = Samples.Good(slab, config);
            var second = Samples.Good(slab, config);
            Equal(p.Bars.Count, second.Bars.Count);
            for (int i = 0; i < p.Bars.Count; i++)
            {
                var a = p.Bars[i]; var b = second.Bars[i];
                Assert(a.Key == b.Key && a.Group == b.Group && a.Type.Key == b.Type.Key, "Key changed");
                Equal(a.Length, b.Length);
                Assert(a.Points.SequenceEqual(b.Points), "Geometry changed");
                Assert(((IList<PointMm>)a.Points).IsReadOnly, "Points mutable");
            }
            Assert(((IList<BarPath>)p.Bars).IsReadOnly, "Plan mutable");
        }

        private static void SamePlan(LayoutPlan expected, LayoutPlan actual)
        {
            Assert(actual.HostKey == expected.HostKey && actual.Revision == expected.Revision,
                "Stale host or revision");
            Assert(actual.IsValid && expected.IsValid && actual.Bars.Count == expected.Bars.Count &&
                actual.Warnings.SequenceEqual(expected.Warnings), "Different layout status");
            for (int i = 0; i < actual.Bars.Count; i++)
            {
                BarPath a = actual.Bars[i], e = expected.Bars[i];
                Assert(a.Key == e.Key && a.Type == e.Type && a.Group == e.Group &&
                    a.Length == e.Length && a.Points.SequenceEqual(e.Points), "Different path: " + e.Key);
            }
        }

        private static void Reuse()
        {
            var slab = Samples.Slab(Samples.Hole);
            var config = Samples.Config();
            var original = SlabEngine.Build(slab, config, CancellationToken.None, 1);
            var changed = new SlabSettings(Samples.Grid(198), config.TopY, config.BottomX, config.BottomY,
                20, 20, 50, true, true, 2, 25, Samples.None, 100);
            var edited = SlabEngine.Build(slab, changed, CancellationToken.None, 2);
            Assert(ReferenceEquals(original.Bars[0], edited.Bars[0]), "Unchanged lower grid rebuilt");
            SamePlan(SlabEngine.Build(Samples.Slab(Samples.Hole), changed, CancellationToken.None, 2), edited);
            var revisedType = new BarTypeSpec("d12", "d12", 12, 48, Guid.NewGuid());
            var g = new GridSpec(true, revisedType, 200, 100);
            var edits = new[]
            {
                Samples.Config(opening: 35), Samples.Config(end: 101), Samples.Config(Samples.Grid(first: 101)),
                Samples.Config(g), new SlabSettings(g, g, g, g, 25, 30, 50, false, false, 1, 25, Samples.None, 100),
                Samples.Config(frame: Samples.Frame(FrameMode.Straight)),
                Samples.Config(frame: Samples.Frame(FrameMode.U)), Samples.Config(), config
            };
            for (int i = 0; i < edits.Length; i++)
            {
                var previous = SlabEngine.Build(slab, edits[i], CancellationToken.None, i + 3);
                var fresh = SlabEngine.Build(Samples.Slab(Samples.Hole), edits[i], CancellationToken.None, i + 3);
                SamePlan(fresh, previous);
            }
            // Same key, different snapshot. Both the hole and overall length have changed.
            var other = Samples.Slab(length: 6200);
            SamePlan(SlabEngine.Build(Samples.Slab(length: 6200), config, CancellationToken.None, 42),
                SlabEngine.Build(other, config, CancellationToken.None, 42));
            var blocked = SlabEngine.Build(slab, Samples.Config(frame: Samples.Frame(FrameMode.U, z: 30)),
                CancellationToken.None, 43);
            Assert(!blocked.IsValid && blocked.Bars.Count == 0 && blocked.HostKey == slab.Key && blocked.Revision == 43,
                "Prior successful placement masked a conflict");
            SamePlan(SlabEngine.Build(Samples.Slab(Samples.Hole), config, CancellationToken.None, 1), original);
        }

        private static void ParallelEdits()
        {
            var slab = Samples.Slab(Samples.Hole);
            System.Threading.Tasks.Parallel.For(0, 60, i =>
            {
                var s = Samples.Config(Samples.Grid(step: 120 + i % 7), opening: 20 + i % 5, end: 100 + i % 3);
                var plan = SlabEngine.Build(slab, s, CancellationToken.None, i);
                var fresh = SlabEngine.Build(Samples.Slab(Samples.Hole), s, CancellationToken.None, i);
                SamePlan(fresh, plan);
            });
        }

        private static void DefensiveCopies()
        {
            var points = new[] { new PointMm(1, 2, 3), new PointMm(101, 2, 3) };
            var bar = new BarPath("k", "g", Samples.Steel, points, 100);
            var entries = new[] { bar };
            var messages = new[] { "Warning" };
            var plan = new LayoutPlan(entries, new string[0], messages, "host", 45);
            points[0] = new PointMm();
            entries[0] = null;
            messages[0] = "";
            Assert(plan.Bars[0] == bar && plan.Warnings[0] == "Warning" && plan.Bars[0].Points[0].X == 1,
                "External mutation reached a published layout");
        }
    }
}
