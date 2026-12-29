using TrueBIM.App.Modules.Iszh;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class ExteriorGridTests
{
    [Fact]
    public void SameLevelKeepsBothMeasuredRowsInsteadOfAveragingFloors()
    {
        GridRows original = new(19.155, 24.155);
        var rows = GridRows.Choose([(new(11.53, 16.53), 0), (original, 1), (new(12, 17), 0)], 44, 0, false);
        Assert.Equal(original, rows);
    }

    [Fact]
    public void MoreSpecificNameSeparatesTwoSystemsOnTheSameLevel()
    {
        const string target = "План 1 этажа ПК копия 1";
        int main = GridRows.Rank(true, "План 1 этажа", target);
        int fire = GridRows.Rank(true, "План 1 этажа ПК", target);
        Assert.True(fire > main);
        Assert.Equal(0, GridRows.Rank(false, "План 1 этажа ПК", target));
        Assert.Equal(1, GridRows.Rank(true, "План 1", "План 10 этажа"));
        var result = GridRows.Choose([(new(20.7, 25.7), main), (new(13.76, 18.76), fire)], 35, 0, false);
        Assert.Equal(new GridRows(13.76, 18.76), result);
    }

    [Fact]
    public void ShortenedViewEndsExcludeSampleAndOldPairOutsideHeads()
    {
        var result = GridRows.Choose([(new(57.62, 63.62), 3), (new(19, 24), 1)], 20, 0, false);
        Assert.Equal(new GridRows(12.5, 17.5), result);
    }

    [Fact]
    public void NeverExtrapolatePastVisibleEndsWhenThereIsNoRoom()
    {
        Assert.Null(GridRows.Choose([], 16, 10, false));
        Assert.Equal(new GridRows(13, 18), GridRows.Choose([], 18, 10, false));
        Assert.Equal(new GridRows(9, 14), GridRows.Choose([], 14, 0, false));
    }

    [Fact]
    public void TwoGridsOnlyRequireSpaceForOneLine()
    {
        Assert.Equal(8, GridRows.Choose([], 8, 0, true)!.Value.Steps);
        Assert.Null(GridRows.Choose([], 8, 0, false));
    }

    [Fact]
    public void PreserveNonStandardSpacingOnRoof()
    {
        var roof = new GridRows(17.089, 26.882);
        Assert.Equal(roof, GridRows.Choose([(roof, 1)], 30, 0, false));
    }

    [Fact]
    public void FallbackUsesAnActualPairFromOtherFloors()
    {
        var samples = new[] { (new GridRows(19, 24), 0), (new GridRows(10, 15), 0), (new GridRows(12, 26), 0) };
        Assert.Equal(new GridRows(12, 26), GridRows.Choose(samples, 30, 0, false));
    }

    [Theory]
    [InlineData(57.62, 63.62, 47.62, 44, true)]
    [InlineData(57.62, 63.62, 47.62, 70, false)]
    [InlineData(57.62, 62.62, 47.62, 44, false)]
    [InlineData(56.62, 62.62, 47.62, 44, false)]
    public void OnlyRecognizeOriginalPairBeyondGridEnds(double steps, double total, double end, double limit, bool expected) =>
        Assert.Equal(expected, new GridRows(steps, total).Legacy(end, limit));
}
