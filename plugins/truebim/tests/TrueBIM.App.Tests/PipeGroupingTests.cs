using TrueBIM.App.Modules.LinkedOpenings;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PipeGroupingTests
{
    private static readonly OpeningSizes Defaults = new(10, 20, 0, 10, false);

    private static PipeOutline Pipe(double x, double y = 0, double diameter = 105) =>
        new(x, y, diameter, diameter, Defaults.Size(diameter));

    [Theory]
    [InlineData(129, 0, 1)]
    [InlineData(130, 0, 1)]
    [InlineData(130.01, 0, 2)]
    [InlineData(78, 104, 1)]
    [InlineData(100, 100, 2)]
    public void ComparesRoundedCirclesNotBoundingBoxes(double x, double y, int count) =>
        Assert.Equal(count, PipeGrouping.Plan(new[] { Pipe(0), Pipe(x, y) }, Defaults).Count);

    [Fact]
    public void ThreePipesConnectedInAChainUseOneEnvelopeAndLeaveTheFourthAlone()
    {
        var cuts = PipeGrouping.Plan(new[] { Pipe(115), Pipe(800), Pipe(230), Pipe(0) }, Defaults);
        var group = Assert.Single(cuts, c => c.Members.Length > 1);
        Assert.Equal(new[] { 0, 2, 3 }, group.Members);
        Assert.Equal(115, group.X);
        Assert.Equal(0, group.Y);
        Assert.Equal(360, group.Width);
        Assert.Equal(130, group.Height);
        Assert.Equal(800, Assert.Single(cuts, c => c.Members.Length == 1).X);
    }

    [Fact]
    public void UnequalPipesUseExtremeEdgesAndRoundOnlyAfterAddingTheGap()
    {
        var cuts = PipeGrouping.Plan(new[] { Pipe(0, 0, 105), Pipe(85, 10, 55) }, Defaults);
        var group = Assert.Single(cuts);
        Assert.Equal(30, group.X);
        Assert.Equal(0, group.Y);
        Assert.Equal(190, group.Width);
        Assert.Equal(130, group.Height);
    }

    [Fact]
    public void InsulatedPipeDimensionsAlreadyIncludeTheLayerAndPreserveFractionalClearance()
    {
        var options = new OpeningSizes(12.5, 20, 0, 0, true);
        var pipes = new[] { new PipeOutline(0, 0, 155, 155, 180), new PipeOutline(170, 0, 155, 155, 180) };
        var cut = Assert.Single(PipeGrouping.Plan(pipes, options));
        Assert.Equal(350, cut.Width);
        Assert.Equal(180, cut.Height);
    }

    [Fact]
    public void SlopedRunOnlyIncreasesTheSpanAlongTheSlope()
    {
        double cos = Math.Sqrt(0.5);
        Assert.Equal(105, PipeGrouping.ProjectedSpan(105, 200, cos, 0));
        Assert.Equal(OpeningRules.RoundSpan(105, 200, cos),
            PipeGrouping.ProjectedSpan(105, 200, -cos, cos), 6);
    }

    [Fact]
    public void ANewCornerCannotCutIntoAnotherPipeOpening()
    {
        var cuts = PipeGrouping.Plan(new[] { Pipe(0), Pipe(90, 90), Pipe(170, -30), Pipe(501) }, Defaults);
        Assert.Equal(2, cuts.Count);
        Assert.Equal(3, Assert.Single(cuts, c => c.Members.Length > 1).Members.Length);
    }

    [Fact]
    public void SeparateRowsWithClearSpaceStayIndependent()
    {
        var cuts = PipeGrouping.Plan(new[] { Pipe(0), Pipe(130), Pipe(0, 131), Pipe(130, 131) }, Defaults);
        Assert.Equal(2, cuts.Count);
        Assert.All(cuts, c => Assert.Equal(2, c.Members.Length));
    }
}
