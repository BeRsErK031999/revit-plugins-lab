using TrueBIM.App.Modules.CurtainWallElevations;
using Xunit;

namespace TrueBIM.App.Tests.Modules.CurtainWallElevations;

public sealed class CurtainNamingTests
{
    [Fact]
    public void SameMark_DifferentInstances_HaveDifferentNames()
    {
        Assert.NotEqual(CurtainNaming.Build("В1-1", 1), CurtainNaming.Build("В1-1", 2));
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
    public void UnsupportedRowCannotBeSelected()
    {
        var row = new CurtainRow(1, "a", "", 10, "", "", 0, 0, "Дуга", false, true);
        row.Selected = true;
        Assert.False(row.Selected);
        Assert.False(CurtainNaming.Matches(row, null, "", true));
    }
}
