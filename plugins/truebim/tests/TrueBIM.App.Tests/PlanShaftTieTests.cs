using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanShaftTieTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void InfillConnectsTheOutsideOfTheShaftToTheFacingSideOfConcrete(int direction)
    {
        var outside = 12.0;
        var support = outside + 3 * direction;
        var band = new PlanBox(Math.Min(outside, support), 5, Math.Max(outside, support), 5.25);
        Assert.True(PlanLayout.ShaftBridge(band, outside, 5, support, -direction, 5, 7));
        Assert.False(PlanLayout.ShaftBridge(band, outside, 5, support, direction, 5, 7));
        Assert.False(PlanLayout.ShaftBridge(band, outside, 5, support - direction, -direction, 5, 7));
    }

    [Fact]
    public void AThinSheetMayMeetTheCapAtItsEdgeButMustActuallyTouchTheSupport()
    {
        var sheet = new PlanBox(0, -0.035, 3, 0.006);
        Assert.True(PlanLayout.ShaftBridge(sheet, 0, 0, 3, -1, 0, 2));
        Assert.False(PlanLayout.ShaftBridge(sheet, 0, 0, 3, -1, sheet.Top, 2));
        Assert.False(PlanLayout.ShaftBridge(sheet, 0, 0, 3, -1, 1, 2));
        Assert.False(PlanLayout.ShaftBridge(sheet, 0, 0.02, 3, -1, 0, 2));
    }

    [Theory]
    [InlineData(0.25, true)]
    [InlineData(1.0, false)]
    public void ARealGapAtEitherEndBreaksTheTie(double gapMm, bool connected)
    {
        var gap = gapMm / 304.8;
        var band = new PlanBox(-4, 1, -2, 1.25);
        Assert.Equal(connected, PlanLayout.ShaftBridge(band, -4 - gap, 1, -2, -1, 1, 2));
        Assert.Equal(connected, PlanLayout.ShaftBridge(band, -4, 1, -2 + gap, -1, 1, 2));
    }

    [Theory]
    [InlineData(2.2, 6, 0, 2, 2, 7)]
    [InlineData(-2.2, -6, -2, 0, -7, -2)]
    public void AdjacentFloorStepReachesTheConcreteOnEitherSide(double outside, double core,
        double low, double high, double frontLow, double frontHigh)
    {
        Assert.True(PlanLayout.ShaftFloorStep(outside, 0.3, core, low, high, frontLow, frontHigh));
        Assert.False(PlanLayout.ShaftFloorStep(outside, 0.1, core, low, high, frontLow, frontHigh));
    }

    [Theory]
    [InlineData(1.95, 2, 6.1)] // The two edges do not meet.
    [InlineData(2.3, 2.3, 6.1)] // The step starts inside the shaft.
    [InlineData(2, 2, 5.9)] // The front edge stops before the support.
    public void DisconnectedOrRecessedFloorCannotGiveTheSetback(double high, double frontLow, double frontHigh)
    {
        Assert.False(PlanLayout.ShaftFloorStep(2.2, 0.3, 6, 0, high, frontLow, frontHigh));
    }
}
