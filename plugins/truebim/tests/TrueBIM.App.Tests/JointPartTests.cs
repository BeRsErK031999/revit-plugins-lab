using TrueBIM.App.Modules.LinkedOpenings;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class JointPartTests
{
    [Theory]
    [InlineData(-400, 0, false)]
    [InlineData(200, 300, false)]
    [InlineData(-50, -0.5, false)]
    [InlineData(5, 5, false)]
    [InlineData(5, 150, false)]
    [InlineData(-100, 2, true)]
    [InlineData(198, 250, true)]
    [InlineData(0, 100, true)]
    [InlineData(30, 200, true)]
    [InlineData(-2, 201, true)]
    public void RequiresTransverseEntryWithPositiveDepth(double first, double last, bool crosses)
    {
        Assert.Equal(crosses, JointPart.Crosses(first, last, 200));
        Assert.Equal(crosses, JointPart.Crosses(last, first, 200));
    }

    private static JointPart Part(double start, double end, bool fitting = false, double x = 0,
        RunKind kind = RunKind.Tray) => new(kind, fitting, JointPart.Skins(start, end, 200),
            start, end, x - 150, x + 150, -40, 40);

    [Fact]
    public void TransitionAndTrayTouchingInsideWallFormOneJoint()
    {
        var parts = new[] { Part(0, 100), Part(100, 200, true, 30) };
        Assert.Equal(new[] { 0, 1 }, Assert.Single(JointPart.Groups(parts)));
    }

    [Fact]
    public void InternalCouplingConnectsBothSections()
    {
        var parts = new[] { Part(0, 50), Part(150, 200, false, 50), Part(50, 150, true, 10) };
        Assert.Equal(new[] { 0, 1, 2 }, Assert.Single(JointPart.Groups(parts)));
    }

    [Fact]
    public void SameProfileOnOppositeSidesNeedsOneCutEvenWhenCouplingIsUnchecked()
    {
        var parts = new[] { Part(0, 50), Part(150, 200) };
        Assert.Single(JointPart.Groups(parts));
    }

    [Fact]
    public void SeparateRunsAndOtherServicesStayIndependent()
    {
        var parts = new[] { Part(0, 80), Part(80, 200, true, 300), Part(80, 200, true, 0, RunKind.Duct),
            Part(90, 200, true, -40), Part(0, 80, false, -20) };
        Assert.Equal(5, JointPart.Groups(parts).Count());
        Assert.Equal(2, JointPart.Groups(new[] { Part(0, 200), Part(0, 200, true) }).Count());
    }
}
