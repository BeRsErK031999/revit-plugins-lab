using System;
using System.Linq;
using TrueBIM.App.Modules.Lagarma;
using Xunit;

namespace Lagarma.Tests;

public class PlannerTests
{
    [Theory]
    [InlineData(6370, 0, "3000+3000+370", 130)]
    [InlineData(6370, 1, "3000+3000+150+220", 30)]
    [InlineData(6370, 2, null, 0)]
    [InlineData(6500, 2, "3000+3000+500", 0)]
    [InlineData(3000, 0, "3000", 0)]
    [InlineData(3000, 1, "3000", 0)]
    [InlineData(3000, 2, "3000", 0)]
    [InlineData(3001, 0, "150+2851", 149)]
    [InlineData(140, 0, null, 0)]
    [InlineData(6350, 0, "3000+3000+350", 150)]
    public void Examples(double length, int mode, string? expected, int waste)
    {
        foreach (int d in new[] { 50, 75, 110 })
            foreach (int steel in new[] { 304, 316 })
            {
                var p = Planner.Solve(length, d, steel, (Mode)mode);
                if (expected == null) { Assert.Null(p); continue; }
                Assert.NotNull(p);
                Assert.Equal(expected, string.Join("+", p.Parts.Select(x => x.Mount)));
                Assert.Equal(waste, p.Parts.Sum(x => x.Waste));
                Assert.Equal(p.Parts.Length - 1, p.Stations.Length);
                Assert.All(p.Parts, x => Assert.Equal(steel == 316, x.Stock.Code.EndsWith(" С")));
            }
    }

    [Fact]
    public void ProcurementAndReference()
    {
        var p = Planner.Solve(6370, 75, 316, Mode.Joints)!;
        Assert.Equal(new double[] { 3000, 6000 }, p.Stations);
        Assert.Equal(new double[] { 370, 3370 }, p.Stations.Reverse().Select(x => p.Length - x));
        Assert.Equal(new[] { "Р11.300.075 С", "Р11.300.075 С", "Р11.050.075 С" }, p.Parts.Select(x => x.Stock.Code));
        Assert.Equal(12400, p.Parts.Sum(x => x.Stock.Grams));
        Assert.Equal((0d, 3000d), p.Interval(0));
        Assert.Equal((3000d, 6000d), p.Interval(1));
        Assert.Equal((6000d, 6370d), p.Interval(2));
    }

    [Fact]
    public void FractionAndMinimum()
    {
        Assert.Null(Planner.Solve(6350.12345, 75, 316, Mode.Whole));
        Assert.Null(Planner.Solve(200, 75, 316, Mode.Joints, 210));
        Assert.NotNull(Planner.Solve(150, 75, 316, Mode.Joints, 210));
        Assert.Null(Planner.Solve(6370, 100, 316, Mode.Joints));
        Assert.Null(Planner.Solve(double.NaN, 75, 316, Mode.Joints));
        for (double l = 150.12345; l <= 20000; l += 17)
            foreach (var mode in new[] { Mode.Joints, Mode.Waste })
            {
                Layout p = Planner.Solve(l, 75, 316, mode)!;
                Assert.Equal(l, p.Parts.Sum(x => x.Mount), 8);
                Assert.True(p.Parts.Count(x => x.Waste > 0) <= 1);
                Assert.All(p.Parts, x => Assert.InRange(x.Mount, 150, x.Stock.Length));
                for (int i = 0; i < p.Parts.Length; i++)
                    Assert.Equal(p.Parts[i].Mount, p.Interval(i).End - p.Interval(i).Start, 7);
            }
    }

    [Fact]
    public void CompareWithReachableWholeSums()
    {
        // Independent enumeration of multisets up to 7000 mm.
        int[] lengths = { 150, 250, 500, 750, 1000, 1500, 2000, 3000 };
        var sums = new System.Collections.Generic.Dictionary<int, int>();
        void Visit(int sum, int index, int count)
        {
            if (!sums.TryGetValue(sum, out int n) || count < n) sums[sum] = count;
            for (int j = index; j < lengths.Length && sum + lengths[j] <= 7000; j++)
                Visit(sum + lengths[j], j, count + 1);
        }
        Visit(0, 0, 0);
        for (int mm = 137; mm <= 7000; mm += 7)
        {
            var choices = from kv in sums
                          where kv.Key <= mm
                          let remainder = mm - kv.Key
                          where remainder == 0 || remainder >= 150 && remainder <= 3000
                          let stock = remainder == 0 ? 0 : lengths.First(x => x >= remainder)
                          select (count: kv.Value + (stock == 0 ? 0 : 1), loss: stock - remainder);
            foreach (var mode in new[] { Mode.Joints, Mode.Waste, Mode.Whole })
            {
                var best = mode == Mode.Whole ? choices.Where(x => x.loss == 0).OrderBy(x => x.count).FirstOrDefault() :
                    mode == Mode.Joints ? choices.OrderBy(x => x.count).ThenBy(x => x.loss).FirstOrDefault() :
                    choices.OrderBy(x => x.loss).ThenBy(x => x.count).FirstOrDefault();
                var actual = Planner.Solve(mm, 50, 304, mode);
                if (best.count == 0) Assert.Null(actual);
                else
                {
                    Assert.NotNull(actual);
                    Assert.Equal(best.count, actual.Parts.Length);
                    Assert.Equal(best.loss, actual.Parts.Sum(x => x.Waste));
                }
            }
        }
    }

    [Fact]
    public void AllFactorySizesHaveBothSteels()
    {
        foreach (int d in new[] { 50, 75, 110 })
            foreach (int steel in new[] { 304, 316 })
                foreach (int length in new[] { 150, 250, 500, 750, 1000, 1500, 2000, 3000 })
                {
                    var piece = Assert.Single(Planner.Solve(length, d, steel, Mode.Whole)!.Parts);
                    Assert.Equal($"Р11.{length / 10:000}.{d:000}" + (steel == 316 ? " С" : ""), piece.Stock.Code);
                    Assert.True(piece.Stock.Grams > 0);
                }
    }

    [Theory]
    [InlineData(149.9, 150)]
    [InlineData(150, 150)]
    [InlineData(150.001, 250)]
    [InlineData(370, 500)]
    [InlineData(500.001, 750)]
    [InlineData(800, 1000)]
    [InlineData(3000, 3000)]
    public void OrderUsesFirstSufficientBlank(double mount, int blank)
    {
        var item = Planner.ForOrder(mount, 75, 316)!;
        Assert.Equal(blank, item.Stock.Length);
        Assert.Equal(blank - mount, item.Waste, 7);
        Assert.Equal(mount, item.Mount);
    }

    [Theory]
    [InlineData(6000, 2)]
    [InlineData(9000, 3)]
    [InlineData(30000, 10)]
    public void FullBlanksDoNotLoseSocketLength(int length, int count)
    {
        foreach (var mode in new[] { Mode.Joints, Mode.Waste, Mode.Whole })
        {
            var plan = Planner.Solve(length, 75, 316, mode)!;
            Assert.Equal(count, plan.Parts.Length);
            for (int i = 0; i < count; i++)
            {
                var interval = plan.Interval(i);
                Assert.Equal(3000, interval.End - interval.Start);
                Assert.Equal(0, plan.Parts[i].Waste);
            }
        }
    }

    [Fact]
    public void InvalidSinglePiecesDoNotReceiveAnArticle()
    {
        Assert.Null(Planner.ForOrder(3000.01, 75, 316));
        Assert.Null(Planner.ForOrder(500, 70, 316));
        Assert.Null(Planner.ForOrder(0, 75, 304));
        Assert.Null(Planner.ForOrder(double.NaN, 75, 304));
    }
}
