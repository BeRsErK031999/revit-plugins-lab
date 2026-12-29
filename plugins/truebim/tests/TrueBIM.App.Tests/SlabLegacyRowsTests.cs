using TrueBIM.App.Modules.SlabReinforcement;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class SlabLegacyRowsTests
{
    [Fact]
    public void PartitionPreservesEdgeStationsAndDoesNotDuplicateBoundaries()
    {
        var rows = SlabLayoutRules.Stations(6140, 200).ToArray();
        var runs = SlabLegacyRows.Runs(rows, .05).ToList();
        Assert.Equal(rows, runs.SelectMany(run => run));
        Assert.Equal(new double[] { 6040, 6090 }, runs.Last());
        Assert.All(runs, run =>
        {
            Assert.True(run.Length >= 2);
            double pitch = run[1] - run[0];
            for (int i = 2; i < run.Length; ++i)
                Assert.InRange(Math.Abs(run[i] - run[0] - i * pitch), 0, .05);
        });
    }

    [Fact]
    public void SingleUnplaceableStationRejectsWholeLayout()
    {
        Assert.Throws<InvalidOperationException>(() =>
            SlabLegacyRows.Runs(new double[] { 50, 250, 300 }, .05).ToList());
    }

    [Fact]
    public void CanSplitTwoPairsWhenTheFinalIntervalIsDifferent()
    {
        double[][] runs = SlabLegacyRows.Runs(new double[] { 0, 200, 400, 450 }, .05).ToArray();
        Assert.Equal(2, runs.Length);
        Assert.Equal(new double[] { 0, 200 }, runs[0]);
        Assert.Equal(new double[] { 400, 450 }, runs[1]);
    }
}
