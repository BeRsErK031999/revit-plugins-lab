using TrueBIM.App.Modules.CurtainWallElevations;
using Xunit;

namespace TrueBIM.App.Tests.Modules.CurtainWallElevations;

public sealed class CurtainNamingTests
{
    [Fact]
    public void SameMark_UsesShortNameAndUniqueSuffix()
    {
        Assert.Equal("В1-1", CurtainNaming.Build("В1-1", 1));
        Assert.Equal("В1-1", CurtainNaming.Build("В1-1", 2));
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "В1-1" };
        Assert.Equal("В1-1 (2)", CurtainNaming.Unique(CurtainNaming.Build("В1-1", 2), names));
    }

    [Fact]
    public void BlankMarkAndForbiddenCharactersAreHandled()
    {
        Assert.Contains("Без марки", CurtainNaming.Build(" ", 42));
        Assert.DoesNotContain("/", CurtainNaming.Build("В/1", 42));
    }

    [Fact]
    public void ExistingNameIsNeverOverwritten()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "В1", "В1 (2)" };
        Assert.Equal("в1 (3)", CurtainNaming.Unique("в1", names));
    }

    [Fact]
    public void LevelAndSearchUseInstanceAndNotMarkAsIdentity()
    {
        var a = new CurtainRow(1, "a", "В1", 10, "Этаж", "Тип", 100, 100, "", true, true);
        var b = new CurtainRow(2, "b", "В1", 11, "Этаж", "Тип", 100, 100, "", true, true);
        Assert.True(CurtainNaming.Matches(a, 10, "в1", true));
        Assert.False(CurtainNaming.Matches(b, 10, "в1", true));
        Assert.True(b.Selected);
    }

    [Fact]
    public void TypeFilterUsesTypeIdentityAndMarkFilterIsOptional()
    {
        var a = new CurtainRow(1, "a", "В1", 10, "Этаж", "Тип", 100, 100, "", true, true, 21);
        var b = new CurtainRow(2, "b", "", 10, "Этаж", "Тип", 100, 100, "", true, false, 22);
        Assert.True(CurtainNaming.Matches(a, null, "", false, 21, true));
        Assert.False(CurtainNaming.Matches(b, null, "", false, 21));
        Assert.False(CurtainNaming.Matches(b, null, "", false, null, true));
        Assert.True(CurtainNaming.Matches(b, null, "", false));
    }

    [Fact]
    public void ExistingViewIsExcludedByOnlyNewFilter()
    {
        var row = new CurtainRow(1, "a", "В1", 10, "Этаж", "Тип", 100, 100, "", true, false, 21, true);
        Assert.False(CurtainNaming.Matches(row, null, "", true));
        Assert.True(CurtainNaming.Matches(row, null, "", false));
    }

    [Fact]
    public void OpeningGapsAreIndependentAndReserveScalesWithView()
    {
        var o = new CurtainFormatOptions(true, 65, 80, 75, 150);
        Assert.Equal(65d, o.Left); Assert.Equal(80d, o.Right); Assert.Equal(75d, o.Top); Assert.Equal(150d, o.Bottom);
        Assert.Equal(1550d, o.RequiredMarginMm(50));
        Assert.Equal(1400d, new CurtainFormatOptions(false, 65, 80, 75, 150).RequiredMarginMm(50));
        Assert.False(CurtainFormatOptions.ValidGap(double.NaN)); Assert.False(CurtainFormatOptions.ValidGap(-1));
    }

    [Fact]
    public void TextOffsetUsesPaperScaleAndStyleSettingsRemainSelectable()
    {
        Assert.True(CurtainFormatOptions.NeedsTextOffset(65, 50));
        Assert.False(CurtainFormatOptions.NeedsTextOffset(400, 50));
        var o = new CurtainFormatOptions(true, 65, 65, 75, 150, 12, 13);
        Assert.Equal(12L, o.DimensionTypeId);
        Assert.Equal(13L, o.TextTypeId);
        Assert.Equal(1550d, o.RequiredMarginMm(50));
    }

    [Fact]
    public void MullionAxesExcludePerimeterProfilesAndMergeCoincidentSegments()
    {
        Assert.False(CurtainFormatOptions.IsInteriorAxis(25, 0, 50, 0, 3270, 0.5));
        Assert.False(CurtainFormatOptions.IsInteriorAxis(3245, 3220, 3270, 0, 3270, 0.5));
        Assert.True(CurtainFormatOptions.IsInteriorAxis(1000, 975, 1025, 0, 3270, 0.5));
        Assert.Equal(new[] { 1000d, 2300d }, CurtainFormatOptions.UniqueAxes(new[] { 2300d, 1000.04, 1000d }, 0.1));
    }

    [Fact]
    public void UnsupportedRowCannotBeSelected()
    {
        var row = new CurtainRow(1, "a", "", 10, "", "", 0, 0, "Дуга", false, true);
        row.Selected = true;
        Assert.False(row.Selected);
        Assert.False(CurtainNaming.Matches(row, null, "", true));
    }
}
