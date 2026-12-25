using TrueBIM.App.Modules.Iszh;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PipePlanTests
{
    [Theory]
    [InlineData("g:INSTANCE:p:3:SURFACE/3001", "g:3:INSTANCE:p:3001")]
    [InlineData("g:INSTANCE:p:10:SURFACE/12", "g:10:INSTANCE:p:12")]
    [InlineData("other:INSTANCE:p:3:SURFACE/3001", null)]
    [InlineData("g:INSTANCE:other:3:SURFACE/3001", null)]
    [InlineData("g:INSTANCE:p:3:LINEAR/3001", null)]
    [InlineData("g:INSTANCE:p:3:SURFACE", null)]
    [InlineData("g:INSTANCE:p:3:SURFACE/3001:0", null)]
    [InlineData("g:INSTANCE:p:-3:SURFACE/3001", null)]
    [InlineData("g:INSTANCE:p:3:SURFACE/side", null)]
    public void GroupWitnessRequiresTheExactPipeAndBothSurfaceIndices(string path, string? expected)
    {
        Assert.Equal(expected, PipePlanGeometry.GroupSurface(path, "g", ["p"]));
    }

    [Theory]
    [InlineData("element:0:LINEAR/0", 0)]
    [InlineData("element:0:LINEAR/1", 1)]
    [InlineData("element:0:LINEAR", null)]
    [InlineData("element:0:LINEAR/10", null)]
    [InlineData("element:0:SURFACE/1", null)]
    [InlineData("element:0:LINEAR/0:INSTANCE", null)]
    public void OnlyRealCurveEndpointsAreKept(string stable, int? expected)
    {
        Assert.Equal(expected, PipePlanGeometry.EndIndex(stable));
    }

    [Theory]
    [InlineData("p:0:LINEAR/0", "p:0:LINEAR", 0)]
    [InlineData("p:0:LINEAR/1", "p:0:LINEAR", 1)]
    [InlineData("p:0:LINEAR/0", "q:0:LINEAR", null)]
    [InlineData("p:0:LINEAR/0", "p:1:LINEAR", null)]
    [InlineData("p:0:LINEAR/0", "p", null)]
    [InlineData("p:0:LINEAR/0", "p:0:LINEAR/0", null)]
    [InlineData("p:0:LINEAR", "p:0:LINEAR", null)]
    [InlineData("p:0:LINEAR/10", "p:0:LINEAR", null)]
    [InlineData("p:0:SURFACE/0", "p:0:SURFACE", null)]
    public void EndpointRequiresTheExactViewGeometryPath(string reference, string axis, int? end)
    {
        Assert.Equal(end, PipePlanGeometry.EndIndex(reference, axis));
    }

    [Fact]
    public void CoincidentRisersMustKeepBothAnchorsEvenWhenTheFirstSegmentIsZero()
    {
        var original = PipePlanGeometry.OrderedValues(["lower:0:LINEAR", "upper:0:LINEAR", "next:0:LINEAR/0"]);
        var pasted = PipePlanGeometry.OrderedValues(["upper:0:LINEAR", "upper:0:LINEAR", "next:0:LINEAR/0"]);
        Assert.NotEqual(original, pasted);
    }

    [Fact]
    public void ReversedEndPointsMatchAfterRemovingLevelOffset()
    {
        var source = new PipePlanGeometry((0, 0, 0.1), (12, 0, 0.2));
        var target = new PipePlanGeometry((12, 0, 0.2), (0, 0, 0.1));
        Assert.True(source.Matches(target));
        Assert.True(target.Matches(source));
    }

    [Fact]
    public void MatchingRequiresBothEndsAndRelativeHeights()
    {
        var original = new PipePlanGeometry((0, 0, 0), (0, 0, 10));
        Assert.False(original.Matches(new PipePlanGeometry((0, 0, 0), (0, 0, 11))));
        Assert.False(original.Matches(new PipePlanGeometry((0, 0, 0.05), (0, 0, 10))));
        Assert.False(original.Matches(new PipePlanGeometry((0, 0, 0), (0.01, 0, 10))));
        Assert.True(original.Matches(new PipePlanGeometry((0.001, 0, 0), (0, 0, 10))));
    }

    [Fact]
    public void ReversedDimensionDirectionKeepsOrderOfInteriorSegments()
    {
        string original = PipePlanGeometry.OrderedValues(["140", "165", "180", "210"]);
        Assert.Equal(original, PipePlanGeometry.OrderedValues(["210", "180", "165", "140"]));
        Assert.NotEqual(original, PipePlanGeometry.OrderedValues(["140", "180", "165", "210"]));
        Assert.NotEqual(original, PipePlanGeometry.OrderedValues(["140", "165", "180"]));
        Assert.Equal("12", PipePlanGeometry.OrderedValues(["12"]));
    }

    [Fact]
    public void RetryNeverHidesAnotherChainAnchorOrAnAlreadyExcludedElement()
    {
        var ids = PipePlanGeometry.Alternatives(new[] { 10, 30, 30, 20, 42 },
            new[] { 10, 20, 25 }, new[] { 42 });
        Assert.Equal(new[] { 30 }, ids);
        Assert.Empty(PipePlanGeometry.Alternatives(new[] { 30, 10 }, new[] { 10, 30 }, Array.Empty<int>()));
    }

    [Fact]
    public void SameHostDoesNotMakeAnEndpointAndAnAxisInterchangeable()
    {
        var axis = PipePlanGeometry.OrderedValues(["a:0:LINEAR", "b:0:LINEAR/0", "grid:0:SURFACE"]);
        Assert.NotEqual(axis, PipePlanGeometry.OrderedValues(["a:0:LINEAR/1", "b:0:LINEAR/0", "grid:0:SURFACE"]));
        Assert.NotEqual(axis, PipePlanGeometry.OrderedValues(["a:0:LINEAR", "b:0:LINEAR/1", "grid:0:SURFACE"]));
        Assert.Equal(axis, PipePlanGeometry.OrderedValues(["grid:0:SURFACE", "b:0:LINEAR/0", "a:0:LINEAR"]));
    }

    [Theory]
    [InlineData(50)]
    [InlineData(100)]
    [InlineData(200)]
    public void CaptionIsScoredInPaperMillimetresForEitherLeaderDirection(int scale)
    {
        double mm = scale / 304.8;
        var left = PipePlanGeometry.ShelfScore(-20 * mm, 3 * mm, 4.5 * mm, scale);
        var right = PipePlanGeometry.ShelfScore(3 * mm, -20 * mm, 4.5 * mm, scale);
        Assert.Equal(0, left, 10);
        Assert.Equal(left, right);
        Assert.True(PipePlanGeometry.ShelfScore(-20 * mm, 3 * mm, 5 * mm, scale) > left);
        Assert.True(double.IsInfinity(PipePlanGeometry.ShelfScore(-20 * mm, -5 * mm, 4.5 * mm, scale)));
        Assert.True(double.IsInfinity(PipePlanGeometry.ShelfScore(-20 * mm, 5 * mm, 8 * mm, scale)));
        Assert.True(double.IsInfinity(PipePlanGeometry.ShelfScore(-20 * mm, 5 * mm, -3 * mm, scale)));
    }
}
