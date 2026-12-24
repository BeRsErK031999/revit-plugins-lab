using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.Slabs.Tests
{
    internal static class WallRevisionTests
    {
        static readonly BarTypeSpec detail = new BarTypeSpec("detail", "Detail", 8, 32);
        static void Check(bool success, string text)
        {
            if (!success) throw new Exception("Wall: " + text);
        }

        static string Refused(Action action)
        {
            try { action(); }
            catch (ArgumentException ex) { return ex.Message; }
            throw new Exception("Wall: unsafe plan accepted");
        }

        static VerticalSettings Defaults()
        {
            return new VerticalSettings { Cover = 30, MainStep = 200, CrossStep = 200,
                Main = new BarTypeSpec("main", "Main", 12, 48), Cross = new BarTypeSpec("cross", "Cross", 10, 40) };
        }

        static VerticalSection Host(WallContacts contacts, params RectMm[] holes)
        {
            return new VerticalSection(4000, 240, 3000, holes, null, null, null, contacts);
        }

        static string Axis(BarPath bar, int n)
        {
            var a = WallRows.Position(bar, 0, n);
            var b = WallRows.Position(bar, 1, n);
            return string.Format(CultureInfo.InvariantCulture, "{0} {1} {2:F4}/{3:F4}/{4:F4} {5:F4}/{6:F4}/{7:F4}",
                bar.Group, bar.Type.Key, a.X, a.Y, a.Z, b.X, b.Y, b.Z);
        }

        static void VerifyPacked(VerticalSection host, IReadOnlyList<BarPath> bars)
        {
            var packed = WallRows.Pack(host, bars);
            Check(packed.Count < bars.Count && packed.Sum(b => b.Positions) == bars.Count, "position count");
            Check(packed.All(b => b.Positions <= 1000 && (b.Positions == 1 || b.Points.Count == 2)), "invalid set");
            var singles = bars.Select(b => Axis(b, 0)).OrderBy(v => v, StringComparer.Ordinal);
            var members = packed.SelectMany(b => Enumerable.Range(0, b.Positions).Select(n => Axis(b, n))).OrderBy(v => v, StringComparer.Ordinal);
            Check(singles.SequenceEqual(members), "set changed axes");
            Check(Math.Abs(packed.Sum(b => b.Length * b.Positions) - bars.Sum(b => b.Length)) < .0001, "schedule length");
            Check(packed.Select(b => b.Key).SequenceEqual(WallRows.Pack(host, bars).Select(b => b.Key)), "unstable rows");
        }

        public static void Run()
        {
            var empty = new WallContacts(new WallContact[0]);
            var plain = Host(empty);
            var near = new RectMm(200, 500, 1400, 1950);
            var opening = Host(empty, near);
            var other = Host(empty, new RectMm(210, 500, 1400, 1950));
            var groups = WallRows.Partition(new[] { plain, opening, plain, opening, other },
                new double?[] { null, 30, null, 40, 30 });
            Check(groups.SequenceEqual(new[] { 0, 1, 0, 2, 3 }), "wall partition");
            Check(WallRows.Difference(opening, other, 30, 30).Contains("210"), "opening diagnostics");
            var p = Defaults();
            var baseline = VerticalLayout.Build(plain, p);
            VerifyPacked(plain, baseline);
            var test = baseline.Where(b => b.Group == "Main").Skip(8).First();
            p.Releases = new Dictionary<string, double> { { VerticalLayout.PositionKey(test.Points[0]), 150 } };
            var customized = VerticalLayout.Build(plain, p);
            VerifyPacked(plain, customized);
            Check(WallRows.Pack(plain, customized).Single(b => b.Points[1].Z > 3000).Positions == 1, "custom release merged");
            p = Defaults();
            p.Border = true;
            p.BorderTail = 300;
            p.BorderHorizontal = detail;
            var proposal = WallFrames.Options(opening, p).First(f => f.Loss > 0);
            Check(proposal.Loss == 130 && proposal.Error != null, "loss at free edge");
            Refused(() => VerticalLayout.Build(opening, p));
            p.BorderMode = BorderMode.ClipToHost;
            Refused(() => VerticalLayout.Build(opening, p));
            p.RequiredTail = 171;
            Check(Refused(() => VerticalLayout.Build(opening, p)).Contains("170"), "required anchorage");
            p.RequiredTail = 170;
            var clipped = VerticalLayout.Build(opening, p);
            VerifyPacked(opening, clipped);
            Check(clipped.Any(b => b.Group == "Border" && b.Type == detail && b.Points[0].X == 30), "shortening to cover");
            p.BorderMode = BorderMode.Continuation;
            Refused(() => VerticalLayout.Build(opening, p));
            var side = new WallContact(WallSide.Left, "A", "parallel", null, 130);
            var neighbour = Host(new WallContacts(new[] { side }), near);
            Check(VerticalLayout.Build(neighbour, p).Any(b => b.Group == "Border" && b.Points[0].X == -100), "full projection");
            Refused(() => VerticalLayout.Build(Host(new WallContacts(new[] { side, side }), near), p));
            Refused(() => VerticalLayout.Build(Host(new WallContacts(new[] {
                new WallContact(WallSide.Left, "A", "parallel", null, 129) }), near), p));
            Refused(() => VerticalLayout.Build(Host(new WallContacts(new[] {
                new WallContact(WallSide.Left, "A", "parallel", null, 200, "occupied") }), near), p));
            var high = new RectMm(800, 700, 1600, 2850);
            var above = Host(new WallContacts(new[] { new WallContact(WallSide.Above, "B", "parallel", null, 350) }), high);
            Check(VerticalLayout.Build(above, p).Any(b => b.Group == "Border" && b.Points[1].Z == 3150), "upward projection");
            var pair = Host(empty, new RectMm(600, 500, 1000, 2000), new RectMm(1200, 500, 2000, 2000));
            Refused(() => VerticalLayout.Build(pair, p));
            p = Defaults();
            p.Zones = new[] { new WallZone(new RectMm(500, 200, 200, 1000), 100) };
            string msg = Refused(() => VerticalLayout.Build(plain, p));
            Check(msg.Contains("500") && msg.Contains("200"), "coordinate order");
            p.Zones = new[] { new WallZone(new RectMm(200, 350, 600, 1000), 100, false, detail, 150, 100) };
            var reinforced = VerticalLayout.Build(plain, p);
            Check(reinforced.Where(b => b.Group == "Extra").All(b => b.Type == detail &&
                b.Points[0].Z == 200 && b.Points[1].Z == 1100), "independent type and extensions");
            Refused(() => VerticalLayout.Build(opening, p));
            VerifyPacked(plain, reinforced);
            p = Defaults();
            p.EdgeLeft = true;
            p.EdgeLeg = 200;
            p.EdgeStep = 1;
            p.EdgeBar = detail;
            var closed = VerticalLayout.Build(plain, p);
            Check(closed.Any(b => b.Group == "EdgeLeft" && b.Type == detail && b.Points.Count == 4), "free edge closure");
            Refused(() => VerticalLayout.Build(neighbour, p));
            Refused(() => VerticalLayout.Build(opening, p));
            p.Pins = true;
            p.WallPin = detail;
            p.PinEvery = 2;
            p.PinRows = 2;
            p.PinTail = 70;
            Refused(() => VerticalLayout.Build(plain, p));
            p.EdgeLeft = false;
            Check(VerticalLayout.Build(plain, p).Any(b => b.Group == "Pin" && b.Type == detail), "separate links");
            Console.WriteLine("PASS  Wall partition, sets and schedule, corners, projected and cropped frames, zones, free ends and links");
        }
    }
}
