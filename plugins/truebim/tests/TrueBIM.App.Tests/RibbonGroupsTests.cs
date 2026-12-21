using Xunit;

namespace TrueBIM.App.Tests;

public sealed class RibbonGroupsTests
{
    private static readonly string[] Resources = [
        "TrueBIM.Groups.common.RegularCommand", "TrueBIM.Groups.experimental.ChangeCommand",
        "TrueBIM.Groups.project.LocalCommand", "TrueBIM.TabLogo.png"
    ];

    [Theory]
    [InlineData(null, "OldCommand,RegularCommand")]
    [InlineData("", "OldCommand")]
    [InlineData("experimental,", "OldCommand,ChangeCommand")]
    [InlineData("common,project,", "OldCommand,RegularCommand,LocalCommand")]
    [InlineData("common,experimental,project,", "OldCommand,RegularCommand,ChangeCommand,LocalCommand")]
    public void FiltersQuickAccessAndMenusWithTheSameRule(string? setting, string expected)
    {
        string[] names = ["OldCommand", "RegularCommand", "ChangeCommand", "LocalCommand"];
        var buttons = names.Select(n => new TrueBimRibbonButtonDefinition("P", n, n, "App." + n, default, n)).ToList();
        var menu = buttons.Select(b => new TrueBimRibbonPulldownItemDefinition(
            b.Name, b.Text, b.CommandClassName, default, b.Tooltip, BeginsGroup: b.Name == "ChangeCommand")).ToArray();
        buttons.Add(new("P", "Menu", "Menu", "", default, "", PulldownItems: menu));
        var panel = Assert.Single(RibbonGroups.Filter([new("P", buttons)], Resources, setting));
        Assert.Equal(expected, string.Join(",", panel.Buttons.Where(b => !b.IsPulldown).Select(b => b.Name)));
        var items = panel.Buttons.Last().Items;
        Assert.Equal(expected, string.Join(",", items.Select(i => i.Name)));
        if (setting == "common,project,") Assert.True(items.Last().BeginsGroup);
    }

    [Fact]
    public void NoEmptyMenuOrPanel()
    {
        TrueBimRibbonButtonDefinition menu = new("P", "Menu", "Menu", "", default, "",
            PulldownItems: [new("Local", "Local", "App.LocalCommand", default, "")]);
        Assert.Empty(RibbonGroups.Filter([new("P", [menu])], Resources, null));
    }
}
