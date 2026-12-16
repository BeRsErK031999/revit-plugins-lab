using TrueBIM.App.Modules.SlabReinforcement;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class OpeningLayoutTests
{
    private static List<OpeningBox> Group(params OpeningBox[] holes) =>
        OpeningLayout.Groups(holes, (i, j) => holes[i].Gap(holes[j]));

    [Fact]
    public void GroupsNearbyHolesBeforeCheckingEitherDimension()
    {
        Assert.Equal(new OpeningBox(0, 400, 0, 1210), Assert.Single(Group(
            new(0, 400, 0, 380), new(0, 400, 460, 1210))));
        Assert.Equal(new OpeningBox(0, 480, 0, 200), Assert.Single(Group(
            new(0, 200, 0, 200), new(280, 480, 0, 200))));
        Assert.Empty(Group(new OpeningBox(0, 300, 0, 300)));
        Assert.Empty(Group(new(0, 200, 0, 200), new(350, 550, 0, 200)));
    }

    [Fact]
    public void SmallConnectedGroupRetainsItsMembersForPierFrames()
    {
        OpeningBox[] holes = { new(0, 100, 0, 100), new(180, 280, 0, 100), new(430, 530, 0, 100) };
        var groups = OpeningLayout.ConnectedGroups(holes, (i, j) => holes[i].Gap(holes[j]));
        Assert.Equal(2, groups.Count);
        Assert.Equal(new[] { 0, 1 }, groups[0].Members);
        Assert.False(groups[0].RequiresBars);
        Assert.Equal(new[] { 2 }, groups[1].Members);
    }

    [Fact]
    public void DistanceBetweenActualContoursControlsGrouping()
    {
        OpeningBox[] holes = { new(0, 400, 0, 400), new(410, 810, 0, 400) };
        Assert.Equal(2, OpeningLayout.Groups(holes, (_, _) => 200).Count);
    }

    [Fact]
    public void CoversBothExtentsInPierAndUsesOutermostEdgeAtOffsetOf100()
    {
        var groups = Group(new(60, 300, 0, 260), new(0, 300, 330, 1040), new(60, 300, 1110, 1330),
            new(500, 870, 100, 500), new(500, 870, 580, 1460), new(500, 760, 1530, 1790));
        Assert.Equal(new[] { new OpeningBox(0, 300, 0, 1330), new OpeningBox(500, 870, 100, 1790) }, groups);
        var vertical = OpeningLayout.Rows(groups, true, 50, 100, 350);
        Assert.Equal(6, vertical.Count);
        Assert.Contains(new OpeningRow(350, 0, 1790), vertical);
        Assert.Contains(new OpeningRow(450, 0, 1790), vertical);
        var horizontal = OpeningLayout.Rows(groups, false, 50, 100, 350);
        Assert.Contains(new OpeningRow(-50, 0, 870), horizontal);
        Assert.Contains(new OpeningRow(-150, 0, 870), horizontal);
        Assert.Contains(new OpeningRow(1380, 0, 300), horizontal);
        Assert.Contains(new OpeningRow(1840, 500, 870), horizontal);
    }

    [Theory]
    [InlineData(630, true)]
    [InlineData(700, true)]
    [InlineData(701, false)]
    public void CoincidentRowsCoverBothOpeningsWhenTheirAnchorsMeet(double gap, bool continuous)
    {
        var first = new OpeningBox(0, 320, 0, 200);
        var second = new OpeningBox(520, 1550, -gap - 490, -gap);
        var rows = OpeningLayout.Rows(new[] { first, second }, true, 50, 100, 350);
        foreach (var station in new[] { 370, 470 })
        {
            var onAxis = rows.Where(row => row.Station == station).OrderBy(row => row.Start).ToList();
            if (continuous)
                Assert.Equal(new OpeningRow(station, -gap - 490, 200), Assert.Single(onAxis));
            else
                Assert.Equal(new[] { new OpeningRow(station, -gap - 490, -gap), new OpeningRow(station, 0, 200) }, onAxis);
        }
    }

    [Theory]
    [InlineData(150, true)]
    [InlineData(151, false)]
    public void Exactly150SharesAnExteriorPair(double offset, bool common)
    {
        var groups = Group(new(0, 400, 0, 500), new(600, 1000, offset, 500 + offset));
        var rows = OpeningLayout.Rows(groups, false, 50, 100, 350);
        Assert.Equal(common, rows.Contains(new OpeningRow(-50, 0, 1000)));
    }

    [Fact]
    public void ConnectedChainIncludesTheFarthestEndOfEveryRow()
    {
        OpeningBox[] groups = { new(0, 320, 0, 200), new(520, 1550, -1120, -630), new(0, 320, -1150, -850) };
        foreach (var order in new[] { groups, groups.Reverse().ToArray() })
        {
            var rows = OpeningLayout.Rows(order, true, 50, 100, 350);
            foreach (var station in new[] { 370, 470 })
                Assert.Equal(new OpeningRow(station, -1150, 200), Assert.Single(rows.Where(r => r.Station == station)));
        }
    }

    [Theory]
    [InlineData(10, 350)]
    [InlineData(12, 400)]
    public void OpeningLengthUsesAlphaOne(double diameter, double length) =>
        Assert.Equal(length, SlabLayoutRules.OpeningAnchor(diameter, 435, 1.4));

    [Theory]
    [InlineData(230, 100)] // Four axes cannot fit.
    [InlineData(250, 100)] // Interleaved axes already have 50 mm.
    [InlineData(280, 100)] // Moving one side cannot resolve the conflict.
    [InlineData(300, 50)]  // The original second axes coincide.
    [InlineData(319, 65)]  // A 30 mm reduction would leave only 49 mm.
    [InlineData(320, 70)]
    [InlineData(350, 100)]
    public void PierSpacingMovesOnlyTheSecondAxisOnOneFacingSide(double width, double expectedB)
    {
        var low = new OpeningBox(0, 1000, -600, 0);
        var high = new OpeningBox(0, 1000, width, width + 600);
        var expected = new[] { -750, -650, 50, 150, width - 50 - expectedB, width - 50, width + 650, width + 750 };
        foreach (var groups in new[] { new[] { low, high }, new[] { high, low } })
            Assert.Equal(expected.OrderBy(x => x), OpeningLayout.Rows(groups, false, 50, 100, 350).Select(r => r.Station).OrderBy(x => x));
    }

    [Fact]
    public void UpperLimitUsesTheEnteredOffsetsAndFacesMustOverlap()
    {
        var low = new OpeningBox(0, 500, -500, 0);
        var high = new OpeningBox(0, 500, 230, 730);
        // a=10 and b=100 give an inclusive upper limit of 230 mm.
        Assert.Contains(new OpeningRow(160, 0, 500), OpeningLayout.Rows(new[] { low, high }, false, 10, 100, 350));
        var outside = new OpeningBox(0, 500, 231, 731);
        Assert.Contains(new OpeningRow(121, 0, 500), OpeningLayout.Rows(new[] { low, outside }, false, 10, 100, 350));
        var diagonal = new OpeningBox(510, 1010, 230, 730);
        Assert.Contains(new OpeningRow(120, 510, 1010), OpeningLayout.Rows(new[] { low, diagonal }, false, 10, 100, 350));
    }
}
