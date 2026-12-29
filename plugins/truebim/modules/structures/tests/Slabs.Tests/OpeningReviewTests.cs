using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Core;
using TrueBIM.Openings;
using TrueBIM.Structures.Slabs.OpeningReview;

namespace TrueBIM.Structures.Slabs.Tests;

// Synthetic cases shared with TrueBIM's OpeningLayoutTests, plus boundary and invalid-input checks.
internal static class OpeningReviewTests
{
    internal static void Run()
    {
        Groups();
        SharedRows();
        Spacing();
        TypesAndAnchors();
        BendLengths();
        AdjacentBars();
        InvalidInputs();
    }

    private static void BendLengths()
    {
        double lan = SlabLayoutRules.OpeningAnchor(12, 435, 1.05);
        Check(lan == 500, "fixture Lan");
        foreach (int side in new[] { -1, 1 })
        foreach (double radius in new[] { 5, 6.25, 10 })
        foreach (double length in new[] { 999.99, 1000, 1000.01, 1850 })
        {
            double web = -13452.625, tip = web + side * (length - radius);
            var result = OpeningBendRule.Plan(web, tip, radius, lan);
            Check(result.Web == web && result.Tip == tip, "preserve web and full extent");
            Check(result.Split == (length > 1000), "1000 mm inclusive, outside of web");
            double leg = (result.BendTip - web) * side + radius;
            Check(Math.Abs(leg - (result.Split ? lan : length)) < 1e-7, "outside length after split");
        }
        Check(OpeningBendRule.Plan(0, 1600, 6, 1000).BendTip == 994, "Lan exactly 1000");
        Reject(() => OpeningBendRule.Plan(0, 1600, 6, 1050));
        Reject(() => OpeningBendRule.Plan(0, -1600, 6, double.NaN));
        Reject(() => OpeningBendRule.Plan(0, 1200, 6, 6));
    }

    private static void AdjacentBars()
    {
        var straight = new OpeningBarSegment(0, 0, 45, 1300, 0, 45, 6);
        var touching = new OpeningBarSegment(0, 12, 45, 494, 12, 45, 6);
        var web = new OpeningBarSegment(0, 12, 45, 0, 12, 315, 6);
        Check(!straight.Overlaps(touching) && !web.Overlaps(straight), "tangent contact is allowed");
        Check(touching.Overlaps(new OpeningBarSegment(100, 23, 45, 700, 23, 45, 6)), "parallel neighbour");
        Check(touching.Overlaps(new OpeningBarSegment(110, -60, 45, 200, 80, 45, 6)), "skew crossing");
        Check(!touching.Overlaps(new OpeningBarSegment(110, -60, 65, 200, 80, 65, 6)), "separate layers");
        Check(web.Overlaps(new OpeningBarSegment(5, -50, 180, 5, 50, 180, 5)), "bar through web");
        Check(!web.Overlaps(new OpeningBarSegment(0, 24, 45, 0, 24, 315, 6)), "two tangent webs");
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new Exception("Opening review: " + reason);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        catch (ArgumentException) { return; }
        throw new Exception("Opening review: invalid input accepted");
    }

    private static List<OpeningBox> Group(params OpeningBox[] holes) =>
        OpeningLayout.Groups(holes, (i, j) => holes[i].Gap(holes[j]));

    private static void Groups()
    {
        var nine = Enumerable.Range(0, 9).Select(i => new OpeningBox(i%3*580, i%3*580+400, i/3*580, i/3*580+400)).ToList();
        foreach (double threshold in new[] {179d,180d,181d})
            Check(OpeningLayout.ConnectedGroups(nine,(i,j)=>nine[i].Gap(nine[j]),threshold).Count ==
                (threshold > 180 ? 1 : 9), "strict 3x3 group threshold");
        Reject(() => OpeningLayout.ConnectedGroups(nine, (i,j)=>0, double.NaN));
        Check(Group(new(0, 400, 0, 380), new(0, 400, 460, 1210)).Single() == new OpeningBox(0, 400, 0, 1210),
            "vertical opening group");
        Check(Group(new(0, 200, 0, 200), new(280, 480, 0, 200)).Single() == new OpeningBox(0, 480, 0, 200),
            "width after grouping");
        Check(Group(new OpeningBox(0, 300, 0, 300)).Count == 0 &&
              Group(new OpeningBox(0, 300, 0, 300.01)).Count == 1, "300 mm threshold");
        Check(Group(new(0, 200, 0, 200), new(350, 550, 0, 200)).Count == 0 &&
              Group(new(0, 200, 0, 200), new(349.99, 550, 0, 200)).Count == 1, "150 mm gap");
        OpeningBox[] small = { new(0, 100, 0, 100), new(180, 280, 0, 100), new(430, 530, 0, 100) };
        var groups = OpeningLayout.ConnectedGroups(small, (i, j) => small[i].Gap(small[j]));
        Check(groups.Count == 2 && !groups[0].RequiresBars && groups[0].Members.SequenceEqual(new[] { 0, 1 }) &&
              groups[1].Members.Single() == 2, "small groups must retain members for pier frames");
        OpeningBox[] actual = { new(0, 400, 0, 400), new(410, 810, 0, 400) };
        Check(OpeningLayout.Groups(actual, (_, _) => 200).Count == 2 &&
              OpeningLayout.Groups(actual, (_, _) => double.MaxValue).Count == 2,
            "actual contour and concrete checks override the envelope distance");
        var chain = Enumerable.Range(0, SlabSnapshot.MaxOpenings)
            .Select(i => new OpeningBox(160 * i, 160 * i + 80, 0, 80)).ToArray();
        Check(Group(chain).Single().X1 == chain.Last().X1, "chain up to the opening limit");
        Reject(() => Group(chain.Concat(new[] { chain[0] }).ToArray()));
    }

    private static void SharedRows()
    {
        var groups = Group(new(60, 300, 0, 260), new(0, 300, 330, 1040), new(60, 300, 1110, 1330),
            new(500, 870, 100, 500), new(500, 870, 580, 1460), new(500, 760, 1530, 1790));
        Check(groups.SequenceEqual(new[] { new OpeningBox(0, 300, 0, 1330), new OpeningBox(500, 870, 100, 1790) }),
            "two chains of holes");
        var vertical = OpeningLayout.Rows(groups, true, 50, 100, 350);
        Check(vertical.Count == 6 && vertical.Contains(new(350, 0, 1790)) && vertical.Contains(new(450, 0, 1790)),
            "two rows span the whole pier");
        var horizontal = OpeningLayout.Rows(groups, false, 50, 100, 350);
        Check(horizontal.Contains(new(-50, 0, 870)) && horizontal.Contains(new(-150, 0, 870)) &&
              horizontal.Contains(new(1380, 0, 300)) && horizontal.Contains(new(1840, 500, 870)),
            "outermost edge and separate upper ends");
        foreach (int gap in new[] { 630, 700, 701 })
        {
            OpeningBox[] holes = { new(0, 320, 0, 200), new(520, 1550, -gap - 490, -gap) };
            var rows = OpeningLayout.Rows(holes, true, 50, 100, 350);
            foreach (int station in new[] { 370, 470 })
            {
                var onAxis = rows.Where(r => r.Station == station).OrderBy(r => r.Start);
                OpeningRow[] expected = gap <= 700
                    ? new[] { new OpeningRow(station, -gap - 490, 200) }
                    : new[] { new OpeningRow(station, -gap - 490, -gap), new OpeningRow(station, 0, 200) };
                Check(onAxis.SequenceEqual(expected), "anchorage threshold at gap " + gap);
            }
        }
        foreach (int offset in new[] { 150, 151 })
        {
            var pair = Group(new(0, 400, 0, 500), new(600, 1000, offset, 500 + offset));
            Check(OpeningLayout.Rows(pair, false, 50, 100, 350).Contains(new(-50, 0, 1000)) == (offset == 150),
                "shared exterior pair at offset " + offset);
        }
        OpeningBox[] chain = { new(0, 320, 0, 200), new(520, 1550, -1120, -630), new(0, 320, -1150, -850) };
        foreach (var order in new[] { chain, chain.Reverse().ToArray() })
        {
            var rows = OpeningLayout.Rows(order, true, 50, 100, 350);
            foreach (int station in new[] { 370, 470 })
                Check(rows.Single(r => r.Station == station) == new OpeningRow(station, -1150, 200),
                    "end of chain independent of enumeration");
        }
    }

    private static void Spacing()
    {
        foreach (var (width, second) in new[] { (230, 100), (250, 100), (280, 100), (300, 50),
                                               (319, 65), (320, 70), (350, 100) })
        {
            var lower = new OpeningBox(0, 1000, -600, 0);
            var upper = new OpeningBox(0, 1000, width, width + 600);
            double[] expected = { -750, -650, 50, 150, width - 50 - second, width - 50, width + 650, width + 750 };
            foreach (var order in new[] { new[] { lower, upper }, new[] { upper, lower } })
            {
                var rows = OpeningLayout.Rows(order, false, 50, 100, 350);
                Check(rows.Select(r => r.Station).OrderBy(x => x).SequenceEqual(expected.OrderBy(x => x)),
                    "only one side may move at pier width " + width);
            }
        }
        var low = new OpeningBox(0, 500, -500, 0);
        List<OpeningRow> Rows(OpeningBox high) => OpeningLayout.Rows(new[] { low, high }, false, 10, 100, 350);
        Check(Rows(new(0, 500, 230, 730)).Contains(new(160, 0, 500)), "inclusive limit 3a + 2b");
        Check(Rows(new(0, 500, 231, 731)).Contains(new(121, 0, 500)), "outside 3a + 2b");
        Check(Rows(new(510, 1010, 230, 730)).Contains(new(120, 510, 1010)), "diagonal faces");
        OpeningFace[] faces = { new(0, new(0, 0, 500), 1, 0), new(1, new(300, 0, 500), -1, 300) };
        Check(OpeningPierSpacing.ForFaces(faces, 50, 100, (_, _) => false).All(v => v == 100),
            "interrupted concrete must veto adjustment");
        Check(OpeningPierSpacing.ForFaces(faces, 50, 100).SequenceEqual(new[] { 100d, 50d }),
            "adjust only the facing side");
        // Compare against a literal 5 mm search for one face adjacent to two openings.
        for (int first = 200; first <= 350; first += 5)
        for (int next = 200; next <= 350; next += 5)
        {
            OpeningFace[] neighbours =
            {
                new(0, new(0, 0, 900), -1, 0),
                new(1, new(-first, 0, 400), 1, -first),
                new(2, new(-next, 500, 900), 1, -next)
            };
            var axes = new[] { first - 100, first - 200, next - 100, next - 200 };
            double expected = 100;
            for (int b = 100; b >= 50; b -= 5)
                if (axes.All(x => Math.Abs(x) >= 50 && Math.Abs(x - b) >= 50)) { expected = b; break; }
            var adjusted = OpeningPierSpacing.ForFaces(neighbours, 50, 100);
            Check(adjusted[0] == expected, $"shared face at {first} and {next}");
        }
    }

    private static void TypesAndAnchors()
    {
        const string background = "(ПП.Фон.) А500С Ø12 п.м.";
        const string bend = "(ПП.Обр.) А500С Ø12";
        string straight = OpeningBarTypes.MetreName(background);
        Check(straight == "(ПП.Обр.) А500С Ø12 п.м." && OpeningBarTypes.MetreName(bend) == straight &&
              OpeningBarTypes.MetreName(straight) == straight, "metre type with one suffix");
        Check(OpeningBarTypes.IsStraight(straight) && !OpeningBarTypes.IsBend(straight) &&
              OpeningBarTypes.IsBend(bend) && !OpeningBarTypes.IsStraight(bend), "000 and 200 type distinction");
        Check(OpeningBarTypes.IsGenericBackgroundMetre(background) && !OpeningBarTypes.IsStraight(background) &&
              !OpeningBarTypes.IsBend(background) && OpeningBarTypes.IsMetre(straight) && !OpeningBarTypes.IsMetre(bend),
            "background and opening family names");
        Check(OpeningBarTypes.IsStraight("( пП . ОбР ) А500С Ø12 п. м."), "spacing, dots and case");
        Check(SlabLayoutRules.OpeningAnchor(10, 435, 1.4) == 350 &&
              SlabLayoutRules.OpeningAnchor(12, 435, 1.4) == 400, "alpha one");
        Check(SlabLayoutRules.OpeningAnchor(10, 350, 1) == 350 &&
              SlabLayoutRules.OpeningAnchor(10, 350.01, 1) == 400, "round up to 50 mm");
        Check(SlabLayoutRules.OpeningAnchor(6, 100, 1) == 250 &&
              SlabLayoutRules.OpeningAnchor(20, 100, 1) == 400, "absolute and diameter minimum");
        Check(SlabLayoutRules.OpeningAnchor(32, 450, 1) == 1450 &&
              SlabLayoutRules.OpeningAnchor(36, 450, 1) == 1800 &&
              SlabLayoutRules.OpeningAnchor(40, 450, 1) == 2000, "diameter factor and limits");
        foreach (int diameter in new[] { 33, 35, 38, 41 })
            Reject(() => SlabLayoutRules.OpeningAnchor(diameter, 435, 1.4));
    }

    private static void InvalidInputs()
    {
        OpeningBox[] pair = { new(0, 400, 0, 400), new(410, 810, 0, 400) };
        foreach (double x in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -1, 0, double.MaxValue })
        {
            Reject(() => OpeningLayout.Rows(pair, false, x, 100, 350));
            Reject(() => OpeningLayout.Rows(pair, false, 50, x, 350));
            Reject(() => OpeningLayout.Rows(pair, false, 50, 100, x));
            Reject(() => SlabLayoutRules.OpeningAnchor(x, 435, 1.4));
            Reject(() => SlabLayoutRules.OpeningAnchor(10, x, 1.4));
            Reject(() => SlabLayoutRules.OpeningAnchor(10, 435, x));
            if (x != 0 && x != double.MaxValue) Reject(() => OpeningLayout.Groups(pair, (_, _) => x));
            if (x != -1 && x != 0)
            {
                Reject(() => new OpeningBox(x, 100, 0, 100));
                Reject(() => new OpeningRow(x, 10, 20));
                Reject(() => new OpeningFace(0, new(0, 10, 20), 1, x));
            }
        }
        Reject(() => new OpeningBox(200, 100, 0, 100));
        Reject(() => new OpeningRow(0, 10, 10));
        Reject(() => new OpeningFace(0, new(0, 0, 500), 0, 0));
        Reject(() => SlabLayoutRules.OpeningAnchor(10, 435, double.Epsilon));
    }
}
