using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanGridInkTests
{
    [Fact]
    public void ShiftedBubbleChangesTheDashPhaseAndTheEndsStaySolid()
    {
        const double scale = 120;
        var top = new PlanPoint(0, 19016.33106);
        var bend = new PlanPoint(0, -2788.74796);
        var ink = PlanGridInk.DashDot(top, bend, scale, 1200, 240, 600);
        Assert.Equal(23, ink.Count);
        Assert.Equal(ink, PlanGridInk.DashDot(bend, top, scale, 1200, 240, 600));
        Assert.True(ink[0].Bottom < bend.Y && ink[0].Top > bend.Y + 600);
        Assert.True(ink.Last().Top > top.Y && ink.Last().Bottom < top.Y - 600);
        var strokes = ink.Select(b => b.Expand(-0.075 * scale)).ToList();
        Assert.Contains(strokes, b => Math.Abs(b.Top - 9585.54) < 0.1);
        Assert.Contains(strokes, b => Math.Abs(b.Bottom - 9825.54) < 0.1 &&
            Math.Abs(b.Top - b.Bottom - 63.5) < 0.01);
    }

    [Fact]
    public void OnlyTheOverlapOfBothSpacesIsClear()
    {
        var host = PlanGridInk.DashDot(new(-3450, 0), new(37009.75176, 0), 100, 1000, 200, 0);
        var link = PlanGridInk.DashDot(new(-3436.28839, 0), new(37621.50006, 0), 100, 1000, 200, 500);
        static bool Hit(IEnumerable<PlanBox> ink, double x) =>
            ink.Any(b => b.Intersects(PlanBox.Around(new(x, 0), 10, 100)));

        Assert.False(Hit(host, 24100));
        Assert.True(Hit(link, 24100));
        Assert.False(Hit(host.Concat(link), 24200));
        Assert.True(Hit(host, 24300));
        Assert.False(Hit(link, 24300));
    }

    [Fact]
    public void NoDashMapForASkewOrClippedDatum()
    {
        Assert.Empty(PlanGridInk.DashDot(default, new(2500, 2500), 100, 1000, 200, 0));
        Assert.Empty(PlanGridInk.DashDot(default, new(2500, 0), 100, 1000, 200, 500));
    }
}
