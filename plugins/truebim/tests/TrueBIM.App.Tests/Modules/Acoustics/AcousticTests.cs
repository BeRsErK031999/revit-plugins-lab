using System;
using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using TrueBIM.App.Modules.Acoustics;
using Barrier = TrueBIM.App.Modules.Acoustics.Barrier;
using Xunit;
using static TrueBIM.App.Modules.Acoustics.Spectrum;

namespace TrueBIM.App.Tests.Modules.Acoustics;

public class AcousticTests
{
    private static Assessment Run(Study s) => AssessmentEngine.Run(s, s.Pairs).Single();

    [Fact]
    public void SolidAndDeviationBudget()
    {
        var slab = Solid(250, 2500, 1);
        Assert.Equal(56, slab[7]);
        Assert.Equal((60, 25d, 36d, 8), Rate(slab));
        Assert.Equal(56, Rate(Solid(200, 2500, 1)).Index);
        Assert.NotEqual(Rate(Solid(160, 1600, 1.1)), Rate(Solid(160, 600, 1.7)));
        Assert.Throws<FormatException>(() => Solid(0, 2500, 1));
        Assert.Throws<FormatException>(() => Read("NaN 4", 2, "test"));
    }

    [Fact]
    public void ImpactHasOppositeAdverseDirectionAndNoExtrapolation()
    {
        double[] shape = { 62, 62, 62, 62, 62, 62, 61, 60, 59, 58, 57, 54, 51, 48, 45, 42 };
        Assert.Equal((58, 32d, 48d, -2), Rate(shape, true));
        Assert.Equal(75, BareImpact(500));
        Assert.Null(BareImpact(625));
        Assert.Equal(56, Floating(80));
        Assert.Null(Floating(75));
    }

    [Fact]
    public void CompoundAndParallelPathsSumTransmissionNotDecibels()
    {
        var slab = Enumerable.Repeat(50d, 16).ToArray();
        var door = Enumerable.Repeat(20d, 16).ToArray();
        var r = Composite(10, slab, new[] { (1d, door) });
        Assert.Equal(29.9611, r[7], 3);
        Assert.Throws<FormatException>(() => Composite(1, slab, new[] { (2d, door) }));
        var both = WithPaths(slab, 10, "10/0/A/100/B/200", (_, _) => slab);
        Assert.Equal(46.9897, both[0], 4);
    }

    [Fact]
    public void ReferenceRoomAndMechanicalEquipment()
    {
        var s = Example.Create(); var p = s.Pairs[0];
        s.Rooms[0].Volume = 116.1; s.Rooms[1].Volume = 107.3;
        p.Area = 10.71; p.Distance = 2.79;
        p.EffectiveR = "37.49 37.96 42.79 48.79 54.79 58.59 58.82 58.82";
        var a = Run(s);
        Assert.Equal(60, a.Rw);
        Assert.Equal(29.44, a.AirA!.Value, 2);
        Assert.InRange(a.Pressure![2], 33.57, 33.59);
        Assert.InRange(a.Margin!.Value, 15.4, 15.44);
        Assert.Equal(250, a.Critical);
        Assert.Equal(69.1, a.Wm!.Value, 1);
        Assert.Equal(Verdict.Review, a.Verdict);
        s.Sources[0].Count = 1;
        Assert.Equal(Db(2), a.Total!.Value - Run(s).Total!.Value, 5);
    }

    private static Study Complete()
    {
        var s = Example.Create(); var p = s.Pairs[0];
        p.EffectiveR = "40 48 50 55 60 60 64 64"; p.Junctions = "";
        s.Library.Devices[0].Analogue = false; s.Library.Materials[0].Analogue = false;
        p.Verified = true; p.Wm = "1 1 1"; p.Speed = ""; p.NoImpact = true; p.Maximum = 55;
        return s;
    }

    [Fact]
    public void EnabledEquipmentNeedsACardAndOnlyCountsForItsOperatingTime()
    {
        var study = Complete();
        var source = study.Sources.Single();
        source.Count = 1;
        source.Device = "";
        var missing = Run(study);
        Assert.Null(missing.AirA);
        Assert.Contains(missing.Gaps, message => message.Contains("Нет данных источника"));

        source.Device = study.Library.Devices[0].Model;
        var fullHour = Run(study).AirA!.Value;
        source.Percent = 25;
        Assert.Equal(fullHour + Db(0.25), Run(study).AirA!.Value, 6);
    }

    [Fact]
    public void ManualDoorNeedsTheBlockSpectrumAndUsesTheGrossAreaOfItsPair()
    {
        var study = Complete();
        var pair = study.Pairs.Single();
        pair.Kind = "Стена";
        pair.Area = 12;
        pair.EffectiveR = "";
        var door = new Part { Pair = pair.Key, Kind = "Дверь", Area = 1.8, Material = "Дверь" };
        study.Inserts.Add(door);
        Assert.Contains(Run(study).Gaps, message => message.Contains("Нет 16 значений R"));

        var block = study.Library.Materials.Single(m => m.Name == door.Material);
        block.Spectrum = string.Join(" ", Enumerable.Repeat(25, 16));
        block.Reference = "Тест";
        var result = Run(study);
        var shell = Solid(pair.Thickness, 2500, 1);
        var expected = shell.Select(r => -Db((10.2 * Energy(-r) + 1.8 * Energy(-25)) / 12)).ToArray();
        Assert.Equal(Rate(expected).Index, result.Rw);
        var octaves = Octaves(expected);
        for (int i = 0; i < octaves.Length; i++) Assert.Equal(octaves[i], result.DirectIsolation![i], 6);
        door.Area = 12.1;
        Assert.Contains(Run(study).Gaps, message => message.Contains("Площади вставок"));
    }

    [Fact]
    public void CheckThreeStatesAndIndependentPaths()
    {
        var s = Complete(); var p = s.Pairs[0];
        var r = Run(s);
        Assert.True(r.Verdict == Verdict.Pass, string.Join(", ", r.Gaps));
        s.Library.Devices[0].Analogue = true;
        Assert.Equal(Verdict.Review, Run(s).Verdict);
        p.Duct = "0 0 0 0 60 0 0 0"; p.Structural = p.Duct;
        var bad = Run(s);
        Assert.Equal(Verdict.Exceeded, bad.Verdict);
        Assert.InRange(bad.Pressure![4], 63, 63.02);
        Assert.Contains(bad.Advice, x => x.Contains("недостаточно"));
        p.Duct = ""; p.Structural = ""; p.Wm = "1 4 1";
        Assert.Equal(Verdict.Exceeded, Run(s).Verdict);
    }

    [Fact]
    public void CombineTransmittedNoiseAtReceiverWithoutDuplicatingLocalSources()
    {
        var s = Complete();
        var r = Run(s);
        var first = r.Total!.Value;
        var second = Study.Load(s.ToJson()).Pairs.Single();
        second.From = "C"; second.Key = "C→B";
        s.Rooms.Add(new Zone { Key = "C", Volume = s.Rooms[0].Volume });
        s.Pairs.Add(second);
        var copy = Study.Load(s.ToJson()).Sources.Single();
        copy.Zone = "C"; s.Sources.Add(copy);
        s.Library.Criteria[0].Equivalent = first + 2;
        var both = AssessmentEngine.Run(s, s.Pairs);
        Assert.All(both, x => Assert.Equal(Verdict.Exceeded, x.Verdict));
        Assert.All(both, x => Assert.Equal(first + Db(2), x.Total!.Value, 6));
        foreach (var p in s.Pairs) p.Other = "10 10 10 10 10 10 10 10";
        var plus = AssessmentEngine.Run(s, s.Pairs);
        Assert.All(plus, x => Assert.Equal(Sum(new[] { both[0].Pressure![2], 10 }), x.Pressure![2], 6));
        second.Other = "";
        Assert.All(AssessmentEngine.Run(s, s.Pairs), x => Assert.Contains(x.Gaps, m => m.Contains("различаются")));
    }

    [Fact]
    public void ModelOmissionsAreNotAutomaticallyApproved()
    {
        var s = Complete();
        s.ModelIssues.Add("Связь не загружена");
        Assert.Equal(Verdict.Review, Run(Study.Load(s.ToJson())).Verdict);
        s.ModelIssues.Clear();
        s.Sources.Add(new Emitter { On = false, Id = "M:313" });
        Assert.Equal(Verdict.Review, Run(s).Verdict);
    }

    [Fact]
    public void CatalogueDoesNotSubstituteSpectraOrInferCompliance()
    {
        var s = Complete();
        s.Sources[0].Device = s.Library.Devices[1].Model;
        var r = Run(s);
        Assert.Null(r.Total); Assert.Equal(Verdict.Review, r.Verdict);
        var p = s.Pairs[0]; p.Kind = "Стена"; s.Library.Criteria[0].MinRw = 72;
        Assert.Contains(Run(s).Advice, x => x.Contains("Вектор"));
        s.Library.Criteria[0].MinRw = 75;
        Assert.DoesNotContain(Run(s).Advice, x => x.Contains("Вектор"));
        Assert.Contains(Run(s).Advice, x => x.Contains("Модуль"));
        p.Material = "ГКЛ"; p.EffectiveR = "";
        Assert.Null(Run(s).Rw);
    }

    private static Zone Square(string key, double x, double z)
    {
        XY a = new(x, 0), b = new(x + 4, 0), c = new(x + 4, 4), d = new(x, 4);
        return new Zone
        {
            Key = key,
            Name = key,
            Base = z,
            Height = 3,
            Volume = 48,
            Area = 16,
            Footprint = new() { new(a, b, c), new(a, c, d) },
            Loops = new() { new() { a, b, c, d } }
        };
    }

    [Fact]
    public void PartialFloorIncludesOnlyIntersectionsInAllThreeModes()
    {
        foreach (var mode in new[] { 0, 1, 2 })
        {
            var l = new Layout();
            var lower = Square("M/1:10", 0, 0);
            l.Study.Rooms.AddRange(new[] { lower, Square("M/2:10", 2, 3.3), Square("M/3:10", 6, 3.3) });
            l.Floors.Add(new Barrier { Id = "slab", Face = lower.Footprint, Z = 3.25, Mm = 250 });
            l.Build(mode == 2 ? null : lower.Key, mode == 0 ? "M/2:10" : null, _ => { });
            Assert.Equal(mode == 2 ? 2 : 1, l.Study.Pairs.Count);
            Assert.All(l.Study.Pairs, p => Assert.Equal(8, p.Area, 5));
            var copy = Study.Load(l.Study.ToJson());
            Assert.Equal(16, copy.Rooms[0].Footprint.Sum(t => Tri.Area(t.Points())));
        }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public void SplitLevelInAnotherWingDoesNotHideTheFloor(bool reverse, int mode)
    {
        var layout = new Layout();
        var lower = Square("lower", 0, -11.25);
        lower.Height = 2.4384;
        var upper = Square("upper", 1, -6.9);
        layout.Study.Rooms.AddRange(new[] { lower, Square("side", 20, -10.1), upper, Square("above", 0, 0) });
        layout.Floors.Add(new Barrier { Id = "slab", Z = -7.06, Face = lower.Footprint, Mm = 250 });
        var from = reverse ? upper : lower;
        var to = reverse ? lower : upper;
        layout.Build(mode == 2 ? null : from.Key, mode == 0 ? to.Key : null, _ => { });
        var pair = Assert.Single(layout.Study.Pairs, p => p.From == from.Key && p.To == to.Key);
        Assert.Equal(12, pair.Area, 5);
        Assert.Equal(250, pair.Thickness);
        Assert.DoesNotContain(layout.Study.Pairs, p => p.From == lower.Key && p.To == "above");
    }

    [Fact]
    public void SelectedPairMustNotJumpOverAnOccupiedIntermediateStorey()
    {
        var layout = new Layout();
        layout.Study.Rooms.AddRange(new[] { Square("lower", 0, 0), Square("middle", 0, 3.2), Square("upper", 0, 6.4) });
        layout.Build("lower", "upper", _ => { });
        Assert.Empty(layout.Study.Pairs);
    }

    [Fact]
    public void CoincidentEdgesProduceTwelvePathsOnlyOnce()
    {
        var l = new Layout(); var a = Square("a", 0, 0); var b = Square("b", 0, 3.3);
        l.Study.Rooms.AddRange(new[] { a, b });
        l.Walls["w"] = new Barrier { Id = "w", Mm = 200, Material = "Железобетон" };
        foreach (var zone in l.Study.Rooms)
        {
            var pts = zone.Loops.Single();
            for (int i = 0; i < 4; i++) zone.Sides.Add(new Side { A = pts[i], B = pts[(i + 1) % 4], Wall = "w" });
        }
        l.Floors.Add(new Barrier { Id = "f", Face = a.Footprint, Z = 3.25, Mm = 250, Material = "Железобетон" });
        l.Build("a", "b", _ => { });
        Assert.Equal(12, l.Study.Pairs.Single().Junctions.Split(';').Length);
    }

    [Fact]
    public void ReceivedPathCanHavePerBandLoss()
    {
        var s = Complete(); var p = s.Pairs[0];
        p.Structural = "50 50 50 50 50 50 50 50 / 20 20 20 20 20 20 20 20";
        var x = Run(s).Total;
        p.Structural = "30 30 30 30 30 30 30 30";
        Assert.Equal(x, Run(s).Total);
    }

    [Fact]
    public void WallBoundariesAndDoorUseGrossArea()
    {
        var l = new Layout(); var a = Square("a", 0, 0); var b = Square("b", 4.2, 0);
        l.Study.Rooms.AddRange(new[] { a, b });
        l.Walls["w"] = new Barrier { Id = "w", Mm = 200 };
        a.Sides.Add(new Side { A = new(4, 0), B = new(4, 4), Wall = "w" });
        b.Sides.Add(new Side { A = new(4.2, 3), B = new(4.2, 0), Wall = "w" });
        l.Openings.Add(new Aperture { Center = new(4.1, 2), Host = "w", Width = 1, Height = 2, Z = 1 });
        l.Build("a", "b", _ => { });
        Assert.Equal(9, l.Study.Pairs.Single().Area);
        Assert.Equal(2, l.Study.Inserts.Single().Area);
    }

    [Fact]
    public void ShortRoomHeightStillFindsNextStoreyWithoutCountingFinishAsSlab()
    {
        var l = new Layout();
        var a = Square("a", 0, -11.25);
        a.Height = 2.4384;
        var b = Square("b", 1, -6.9);
        b.Height = 2.4384;
        l.Study.Rooms.AddRange(new[] { a, b, Square("c", 2, 0) });
        l.Floors.Add(new Barrier { Id = "topping", Z = b.Base, Face = b.Footprint, Mm = 160, FinishOnly = true });
        l.Build("a", null, _ => { });
        var pair = Assert.Single(l.Study.Pairs);
        Assert.Equal("b", pair.To);
        Assert.Equal(12, pair.Area, 5);
        Assert.Equal(0, pair.Thickness);
        Assert.Contains("Плита не найдена", pair.Warning);
    }

    [Fact]
    public void OppositeFinishesResolveToTheSameCoreAndDoor()
    {
        var l = new Layout();
        var a = Square("a", 0, 0);
        var b = Square("b", 4.24, 0);
        l.Study.Rooms.AddRange(new[] { a, b });
        l.Walls["left"] = new Barrier { Id = "left", Width = .02, FinishOnly = true };
        l.Walls["right"] = new Barrier { Id = "right", Width = .02, FinishOnly = true };
        a.Sides.Add(new Side { A = new(4, 0), B = new(4, 4), Wall = "left" });
        b.Sides.Add(new Side { A = new(4.24, 4), B = new(4.24, 0), Wall = "right" });
        l.Walls["core"] = new Barrier { Id = "core", Width = .2, Mm = 200, Z = 3,
            Axis = new() { new() { A = new(4.12, 0), B = new(4.12, 4) } } };
        l.Openings.Add(new Aperture { Host = "core", Center = new(4.12, 2), Width = 1, Height = 2, Z = 1 });
        l.ResolveFinishes(_ => { });
        l.Build("a", "b", _ => { });
        Assert.Equal(200, Assert.Single(l.Study.Pairs).Thickness);
        Assert.Equal(2, Assert.Single(l.Study.Inserts).Area);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ContinuousFinishFollowsTheActualCoreSegments(bool reverse)
    {
        var l = new Layout();
        var a = Square("a", 0, 0);
        var b = Square("b", 4.24, 0);
        l.Study.Rooms.AddRange(new[] { a, b });
        l.Walls["finish"] = new Barrier { Id = "finish", Width = .02, FinishOnly = true };
        a.Sides.Add(new Side { A = new(4, reverse ? 4 : 0), B = new(4, reverse ? 0 : 4), Wall = "finish" });
        b.Sides.Add(new Side { A = new(4.24, 4), B = new(4.24, 0), Wall = "long" });
        void Wall(string id, double start, double end) => l.Walls[id] = new Barrier
        {
            Id = id, Width = .2, Mm = 200, Z = 3,
            Axis = new() { new() { A = new(4.12, start), B = new(4.12, end) } }
        };
        Wall("short", 0, 1);
        Wall("duplicate", 1, 0);
        Wall("long", 4, 1);
        l.ResolveFinishes(_ => { });
        l.Build("a", "b", _ => { });
        Assert.Equal(9, Assert.Single(l.Study.Pairs).Area, 6);
        Assert.Contains(a.Sides, s => s.Wall == "finish");
        Assert.DoesNotContain(a.Sides, s => s.Wall == "short" || s.Wall == "duplicate");
    }

    [Fact]
    public void UnconfirmedWallIsNotACandidateAndHasAnExplanation()
    {
        var l = new Layout();
        var a = Square("a", 0, 0);
        var b = Square("b", 4.24, 0);
        l.Study.Rooms.AddRange(new[] { a, b });
        l.Build("a", "b", _ => { });
        Assert.Empty(l.Study.Pairs);
        Assert.Contains("общая стена", Layout.NoMatch(a, b));
        b.Base = 3.2;
        Assert.Contains("проекции", Layout.NoMatch(a, b));
    }

    [Fact]
    public void FilesUseTextCellsAndHaveAllRelationships()
    {
        var s = Example.Create(); s.Project = "=1+1"; var items = new[] { Run(s) };
        foreach (string ext in new[] { "docx", "xlsx" })
        {
            using var stream = new MemoryStream();
            if (ext == "docx") Reports.Word(stream, s.Project, items); else Reports.Excel(stream, s.Project, items);
            stream.Position = 0;
            using var z = new ZipArchive(stream, ZipArchiveMode.Read);
            var xml = z.Entries.Where(e => !e.FullName.EndsWith(".png")).Select(e => { using var f = e.Open(); return XDocument.Load(f); }).ToArray();
            if (ext == "docx")
            {
                Assert.Equal(2, z.Entries.Count(e => e.FullName.EndsWith(".png")));
                Assert.Equal(2, xml.SelectMany(d => d.Descendants()).Count(x => x.Name.LocalName == "blip"));
                Assert.NotNull(z.GetEntry("word/_rels/document.xml.rels"));
            }
            Assert.Contains(xml, d => d.ToString().Contains("=1+1"));
            Assert.DoesNotContain(xml.SelectMany(d => d.Descendants()), el => el.Name.LocalName == "f");
            Assert.NotNull(z.GetEntry("_rels/.rels"));
            string? dest = Environment.GetEnvironmentVariable("TRUEBIM_ACOUSTIC_TEST_OUTPUT");
            if (!string.IsNullOrEmpty(dest)) File.WriteAllBytes(Path.Combine(dest, "example." + ext), stream.ToArray());
        }
    }
}
