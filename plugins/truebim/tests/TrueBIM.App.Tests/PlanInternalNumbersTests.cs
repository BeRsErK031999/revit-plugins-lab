using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanInternalNumbersTests
{
    // Coordinates are relative to the centre of each segment. The two
    // short returns sit on opposite sides of a corridor grid.
    [Theory]
    [InlineData(true, 70, 510, 0, 315, 435, -175, 435, 875)]
    [InlineData(true, 2560, 0, 25, 630, 280, -82, 280, 737)]
    [InlineData(true, 180, 460, 0, 426, 650, -40, 650, 560)]
    [InlineData(false, 50, 0, -325, 315, -100, -1535, -100, -75)]
    [InlineData(false, 250, 0, -495, 474, -2061, -375, 596, -375)]
    [InlineData(false, 60, 25, 330, 315, -306, -20, -306, 670)]
    [InlineData(false, 60, -25, 330, 315, -294, 70, -294, 670)]
    [InlineData(true, 260, -500, 0, 474, -380, -900, -380, 748)]
    public void PrintedWitnessMustClearDigits(bool horizontal, double length,
        double x, double y, double width, double x1, double y1, double x2, double y2)
    {
        var field = new PlanLayout.InternalNumbers(new(100), 100);
        field.Text(1, new(x, y), width, 250, horizontal);
        field.Stroke(2, new(x1, y1), new(x2, y2));
        var target = field.Refit(1, default, new(x, y), horizontal, length);
        Assert.True(target.HasValue);
        var p = target.Value;
        var ink = horizontal
            ? new PlanBox(p.X - width / 2, p.Y + 50, p.X + width / 2, p.Y + 335)
            : new PlanBox(p.X - 335, p.Y - width / 2, p.X - 50, p.Y + width / 2);
        Assert.False(ink.Expand(13).Intersects(PlanBox.Span(new(x1, y1), new(x2, y2))));
    }

    [Fact]
    public void ShortEndMustClearBothWitnessesWhileStayingBeyondTheSameTick()
    {
        var layout = new PlanLayout(100);
        layout.Grid(new(225, -1000, 245, 1000));
        layout.Grid(new(-1000, 490, 1500, 510));
        layout.Obstacle(new(-125, -1200, 125, 450));
        var field = new PlanLayout.InternalNumbers(layout, 100);
        field.Text(1, new(510, 0), 315, 250, true);
        field.Stroke(1, new(302, 0), new(668, 0));
        field.Stroke(2, new(435, -175), new(435, 875));
        field.Stroke(2, new(725, -175), new(725, 372));
        var target = field.Refit(1, default, new(510, 0), true, 70);
        Assert.True(target.HasValue);
        Assert.True(target.Value.X > 725 + 315.0 / 2);
        Assert.Equal(0, target.Value.Y);
    }

    [Fact]
    public void VerticalReturnCannotMoveOntoTheNextGrid()
    {
        var layout = new PlanLayout(100);
        layout.Grid(new(-74, -1000, -54, 1000));
        var field = new PlanLayout.InternalNumbers(layout, 100);
        field.Text(1, new(-25, 330), 315, 250, false);
        field.Stroke(1, new(-25, 122), new(-25, 488));
        field.Stroke(2, new(-294, 70), new(-294, 670));
        field.Stroke(2, new(-294, 670), new(1106, 670));
        var target = field.Refit(1, default, new(-25, 330), false, 60);
        Assert.True(target.HasValue);
        var p = target.Value;
        var box = new PlanBox(p.X - 335, p.Y - 157.5, p.X - 50, p.Y + 157.5);
        Assert.False(layout.OverGrid(box));
        Assert.False(box.Intersects(new(-295, 70, -293, 670)));
    }

    [Fact]
    public void OwnStrokeOrShortWitnessDoesNotMoveAClearNumber()
    {
        var field = new PlanLayout.InternalNumbers(new(1), 1);
        field.Text(1, default, 6, 2.5, true);
        field.Stroke(1, new(-2, -2), new(-2, 4));
        field.Stroke(2, new(1, -4), new(1, 0));
        Assert.Null(field.Refit(1, default, default, true, 16));
    }

    [Fact]
    public void KeepOriginalWhenEveryAlternativeIsObstructed()
    {
        var layout = new PlanLayout(1);
        layout.Obstacle(new(-20, -20, 20, 20));
        var field = new PlanLayout.InternalNumbers(layout, 1);
        field.Text(1, default, 6, 2.5, true);
        field.Stroke(2, new(-2, -4), new(-2, 4));
        Assert.Null(field.Refit(1, default, default, true, 16));
    }

    [Fact]
    public void AvoidGridAndNeighbouringNumberWithoutLeavingTheBay()
    {
        var layout = new PlanLayout(1);
        layout.Grid(new(-4, -10, -3.9, 10));
        var field = new PlanLayout.InternalNumbers(layout, 1);
        field.Text(1, default, 6, 2.5, true);
        field.Text(2, new(7, 0), 4, 2.5, true);
        field.Stroke(2, new(-2, -10), new(-2, 10));
        var p = field.Refit(1, default, default, true, 16);
        Assert.True(p.HasValue);
        Assert.InRange(p.Value.X, 1.14, 1.86);
        Assert.Equal(0, p.Value.Y);
    }
}
