using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanInteriorSectionTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void ShaftEndRequiresAFacingSupportWithRealOverlap(int direction)
    {
        double end = 12.0, outer = end + direction * 2.2;
        bool Fits(double support, double normal, double low, double high) =>
            PlanLayout.ShaftBearing(3, 3.3, end, outer, support, normal, low, high);

        Assert.True(Fits(end, direction, 2, 4));
        Assert.True(Fits(end, direction, 3.25, 4));
        Assert.False(Fits(end, direction, 3.3, 4));
        Assert.False(Fits(end, direction, 2, 3));
        Assert.False(Fits(end, -direction, 2, 4));
        Assert.False(Fits(end + 1 / 304.8, direction, 2, 4));
    }

    [Theory]
    [InlineData(370, 620, 2495, 2570, 6720, true)]
    [InlineData(370, 620, 2570, 2645, 6570, true)]
    [InlineData(370, 620, 620, 695, 6720, false)]
    [InlineData(370, 620, 610, 685, 6720, false)]
    [InlineData(370, 620, 2495, 2570, 2550, false)]
    [InlineData(-10, 240, 2495, 2570, 6720, false)]
    public void LinedSectionNeedsTwoDistinctPartitionsAndAClearStop(
        double a, double b, double c, double d, double stop, bool valid) =>
        Assert.Equal(valid, PlanLayout.LinedBay(0, a / 304.8, b / 304.8, c / 304.8, d / 304.8, stop / 304.8));
}
