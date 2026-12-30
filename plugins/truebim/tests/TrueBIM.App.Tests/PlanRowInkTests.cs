using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;
using Ink = TrueBIM.App.Modules.PlanAnnotations.PlanLayout.RowInk;

namespace TrueBIM.App.Tests;

public sealed class PlanRowInkTests
{
    [Theory]
    [InlineData(100)]
    [InlineData(120)]
    public void MovingElevationByOneFrameCanClearBothOpeningAndTie(double paper)
    {
        PlanPoint At(double x, double y) => new(x * paper, y * paper);
        var original = Ink.Frame(paper, At(0, 0));
        var box = PlanLayout.ElevationFrame(paper);
        var shifted = Ink.Frame(paper, At((box.Left - box.Right) / paper, 0));
        var chain = new Ink(paper);
        chain.Line(At(-2.5, 2.5), At(38, 2.5));
        chain.Line(At(-2.5, 1.5), At(-2.5, 6));
        var tie = new Ink(paper);
        tie.Line(At(-32, 5.8), At(-4.5, 5.8));
        tie.Line(At(-4.5, 5.8), At(-4.5, 6.5));
        tie.Label(At(-26, 1.75), 6 * paper, 2.5 * paper, true);

        Assert.False(original.ClearOf(chain));
        Assert.True(shifted.ClearOf(chain));
        Assert.True(shifted.ClearOf(tie));
        Assert.False(shifted.ClearOf(tie.Shift(true, -paper)));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1.5, false)]
    [InlineData(2, true)]
    public void AdjacentRevealWitnessMustClearTheWholeInnerTick(double gap, bool fits)
    {
        const double paper = 120;
        var inner = new Ink(paper);
        inner.Line(new(20, 150), new(-70, 60));
        inner.Line(new(20, 150), new(110, 240));
        inner.Line(new(20, 150), new(20, 270));
        var outer = new Ink(paper);
        outer.Line(new(0, gap * paper), new(0, 1232));

        Assert.Equal(fits, outer.ClearOf(inner, 0.06));
        Assert.Equal(fits, inner.ClearOf(outer, 0.06));
    }

    [Fact]
    public void WitnessesThroughAnOpeningChainStillBlockANewRowWithClearNumbers()
    {
        var openings = new Ink(120);
        openings.Line(new(0, 0), new(5125, 0));
        var reveal = new Ink(120);
        reveal.Line(new(705, -540), new(3970, -540));
        reveal.Line(new(705, -540), new(705, 450));
        reveal.Line(new(3970, -540), new(3970, 570));

        Assert.False(reveal.AtTick(openings));
        Assert.False(reveal.ClearOf(openings, 0.06));
    }

    [Fact]
    public void AFrameCentreOnTheFloorDoesNotGuaranteeSpaceForTheCorners()
    {
        var frame = PlanLayout.ElevationFrame(120);
        var origin = new PlanPoint(8300, 9395);
        bool OnFloor(PlanPoint pt) => pt.X > 7600 || pt.Y < 9800;
        Assert.True(OnFloor(origin));
        Assert.False(frame.FitsAt(origin, OnFloor));
        Assert.True(frame.FitsAt(origin.Shift(40, 0), OnFloor));
    }

    [Theory]
    [InlineData(true, 120)]
    [InlineData(false, 100)]
    public void AdjacentShelvesMustNotCutNumbersInTheirOwnChain(bool horizontal, double paper)
    {
        PlanPoint At(double x, double y) => horizontal ? new(x * paper, y * paper) : new(-y * paper, x * paper);
        var ink = new Ink(paper);
        ink.Label(At(0, 0), 5 * paper, 2.5 * paper, horizontal);
        ink.Line(At(-3, 0), At(3, 0));
        ink.Label(At(1, 4), 5 * paper, 2.5 * paper, horizontal);
        ink.Line(At(-2, 4), At(4, 4));
        Assert.True(ink.ClearNumbers());

        ink.Line(At(0, 6), At(-3, 1));
        Assert.False(ink.ClearNumbers());
    }

    [Fact]
    public void ShelfNumbersMustNotOverlapEvenWhenLeadersAreClear()
    {
        var ink = new Ink(1);
        ink.Label(new(0, 0), 6, 2.5, true);
        ink.Label(new(5.5, 0), 6, 2.5, true);
        Assert.False(ink.ClearNumbers());
    }

    [Fact]
    public void TickStrokeCanReachTheCornerOfATextBox()
    {
        var ink = new Ink(1);
        ink.Label(new(0, 0), 4, 2.5, true);
        ink.Line(new(2.16, 3.5), new(2.91, 4.25));
        Assert.False(ink.ClearNumbers());
    }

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

    [Theory]
    [InlineData(true, 100)]
    [InlineData(false, 120)]
    public void DisplacedNumberNeedsItsOwnPrintedShelf(bool horizontal, double paper)
    {
        var ink = new Ink(paper);
        PlanPoint At(double x, double y) => horizontal ? new(x * paper, y * paper) : new(y * paper, x * paper);
        var head = At(-3, -5);
        ink.Line(At(-2, 0), At(2, 0));
        ink.Line(At(0, 0), At(-1, -5));
        ink.Label(head, 4 * paper, 2.5 * paper, horizontal);
        ink.Line(At(-4, -6), At(-1, -6));
        ink.Line(At(1, -5), At(5, -5));
        Assert.False(ink.HasShelf(head, horizontal));
        ink.Line(At(-1, -5), At(-5, -5));
        Assert.True(ink.HasShelf(head, horizontal));
        Assert.False(ink.HasShelf(head, !horizontal));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(100, false)]
    public void LowerTieMustClearTheUpperTick(double lift, bool fits)
    {
        const double paper = 120;
        var lower = new Ink(paper);
        lower.Line(new(0, 0), new(2490, 0));
        lower.Label(new(2010, lift), 782, 300, true);
        var upper = new Ink(paper);
        upper.Line(new(2445, 570), new(2355, 480));
        upper.Line(new(2445, 570), new(2445, 160));

        Assert.True(lower.ClearNumbers());
        Assert.Equal(fits, lower.ClearOf(upper, 0.06));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-40, true)]
    public void StackedTiesKeepTheTopNumberBetweenWallAndBaseline(double lift, bool fits)
    {
        const double paper = 120;
        var row = new Ink(paper);
        row.Line(new(0, 0), new(960, 0));
        row.Label(new(460, lift), 568, 300, true);
        var outline = new Ink(paper);
        outline.Line(new(0, 410), new(960, 410), false);

        Assert.True(row.ClearNumbers());
        Assert.Equal(fits, row.ClearOf(outline, 0.06));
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

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(120)]
    public void FullWitnessThroughVisibleElevationIsFoundInEitherStrokeOrder(double paper)
    {
        var frame = PlanLayout.ElevationFrame(paper).Shift(2 * paper, 4 * paper);
        var row = new Ink(paper);
        row.Line(new(0, 15 * paper), new(0, paper));
        row.Line(new(5 * paper, paper), new(5 * paper, 16 * paper));

        Assert.Equal(paper, row.WitnessEnd(0, 15 * paper, frame));
        Assert.Equal(paper, row.WitnessEnd(5 * paper, 15 * paper, frame));
        Assert.Null(row.WitnessEnd(0, 16 * paper, frame));
        Assert.Null(row.WitnessEnd(0, 8 * paper, frame));
        Assert.False(row.ClearOf(Ink.Frame(paper, new(2 * paper, 4 * paper))));
    }

    [Fact]
    public void MovedElevationMustPrintAtTheRequestedOrigin()
    {
        var frame = new Ink(100);
        frame.Line(new(-500, 300), new(700, 300), false);
        frame.Line(new(700, 300), new(700, 800), false);
        frame.Line(new(700, 800), new(-500, 800), false);
        var target = PlanLayout.ElevationFrame(100).Shift(100, 300);

        Assert.False(frame.MatchesFrame(target));
        frame.Line(new(-500, 800), new(-500, 300), false);
        Assert.True(frame.MatchesFrame(target));
        Assert.False(frame.MatchesFrame(target.Shift(0, -90)));
        Assert.False(frame.MatchesFrame(target.Expand(2)));
    }

    [Fact]
    public void PartialStrokesGripsAndAdjacentStationsDoNotStartAMove()
    {
        var frame = PlanLayout.ElevationFrame(1);
        var row = new Ink(1);
        row.Line(new(0, -2), new(0, 1));
        row.Line(new(0, 4), new(0, 12));
        row.Line(new(0, -2), new(4, 12));
        row.Line(new(-7, -2), new(-7, 12));
        row.Line(new(2, -2), new(2, 12));

        Assert.Null(row.WitnessEnd(0, 12, frame));
        Assert.Null(row.WitnessEnd(-7, 12, frame));
        Assert.Null(row.WitnessEnd(2.1, 12, frame));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(120)]
    public void ShortenedTieMustClearBothTheShelfAndTheShiftedFrame(double paper)
    {
        PlanPoint At(double x, double y) => new(x * paper, y * paper);
        var mark = new Ink(paper);
        mark.Line(At(-7.5, 0), At(7.5, 0), false);
        mark.OpeningLabel(At(0, 0), "170");
        var tie = new Ink(paper);
        tie.Line(At(2.25, 1.25), At(15, 1.25));
        tie.Line(At(3.25, 1.25), At(2.5, 0.5));
        tie.Label(At(8, 1.25), 6 * paper, 2.5 * paper, true);

        Assert.True(tie.ClearOf(mark));
        Assert.False(tie.Shift(true, -0.5 * paper).ClearOf(mark));
        Assert.False(tie.ClearOf(Ink.Frame(paper, At(6, 4))));
        Assert.True(tie.ClearOf(Ink.Frame(paper, At(6, 5))));
        var wider = new Ink(paper);
        wider.OpeningLabel(At(0, 0), "484");
        Assert.False(tie.ClearOf(wider));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, 120)]
    [InlineData(false, 50)]
    [InlineData(false, 120)]
    public void PrintedExtensionMustReachTheNumberOnTheSameAxis(bool horizontal, double paper)
    {
        PlanPoint At(double value, double axis = 8) =>
            horizontal ? new(value * paper, axis * paper) : new(axis * paper, value * paper);
        var row = new Ink(paper);
        bool Reaches(double end, double number) =>
            row.ReachesNumber(horizontal, 8 * paper, end * paper, number * paper);
        row.Line(At(-1), At(29));
        row.Line(At(40), At(33));
        row.Line(At(28, 8.5), At(35, 8.5));
        row.Line(At(28), At(35, 9));
        Assert.False(Reaches(28, 37));
        Assert.False(Reaches(0, -4));

        row.Line(At(33), At(28));
        row.Line(At(-0.5), At(-5));
        Assert.True(Reaches(28, 37));
        Assert.True(Reaches(0, -4));
        Assert.False(Reaches(28, 41));
    }
}
