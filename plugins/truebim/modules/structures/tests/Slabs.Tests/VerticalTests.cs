using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.Slabs.Tests
{
    internal static class VerticalTests
    {
        static void Check(bool success, string text)
        {
            if (!success) throw new Exception("Vertical: " + text);
        }

        static void Reject(Action action)
        {
            try { action(); }
            catch (ArgumentException) { return; }
            throw new Exception("Vertical: unsafe input accepted");
        }

        static VerticalSettings Defaults(bool cage)
        {
            return new VerticalSettings
            {
                Cage = cage, Cover = 30, MainStep = 200, CrossStep = 200, RowsX = 4, RowsY = 3,
                Main = new BarTypeSpec("main", "Main", 16, 64),
                Cross = new BarTypeSpec("cross", "Cross", 8, 32), TieBend = 32
            };
        }

        static PointMm[] Ring(params int[] data)
        {
            var result = new PointMm[data.Length / 2];
            for (int i = 0; i < result.Length; i++) result[i] = new PointMm(data[2*i], 0, data[2*i+1]);
            return result;
        }

        static VerticalSection Geometry()
        {
            PointMm[][] loops =
            {
                Ring(0,0, 800,0, 800,2000, 1800,2000, 1800,0, 6000,0, 6000,3000, 0,3000),
                Ring(3300,900, 3300,2300, 4500,2300, 4500,900)
            };
            var back = new[] { loops[1].Reverse().ToArray(), loops[0].Reverse().ToArray() };
            double volume = (6000d*3000 - 1000*2000 - 1200*1400) * 200;
            var section = VerticalGeometry.Read(6000, 200, 3000, volume, loops, back);
            Check(section.Openings.Count == 2 && section.Openings[0].X0 == 800 &&
                section.Openings[0].Y0 == 0 && section.Openings[1].Y0 == 900, "door and window");
            Check(!section.SameAs(new VerticalSection(6000, 200, 3000, new RectMm[0])), "different openings");
            Reject(() => VerticalGeometry.Read(6000, 200, 3000, volume - 1000, loops, back));
            Reject(() => VerticalGeometry.Read(6000, 200, 3000, volume, loops, new[] { loops[0] }));
            Reject(() => VerticalGeometry.Read(6000, 200, 3000, volume, new[]
                { Ring(0,0, 6000,0, 6000,2500, 0,3000) }, back));
            return section;
        }

        static void Wall()
        {
            var shape = Geometry();
            var p = Defaults(false);
            p.Extension = 500;
            p.Border = true;
            p.BorderTail = 300;
            p.Extra = new RectMm(300, 200, 5500, 2750);
            p.ExtraStep = 100;
            var bars = VerticalLayout.Build(shape, p);
            Check(bars.Count(b => b.Group == "Border") == 14, "window four sides, door three, double layer");
            Check(bars.Any(b => b.Group == "Extra") && bars.Any(b => b.Points[1].Z == 3500), "zone and projection");
            foreach (BarPath path in bars)
            {
                var a = path.Points[0];
                var b = path.Points[1];
                Check(path.Points.Count == 2 && path.Length > 0, "wall segment");
                foreach (var hole in shape.Openings)
                {
                    double pad = p.Cover + path.Type.Diameter / 2 - 0.0001;
                    if (a.X == b.X && a.X > hole.X0 - pad && a.X < hole.X1 + pad)
                        Check(b.Z <= hole.Y0 - p.Cover || a.Z >= hole.Y1 + p.Cover, "vertical clearance");
                    if (a.Z == b.Z && a.Z > hole.Y0 - pad && a.Z < hole.Y1 + pad)
                        Check(b.X <= hole.X0 - p.Cover || a.X >= hole.X1 + p.Cover, "horizontal clearance");
                }
            }
            Check(bars.Select(b => b.Key).Distinct().Count() == bars.Count, "wall keys");
            p.BorderTail = 2900;
            Reject(() => VerticalLayout.Build(shape, p));
            p.Border = false;
            p.Extra = new RectMm(3500, 1000, 4100, 2100);
            Reject(() => VerticalLayout.Build(shape, p));
            p.Extra = null;
            p.Cover = double.NaN;
            Reject(() => VerticalLayout.Build(shape, p));
            p.Cover = 30;
            Reject(() => VerticalLayout.Build(new VerticalSection(6000, 100, 3000, new RectMm[0]), p));
            p.MainStep = 16;
            Reject(() => VerticalLayout.Build(new VerticalSection(100000, 200, 3000, new RectMm[0]), p));
        }

        static void Cage()
        {
            // Two rows have no intermediate position. Ø16 corners at a 54 mm
            // inset overlap until the section depth reaches 124 mm.
            var narrow = Defaults(true);
            narrow.RowsY = 2;
            foreach (bool paired in new[] { false, true })
            {
                narrow.Paired = paired;
                narrow.Lap = 80;
                Reject(() => VerticalLayout.Build(new VerticalSection(600, 123, 3000, new RectMm[0]), narrow));
                var limit = VerticalLayout.Build(new VerticalSection(600, 124, 3000, new RectMm[0]), narrow);
                Check(limit.Count(b => b.Group == "Main") == 8, "two-row cage just fits");
            }
            var s = new VerticalSection(600, 400, 3000, new RectMm[0]);
            var p = Defaults(true);
            p.BottomZone = 400;
            p.TopZone = 500;
            p.DenseStep = 100;
            var paths = VerticalLayout.Build(s, p);
            Check(paths.Count(b => b.Group == "Main") == 10, "corners counted once");
            var ties = paths.Where(b => b.Group == "Tie").ToArray();
            Check(ties.Length == 21 && ties.All(t => t.Points.Count == 5), "closed stirrups");
            var levels = ties.Select(b => b.Points[0].Z).ToArray();
            Check(levels.First() == 34 && levels.Last() == 2966 && levels.Contains(434) && levels.Contains(2466),
                "spacing boundaries");
            for (int i = 1; i < levels.Length; ++i)
            {
                double pitch = levels[i] - levels[i-1];
                Check(pitch >= 8 && pitch <= (levels[i] <= 434 || levels[i-1] >= 2466 ? 100 : 200), "pitch");
            }
            p.Paired = true;
            p.Lap = 160;
            paths = VerticalLayout.Build(s, p);
            var pair = paths.Where(b => b.Group == "Tie").Take(2).ToArray();
            Check(pair.All(b => b.Points.Count == 4) &&
                  pair[0].Points[0].X - pair[1].Points[0].X == p.Lap &&
                  pair[1].Points[0].Z - pair[0].Points[0].Z == 9, "lap and stagger");
            p.Lap = 900;
            Reject(() => VerticalLayout.Build(s, p));
            p.Paired = false;
            p.TopZone = 2700;
            Reject(() => VerticalLayout.Build(s, p));
            p.TopZone = 400;
            p.RowsX = 90;
            Reject(() => VerticalLayout.Build(s, p));
            p.RowsX = 2;
            Reject(() => VerticalLayout.Build(Geometry(), p));
        }

        static void PitchBoundaries()
        {
            var wall = Defaults(false);
            wall.Main = new BarTypeSpec("main", "Main", 12, 48);
            var none = new RectMm[0];
            foreach (double delta in new[] { -0.00009, 0, 3e-12, 1e-8, 0.00009, 0.00011 })
            {
                bool extra = delta > 0.0001;
                var span = new VerticalSection(6072 + delta, 200, 3000, none);
                Check(VerticalLayout.Build(span, wall).Count == (extra ? 96 : 94),
                    "wall pitches at projected length " + span.Length.ToString("R"));
                var pier = new VerticalSection(600, 400, 3068 + delta, none);
                var cage = Defaults(true);
                Check(VerticalLayout.Build(pier, cage).Count(b => b.Group == "Tie") == (extra ? 17 : 16),
                    "tie pitches at projected height " + pier.Height.ToString("R"));
                cage.DenseStep = 100;
                foreach (double bottom in new[] { 0d, 1500, 3000 })
                {
                    cage.BottomZone = bottom;
                    cage.TopZone = 3000 - bottom;
                    if (extra)
                    {
                        // A real gap smaller than the tie diameter must still be rejected.
                        Reject(() => VerticalLayout.Build(pier, cage));
                        continue;
                    }
                    var levels = VerticalLayout.Build(pier, cage).Where(b => b.Group == "Tie")
                        .Select(b => b.Points[0].Z).ToArray();
                    Check(levels.Length == 31 && levels.First() == 34 &&
                          Math.Abs(levels.Last() - (pier.Height - 34)) < 1e-8, "dense zone endpoints");
                    for (int i = 1; i < levels.Length; ++i)
                        Check(Math.Abs(levels[i] - levels[i-1] - 100) < 0.0001, "shared tie at dense zone boundary");
                    Reject(() => VerticalLayout.Build(new VerticalSection(600, 400, 3067.99989, none), cage));
                }
            }
        }

        static void PinsAndReleases()
        {
            var s = new VerticalSection(600, 400, 3000, new RectMm[0]);
            var p = Defaults(true);
            p.Pins = true;
            p.PinRows = 2;
            p.PinEvery = 2;
            p.PinTail = 70;
            var paths = VerticalLayout.Build(s, p);
            var links = paths.Where(b => b.Group == "Pin").ToArray();
            Check(links.Length == 8, "one pair at every second interval");
            foreach (var link in links)
            {
                Check(link.Points.Count == 4 && link.Points[0].Y > p.Cover, "pin form and cover");
                Check(!paths.Any(b => b.Group == "Tie" &&
                    Math.Abs(b.Points[0].Z - link.Points[0].Z) < p.Cross.Diameter), "link and tie collision");
            }
            p.Extension = 500;
            string key = VerticalLayout.PositionKey(paths[0].Points[0]);
            p.Releases = new Dictionary<string, double> { { key, 0 } };
            paths = VerticalLayout.Build(s, p);
            Check(paths[0].Points[1].Z == 2970 && paths[1].Points[1].Z == 3500, "individual top projection");
            p.Cover = 40;
            Reject(() => VerticalLayout.Build(s, p));
            p.Releases = null;
            p.PinTail = 500;
            Reject(() => VerticalLayout.Build(s, p));
            p.PinTail = 70;
            p.CrossStep = 12;
            Reject(() => VerticalLayout.Build(s, p));
            p = Defaults(false);
            p.Pins = true;
            p.PinTail = 70;
            p.PinRows = 1;
            p.PinEvery = 1;
            Check(VerticalLayout.Build(s, p).Any(b => b.Group == "Pin"), "wall links");
            var wall = Geometry();
            p.Pins = false;
            paths = VerticalLayout.Build(wall, p);
            var axis = paths.First(b => b.Group == "Main" && b.Points[0].X > 3400 && b.Points[0].X < 4400);
            key = VerticalLayout.PositionKey(axis.Points[0]);
            p.Releases = new Dictionary<string, double> { { key, 650 } };
            paths = VerticalLayout.Build(wall, p);
            var parts = paths.Where(b => b.Group == "Main" && VerticalLayout.PositionKey(b.Points[0]) == key).ToArray();
            Check(parts.Length == 2 && parts[0].Points[1].Z == 870 && parts[1].Points[1].Z == 3650,
                "release above window affects top segment only");
        }

        static void Zones()
        {
            var s = Geometry();
            var p = Defaults(false);
            var a = new WallZone(new RectMm(100, 100, 500, 1400), 100);
            var b = new WallZone(new RectMm(2500, 1000, 5000, 1500), 125, true);
            p.Extra = a.Bounds;
            p.ExtraStep = a.Pitch;
            var one = VerticalLayout.Build(s, p);
            p.Zones = new[] { a };
            Reject(() => VerticalLayout.Build(s, p));
            p.Extra = null;
            var modern = VerticalLayout.Build(s, p);
            Check(one.Count == modern.Count && one.Zip(modern, (x, y) => x.Points.SequenceEqual(y.Points)).All(x => x),
                "legacy single zone geometry");
            p.Zones = new[] { a, b };
            var extra = VerticalLayout.Build(s, p).Where(x => x.Group == "Extra").ToArray();
            Check(extra.Length == 30, "two mats, ten vertical bars and twenty split horizontals");
            Check(extra.Where(x => x.Points[0].X > 500).All(x => x.Type == p.Cross &&
                (x.Points[1].X <= 3270 || x.Points[0].X >= 4530)), "horizontal zones respect openings");
            p.Zones = new[] { a, a };
            Reject(() => VerticalLayout.Build(s, p));
            p.Zones = new[] { a, new WallZone(new RectMm(510, 100, 700, 1600), 80, true) };
            Reject(() => VerticalLayout.Build(s, p));
            p.Zones = new[] { a, new WallZone(new RectMm(520, 100, 700, 1600), 80, true) };
            Check(VerticalLayout.Build(s, p).Count > modern.Count, "zones can share height");
            p.Zones = new[] { a, new WallZone(new RectMm(3400, 1000, 4000, 1600), 100, true) };
            Reject(() => VerticalLayout.Build(s, p));
            p.Zones = new[] { a, new WallZone(new RectMm(1900, 1000, 2100, 1300), 0) };
            Reject(() => VerticalLayout.Build(s, p));
            p.Zones = Enumerable.Repeat(a, VerticalLayout.ZoneLimit + 1).ToArray();
            Reject(() => VerticalLayout.Build(s, p));
        }

        static void BentReleases()
        {
            foreach (bool cage in new[] { false, true })
            {
                var s = new VerticalSection(600, 400, 3000, new RectMm[0]);
                var p = Defaults(cage);
                p.Extension = 150;
                var simple = VerticalLayout.Build(s, p);
                p.Turn = ReleaseTurn.Outward;
                p.ReleaseLeg = 250;
                p.ReceivingDepth = 200;
                p.ReceivingCover = 30;
                var bent = VerticalLayout.Build(s, p);
                var main = bent.Where(b => b.Group == "Main").ToArray();
                Check(bent.Count == simple.Count && main.Length > 0, "bend preserves count");
                foreach (var bar in main)
                {
                    var a = bar.Points[0];
                    var b = bar.Points[1];
                    var tip = bar.Points[2];
                    Check(a.X == b.X && a.Y == b.Y && b.Z == 3150 && tip.Z == b.Z &&
                        Math.Abs(tip.X - b.X) + Math.Abs(tip.Y - b.Y) == 250, "release dimensions");
                    Check(Math.Abs(bar.Length - (b.Z - a.Z + 250 - 80 + 20 * Math.PI)) < 1e-8, "fillet length");
                }
                p.Turn = ReleaseTurn.PlusX;
                Reject(() => VerticalLayout.Build(s, p));
                p.Turn = ReleaseTurn.Outward;
                string key = VerticalLayout.PositionKey(main[0].Points[0]);
                p.Releases = new Dictionary<string, double> { { key, 0 } };
                Check(VerticalLayout.Build(s, p).Count(b => b.Group == "Main" && b.Points.Count == 3) == main.Length - 1,
                    "individual zero disables bend");
                p.ReleaseTurns = new Dictionary<string, ReleaseTurn> { { key, ReleaseTurn.MinusX } };
                Reject(() => VerticalLayout.Build(s, p));
                p.Releases = new Dictionary<string, double> { { key, 120 } };
                var changed = VerticalLayout.Build(s, p).First(b => b.Group == "Main");
                Check(changed.Points[2].X == changed.Points[0].X - 250 && changed.Points[2].Z == 3120,
                    "individual direction and height");
                p.ReleaseTurns = new Dictionary<string, ReleaseTurn> { { key, ReleaseTurn.Straight } };
                Check(VerticalLayout.Build(s, p).First(b => b.Group == "Main").Points.Count == 2, "individual straight");
                p.Extension = 163;
                Reject(() => VerticalLayout.Build(s, p));
                p.Extension = 45;
                Reject(() => VerticalLayout.Build(s, p));
                p.Extension = 120;
                p.ReleaseLeg = 41;
                Reject(() => VerticalLayout.Build(s, p));
                p.ReleaseLeg = 250;
                p.ReceivingDepth = double.NaN;
                Reject(() => VerticalLayout.Build(s, p));
            }
            var split = Defaults(false);
            split.Extension = 130;
            split.ReceivingDepth = 200;
            split.ReceivingCover = 30;
            split.ReleaseLeg = 300;
            split.Turn = ReleaseTurn.Outward;
            var segments = VerticalLayout.Build(Geometry(), split).Where(b => b.Group == "Main").ToList();
            Check(segments.Any(b => b.Points.Count == 2) && segments.Any(b => b.Points.Count == 3) &&
                segments.All(b => (b.Points.Count == 3) == (b.Points[1].Z > 3000)), "only top piece bent");
        }

        static void WallReturns()
        {
            var identity = Guid.NewGuid();
            var first = new WallReturn(200, 1250, true, "wall", null, "uid1", identity);
            Check(first.StillAvailable(new WallReturn(200, 1250, true, "wall", null, "uid1", identity)), "unchanged neighbour");
            Check(!first.StillAvailable(null) &&
                !first.StillAvailable(new WallReturn(200, 1250, true, "wall", null, "uid2", identity)) &&
                !first.StillAvailable(new WallReturn(200, 1250, true, "wall", null, "uid1", Guid.NewGuid())) &&
                !first.StillAvailable(new WallReturn(200, 1250, true, "wall", "occupied", "uid1", identity)) &&
                !first.StillAvailable(new WallReturn(200, 1250, false, "wall", null, "uid1", identity)),
                "replaced, occupied, deleted or rotated neighbour");
            var mate = new WallReturn(220, 1000, false, "mate");
            var shape = new VerticalSection(6000, 200, 3000, new RectMm[0], first, mate);
            var plain = new VerticalSection(6000, 200, 3000, new RectMm[0]);
            var p = Defaults(false);
            var original = VerticalLayout.Build(plain, p);
            var incoming = new[] { new WallLeg("ID 11", 0, 300, 70, 130, 8) };
            VerticalLayout.CheckIncoming(original, incoming);
            var touching = new[] { new WallLeg("ID 12", 0, 300, 50, 130, 8) };
            VerticalLayout.CheckIncoming(original, touching);
            var intrusion = new[] { new WallLeg("ID 13", 0, 300, 49, 130, 8) };
            Reject(() => VerticalLayout.Build(new VerticalSection(6000, 200, 3000,
                new RectMm[0], null, null, intrusion), p));
            Reject(() => VerticalLayout.CheckIncoming(original, new[] { new WallLeg("ID 14", 5800, 6000, 150, 34, 8) }));
            Reject(() => new WallLeg("invalid", 0, 0, 12, 14, 8));
            var pass = VerticalLayout.Build(shape, p);
            Check(original.Count == pass.Count && original.Zip(pass, (a, b) => a.Points.SequenceEqual(b.Points)).All(x => x),
                "disabled junction does not change standard wall");
            p.JointAlong = p.JointInto = 300;
            p.JointStart = p.JointEnd = true;
            var paths = VerticalLayout.Build(shape, p);
            var cross = paths.Where(b => b.Group == "Cross").Select(b => b.Points[0].Z).Distinct().ToArray();
            var entries = paths.Where(b => b.Group == "JointStart").ToArray();
            var exits = paths.Where(b => b.Group == "JointEnd").ToArray();
            Check(entries.Length == 2 * (cross.Length - 1) && entries.Length == exits.Length, "two links per interval");
            Check(entries.All(b => b.Points.Count == 3 && b.Points[0].X == 500 && b.Points[2].Y == 500) &&
                exits.All(b => b.Points.Count == 3 && b.Points[0].X == 5480 && b.Points[2].Y == -300),
                "opposite directions and different thicknesses");
            Check(entries.Concat(exits).All(b => cross.All(z => Math.Abs(b.Points[0].Z - z) >= 8)),
                "junctions clear of horizontal rows");
            Check(paths.Count(b => b.Group == "Main" && b.Points[0].X < first.Width) == 4 &&
                paths.Count(b => b.Group == "Main" && b.Points[0].X > shape.Length - mate.Width) == 4,
                "four corner stations per end");
            Reject(() => VerticalLayout.Build(plain, p));
            Reject(() => VerticalLayout.Build(new VerticalSection(6000, 200, 3000, new RectMm[0],
                new WallReturn(200, 1250, true, "wall", "conflict"), mate), p));
            Reject(() => VerticalLayout.Build(new VerticalSection(6000, 200, 3000, new[] { new RectMm(450, 900, 1200, 2300) },
                first, mate), p));
            Reject(() => VerticalLayout.Build(new VerticalSection(800, 200, 3000, new RectMm[0], first, mate), p));
            Reject(() => VerticalLayout.Build(new VerticalSection(6000, 120, 3000, new RectMm[0], first, mate), p));
            p.JointInto = 1200;
            Reject(() => VerticalLayout.Build(shape, p));
            p.JointInto = 300;
            p.CrossStep = 12;
            Reject(() => VerticalLayout.Build(shape, p));
            p.CrossStep = 200;
            p.Zones = new[] { new WallZone(new RectMm(400, 1000, 1400, 2300), 120) };
            Reject(() => VerticalLayout.Build(shape, p));
            p.Zones = new[] { new WallZone(new RectMm(900, 1000, 1400, 2300), 120) };
            Check(VerticalLayout.Build(shape, p).Any(b => b.Group == "Extra"), "remote zones with junctions");
        }

        static void Register()
        {
            string path = Path.Combine(Path.GetTempPath(), "KRRegister-" + Guid.NewGuid().ToString("N"));
            var book = new CageRegister(path, "project-1");
            var item = new CageSet(Guid.NewGuid(), "ТЗА-1", new[] { "host1", "host2" }, "<test/>", "");
            Reject(() => new CageSet(Guid.NewGuid(), "Тест", new[] { "host1", "host1" }, "", ""));
            Reject(() => new CageSet(Guid.NewGuid(), "Тест", null, "", ""));
            try
            {
                book.Change(null, item);
                Check(CageRegister.Revision(book.Read().Single()) == CageRegister.Revision(item), "register round trip");
                Check(new CageRegister(path, "project-2").Read().Count == 0, "project isolation");
                bool refused = false;
                try { book.Change(null, new CageSet(Guid.NewGuid(), "ТЗА-2", new[] { "host1" }, "", "")); }
                catch (InvalidDataException) { refused = true; }
                Check(refused, "register ownership");
                var next = new CageSet(item.Id, "ТЗА-3", new[] { "host2" }, "<new/>", "state");
                book.Change(item, next);
                refused = false;
                try { book.Change(item, null); }
                catch (InvalidOperationException) { refused = true; }
                Check(refused && book.Read().Single().Applied == "state", "stale registry write");
                book.Change(next, null);
                Check(book.Read().Count == 0, "remove register entry");
                string file = Path.Combine(path, CageRegister.Fingerprint(new[] { "project-1" }) + ".tza");
                string header = File.ReadAllText(file);
                foreach (string bad in new[] { "bad-id|QQ==|||YQ==", item.Id.ToString("N") + "|/w==|||YQ==" })
                {
                    // Invalid GUID and invalid UTF-8 bytes must not be silently rewritten.
                    File.WriteAllText(file, header + bad);
                    refused = false;
                    try { book.Change(null, item); }
                    catch (InvalidDataException) { refused = true; }
                    Check(refused && File.ReadAllText(file) == header + bad, "damaged register protected");
                }
            }
            finally
            {
                if (Directory.Exists(path))
                {
                    string f = Path.Combine(path, CageRegister.Fingerprint(new[] { "project-1" }) + ".tza");
                    File.Delete(f);
                    File.Delete(f + ".lock");
                    Directory.Delete(path);
                }
            }
        }

        internal static void Run()
        {
            Wall();
            Cage();
            PitchBoundaries();
            PinsAndReleases();
            BentReleases();
            WallReturns();
            Zones();
            Register();
            Console.WriteLine("PASS  Vertical geometry, opening clearance, double mats, multi-zone layouts, ties, bent releases, wall returns, limits, register");
        }
    }
}
