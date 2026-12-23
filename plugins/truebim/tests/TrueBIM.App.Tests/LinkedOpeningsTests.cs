using TrueBIM.App.Modules.LinkedOpenings;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class LinkedOpeningsTests
{
    [Theory]
    [InlineData(105, 10, 130)]
    [InlineData(110, 0, 110)]
    [InlineData(110.00000001, 0, 110)]
    [InlineData(110.01, 0, 120)]
    [InlineData(315, 2.5, 320)]
    [InlineData(2000, 10, 2020)]
    public void GapIsAppliedOnEachSideBeforeRounding(double dimension, double gap, double expected) =>
        Assert.Equal(expected, OpeningRules.Size(dimension, gap));

    [Theory]
    [InlineData(15, true)]
    [InlineData(19.99, true)]
    [InlineData(20, false)]
    [InlineData(105, false)]
    public void PipeCutoffIsStrict(double nominal, bool expected) =>
        Assert.Equal(expected, OpeningRules.SkipPipe(nominal));

    [Theory]
    [InlineData("0", 0)]
    [InlineData(" 12,5 ", 12.5)]
    [InlineData("12.5", 12.5)]
    public void AcceptsMillimetres(string input, double expected)
    {
        Assert.True(OpeningRules.TryGap(input, out var actual));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-0.1")]
    [InlineData("NaN")]
    [InlineData("2,0.3")]
    public void RejectsBadInput(string input) => Assert.False(OpeningRules.TryGap(input, out _));

    [Fact]
    public void PerpendicularCutEnclosesBothSidesOfAngledPipe()
    {
        Assert.Equal(105, OpeningRules.RoundSpan(105, 200, 1));
        var width = OpeningRules.RoundSpan(105, 200, Math.Sqrt(0.5));
        Assert.Equal(105 * Math.Sqrt(2) + 200, width, 6);
        Assert.Equal(370, OpeningRules.Size(width, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => OpeningRules.RoundSpan(105, 200, 0));
    }

    [Fact]
    public void OneCommonMenuItemIsAvailableInArchitectureOnly()
    {
        const string id = "TrueBIM_LinkedOpenings";
        var assembly = typeof(TrueBimRibbon).Assembly;
        var panels = RibbonGroups.Filter(TrueBimRibbon.Panels, assembly.GetManifestResourceNames(), "common").ToArray();
        var menu = Assert.Single(panels.SelectMany(panel => panel.Buttons).SelectMany(b => b.Items), item => item.Name == id);
        var buttons = RibbonSections.Shortcuts(panels).SelectMany(p => p.Buttons)
            .Where(b => b.CommandClassName == menu.CommandClassName).ToList();
        Assert.Equal(TrueBimRibbon.ArPanelName, Assert.Single(buttons).PanelName);
        Assert.Equal("АР · Отверстия по связи ИОС", menu.Text);
        var disabled = RibbonGroups.Filter(TrueBimRibbon.Panels, assembly.GetManifestResourceNames(), "project,");
        Assert.DoesNotContain(RibbonSections.Shortcuts(disabled).SelectMany(p => p.Buttons),
            b => b.CommandClassName == menu.CommandClassName);
    }
}
