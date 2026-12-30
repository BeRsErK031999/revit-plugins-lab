using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanCrossMeasurementsTests
{
    [Theory]
    [InlineData(120, 920, 120)]
    [InlineData(250, 9800, 250)]
    [InlineData(120, 2930, 250)]
    public void ReverseTieOnlyNeedsTheOppositeThickness(double left, double clear, double right)
    {
        var spans = new PlanCrossMeasurements();
        var a = left / 304.8;
        var b = a + clear / 304.8;
        var c = b + right / 304.8;
        const string first = "wall1:5:SURFACE|wall1:6:SURFACE";
        const string gap = "wall1:6:SURFACE|wall2:5:SURFACE";
        const string last = "wall2:5:SURFACE|wall2:6:SURFACE";

        spans.Add(false, first, 0, a);
        spans.Add(false, gap, a, b);
        Assert.True(spans.Contains(false, gap, b, a));
        Assert.False(spans.Contains(false, last, c, b));

        spans.Add(false, last, c, b);
        Assert.True(spans.Contains(false, first, a, 0));
        Assert.True(spans.Contains(false, gap, a, b));
        Assert.True(spans.Contains(false, last, b, c));
    }

    [Fact]
    public void PierChainKeepsAnIndependentTieAtEachEnd()
    {
        int[] owners = [10, 20, 20, 30, 30, 40, 40, 50];
        Assert.True(PlanCrossMeasurements.IsPierChain(owners));
        Assert.True(PlanCrossMeasurements.IsPierChain(owners.Reverse().ToArray()));
        Assert.True(PlanCrossMeasurements.IsPierChain(new[] { 10, 20, 20, 30, 30, 40 }));
        Assert.False(PlanCrossMeasurements.IsPierChain(new[] { 10, 20, 20, 30 }));
        Assert.False(PlanCrossMeasurements.IsPierChain(new[] { 10, 20, 20, 30, 40, 50 }));
        Assert.False(PlanCrossMeasurements.IsPierChain(new[] { 10, 20, 20, 30, 30, 10 }));
        Assert.False(PlanCrossMeasurements.IsPierChain(new[] { 10, 20, 20, 20, 20, 40 }));
        Assert.False(PlanCrossMeasurements.IsPierChain(new[] { 10, 20, 20, 30, 30, 40, 40 }));
    }

    [Fact]
    public void StandaloneFallbackRecognizesTheLastWidthButNotTheOtherWall()
    {
        var spans = new PlanCrossMeasurements();
        const string first = "a:5:SURFACE|a:6:SURFACE";
        const string gap = "a:5:SURFACE|b:5:SURFACE";
        const string last = "b:5:SURFACE|b:6:SURFACE";
        spans.Add(false, first, 2000 / 304.8, 2120 / 304.8);
        spans.Add(false, gap, 2120 / 304.8, 7430 / 304.8);
        spans.Add(false, last, 7430 / 304.8, 7550 / 304.8);

        var middle = 7490 / 304.8;
        var half = 60 / 304.8;
        Assert.True(spans.Contains(false, last, middle - half, middle + half));
        Assert.False(spans.Contains(false, first, middle - half, middle + half));
    }

    [Fact]
    public void JoiningALongReturnCannotConsumeTheCloserPartition()
    {
        const double width = 120 / 304.8;
        const double depth = 7510 / 304.8;
        const double tie = 2270 / 304.8;
        Assert.True(PlanCrossMeasurements.IntermediateFace(0, width, width + depth, width + tie));
        Assert.True(PlanCrossMeasurements.IntermediateFace(0, width, -depth, -tie));
        Assert.False(PlanCrossMeasurements.IntermediateFace(0, width, -depth, width + tie));
        Assert.False(PlanCrossMeasurements.IntermediateFace(0, width, -depth, -depth + 0.05 / 304.8));
        Assert.False(PlanCrossMeasurements.IntermediateFace(0, width, width + tie, width + depth));
    }

    [Fact]
    public void EqualLengthsOnOtherFacesOrAtAnotherStationAreIndependent()
    {
        var spans = new PlanCrossMeasurements();
        const string pair = "wall1:6:SURFACE|wall2:5:SURFACE";
        var width = 120 / 304.8;
        spans.Add(true, pair, 0, width);
        Assert.False(spans.Contains(true, "wall1:6:SURFACE|wall2:7:SURFACE", 0, width));
        Assert.False(spans.Contains(true, pair, 1, 1 + width));
        Assert.False(spans.Contains(false, pair, 0, width));
        Assert.False(spans.Contains(true, pair, 0, 121 / 304.8));
        Assert.True(spans.Contains(true, pair, 0, 120.01 / 304.8));
    }
}
