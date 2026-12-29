using TrueBIM.App.Modules.Iszh;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PipeClashTests
{
    [Fact]
    public void OnlySymmetricLocalPairsAreDuplicates()
    {
        Assert.Equal(new ClashPairId(12, -1, 21), new ClashPairId(21, -1, 12).Canonical);
        var linked = new ClashPairId(21, 33, 12);
        Assert.Equal(linked, linked.Canonical);
        Assert.NotEqual(linked, new ClashPairId(21, 34, 12).Canonical);
        Assert.NotEqual(linked, new ClashPairId(12, 33, 21).Canonical);
        Assert.NotEqual(linked, new ClashPairId(21, -1, 12).Canonical);
    }

    [Theory]
    [InlineData(-1, "Текущая модель", true, true)]
    [InlineData(9, "Объект_АР_1", true, true)]
    [InlineData(9, "Блок-КР2.rvt", true, true)]
    [InlineData(9, "AR_К1", true, true)]
    [InlineData(9, "Корпус_kr_А", true, true)]
    [InlineData(9, "Объект_АР_1", false, false)]
    [InlineData(9, "ПАРКИНГ_ВК", true, false)]
    [InlineData(9, "Кровля", true, false)]
    public void SuggestsOnlyLoadedConstructionSources(long id, string name, bool loaded, bool expected) =>
        Assert.Equal(expected, new PipeClashSource(id, name, loaded).Suggested);

    [Fact]
    public void FilterDistinguishesTwoWallsOfOnePipeAndSearchesEitherId()
    {
        var a = new PipeClashRow(new ClashPairId(3000000001, 8, 41), "Башня · АР · 8", "Стены", "Кирпич", 1, 2, 3);
        var b = a with { Key = a.Key with { Other = 42 } };
        Assert.True(a.Matches(" 3000000001 "));
        Assert.True(b.Matches("3000000001"));
        Assert.True(a.Matches("41"));
        Assert.False(b.Matches("41"));
        Assert.True(b.Matches("ар"));
        Assert.True(b.Matches("СТЕНЫ"));
        Assert.True(b.Matches("кирп"));
        Assert.True(a.Matches(""));
    }

    [Fact]
    public void MissingSourceMustNotReportACleanCheck()
    {
        var result = new PipeClashResult();
        Assert.Equal("Пересечений — 0", result.Summary);
        result.Warnings.Add("Связь недоступна");
        Assert.Contains("неполная", result.Summary);
    }
}
