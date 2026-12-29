using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;
using Ink = TrueBIM.App.Modules.PlanAnnotations.PlanLayout.RowInk;

namespace TrueBIM.App.Tests;

public sealed class PlanRowInkTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(120)]
    public void SeparatesStrokesByPrintedWeightAndScale(double paper)
    {
        var row = new Ink(paper);
        var witness = new Ink(paper);
        row.Line(new(0, 0), new(-0.75 * paper, -0.75 * paper));
        witness.Line(new(-paper, -0.9 * paper), new(-0.4 * paper, -0.9 * paper));

        Assert.True(row.AtTick(witness));
        Assert.False(row.ClearOf(witness));
        Assert.True(row.Shift(true, 0.5 * paper).ClearOf(witness));
        Assert.True(row.AtTick(witness));
    }

    [Fact]
    public void SlopingLeaderBlocksTheTickOnlyWhereInkTouches()
    {
        var tick = new Ink(100);
        tick.Line(new(0, 0), new(75, 75));
        var leader = new Ink(100);
        leader.Line(new(-100, 175), new(175, -100), false);
        var parallel = new Ink(100);
        parallel.Line(new(-100, 0), new(150, 250), false);

        Assert.True(tick.AtTick(leader));
        Assert.False(tick.AtTick(parallel));
        Assert.True(tick.ClearOf(parallel));
        Assert.True(tick.Shift(false, 200).ClearOf(leader));
    }

    [Fact]
    public void PreserveOnlyTheExistingOpenCrossing()
    {
        var span = new Ink(100);
        span.Line(new(-500, 0), new(500, 0));
        var through = new Ink(100);
        through.Line(new(0, -600), new(0, 600));

        var next = span.Shift(true, 100);
        Assert.False(next.ClearOf(through));
        Assert.True(next.ClearOf(through, original: span));
        Assert.False(span.Shift(true, 550).ClearOf(through, original: span));
    }

    [Fact]
    public void CannotMoveAnInlineNumberOverAnExistingLabel()
    {
        var row = new Ink(100);
        row.Label(new(0, 0), 315, 250, false);
        var next = new Ink(100);
        next.Label(new(500, 0), 470, 250, false);

        Assert.True(row.ClearOf(next));
        Assert.False(row.Shift(false, 300).ClearOf(next));
        Assert.True(row.Shift(false, 300, 0).ClearOf(next));
    }

    [Fact]
    public void OutsideShelfCanMoveLessThanItsChain()
    {
        var row = new Ink(100);
        row.Line(new(0, -900), new(0, 0));
        row.Line(new(-515, -420), new(0, 0));
        row.Line(new(-515, -780), new(-515, -420));
        row.Label(new(-515, -600), 315, 250, false);
        row.Label(new(0, -350), 315, 250, false);
        var nearby = new Ink(100);
        nearby.Line(new(-1190, -550), new(-1115, -625));

        Assert.False(row.Shift(false, -300).ClearOf(nearby));
        Assert.True(row.Shift(false, -300, -515, -200).ClearOf(nearby));
    }

    [Fact]
    public void AdjacentTiesShareTheSameWallAndKeepTheOutsideShelf()
    {
        var width = new Ink(100);
        width.Line(new(334, 0), new(409, -75));
        width.Line(new(334, -75), new(409, -150));
        width.Line(new(334, -175), new(334, 100));
        width.Label(new(334, -475), 315, 250, false);
        var tie = new Ink(100);
        tie.Line(new(0, 62.5), new(815, -274.5));
        tie.Line(new(815, -274.5), new(815, -751));
        tie.Label(new(815, -537.5), 425, 250, false);

        Assert.True(width.AtTick(tie));
        Assert.False(width.ClearOf(tie));
        Assert.True(width.Shift(false, -300).ClearOf(tie.Shift(false, 300, 815)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(120)]
    public void RecenteredNumberClearsAnOverhangButStillBlocksItsNewLocation(double paper)
    {
        var before = new Ink(paper);
        var after = new Ink(paper);
        before.Line(new(-5 * paper, 0), new(10 * paper, 0));
        after.Line(new(-paper, 0), new(10 * paper, 0));
        before.Label(new(-3 * paper, 0), 6 * paper, 2.5 * paper, true);
        after.Label(new(5 * paper, 0), 6 * paper, 2.5 * paper, true);
        var width = new Ink(paper);
        width.Line(new(-3 * paper, -0.8 * paper), new(-2.25 * paper, -0.05 * paper));
        var leader = new Ink(paper);
        leader.Line(new(4 * paper, paper), new(6 * paper, paper), false);

        Assert.True(before.AtTick(width));
        Assert.True(after.ClearOf(width));
        Assert.False(after.ChangesFrom(before).ClearOf(leader));
        Assert.True(before.ClearOf(leader));
    }

    [Fact]
    public void OnlyUnchangedWitnessesAreExcludedFromTheRecenterCheck()
    {
        var before = new Ink(100);
        before.Line(new(0, -900), new(0, 0));
        var after = new Ink(100);
        after.Line(new(0, 0), new(0, -900));
        after.Line(new(200, 0), new(200, -900));
        var tick = new Ink(100);
        tick.Line(new(-75, -775), new(0, -700));

        Assert.False(after.ClearOf(tick));
        Assert.True(after.ChangesFrom(before).ClearOf(tick));
        Assert.False(after.ChangesFrom(before).ClearOf(tick.Shift(false, 200)));
    }
}
