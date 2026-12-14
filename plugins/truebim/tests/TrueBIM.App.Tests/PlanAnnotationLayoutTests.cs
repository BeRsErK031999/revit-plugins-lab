using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanAnnotationLayoutTests
{
    [Theory]
    [InlineData("(Проем) Дверь", "двер|door|!проем", false)]
    [InlineData("(Дверь) СтальПожар", "двер|door|!проем", true)]
    [InlineData("Окно ПВХ", "!подокон|!экран", true)]
    [InlineData("Окно Защитный экран", "!подокон|!экран", false)]
    [InlineData("Панель", "шахт | перегород", false)]
    [InlineData("Панель", " ", true)]
    [InlineData("Шахта", " | шахт |", true)]
    public void FilterUsesAlternativesAndHonoursExclusions(string name, string filter, bool matches)
    {
        Assert.Equal(matches, PlanLayout.MatchesFilter(name, filter));
    }

    [Fact]
    public void CoincidentFacesDoNotGenerateZeroOrSubMillimetreSegments()
    {
        var stations = PlanLayout.DistinctStations(new[] { 105, 100, 0, 100, 100.4, 101 }, mm => mm / 304.8);
        Assert.Equal(new[] { 0d, 100, 101, 105 }, stations);
    }

    [Fact]
    public void SegmentCheckAcceptsReversedDirectionAndRejectsMissingOrIncorrectValues()
    {
        Assert.True(PlanLayout.Matches(-2700.4 / 304.8, 2700 / 304.8));
        Assert.False(PlanLayout.Matches(2700.6 / 304.8, 2700 / 304.8));
        Assert.False(PlanLayout.Matches(null, 0));
    }

    [Theory]
    [InlineData(50, true)]
    [InlineData(100, false)]
    public void OccupiedCentreShiftsMarkPerpendicularToHostInPaperUnits(int scale, bool vertical)
    {
        var paper = scale / 304.8;
        var layout = new PlanLayout(paper);
        var centre = new PlanPoint(10, 20);
        layout.Reserve(PlanBox.Around(centre, 2 * paper, 2 * paper));
        var result = layout.Find(centre, 3, 3, vertical, true, _ => true);
        Assert.Equal(vertical ? centre.Shift(6 * paper, 0) : centre.Shift(0, 6 * paper), result);
    }

    [Fact]
    public void ExhaustedRoomCandidatesReturnNoPoint()
    {
        var layout = new PlanLayout(1);
        Assert.Null(layout.Find(new(0, 0), 9, 9, false, true, _ => false));
    }
}
