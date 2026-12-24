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

    [Theory]
    [InlineData(0, 300, 150, 200, false)]
    [InlineData(0, 150, 300, 300, false)]
    [InlineData(0, 150, 300, 301, true)]
    [InlineData(199, 0, 0, 200, true)]
    [InlineData(200, 0, 0, 200, false)]
    [InlineData(100, 0, 0, 0, false)]
    public void DuctMinimumUsesDiameterOrLongerSide(double diameter, double width, double height, double minimum, bool skip) =>
        Assert.Equal(skip, OpeningRules.SkipDuct(diameter, width, height, minimum));

    [Fact]
    public void NominalPipeFilterIgnoresInsulationAndCanBeDisabled()
    {
        Assert.True(OpeningRules.SkipPipe(105, 106));
        Assert.False(OpeningRules.SkipPipe(105, 105));
        Assert.False(OpeningRules.SkipPipe(15, 0));
    }

    [Theory]
    [InlineData(105, 10, 0, 125)]
    [InlineData(105, 10, 25, 125)]
    [InlineData(105, 10, 50, 150)]
    [InlineData(105.5, 0.5, 2.5, 107.5)]
    [InlineData(125.0000001, 0, 25, 125)]
    [InlineData(155, 10, 25, 175)]
    public void RoundsFinalSizeUpOnlyWhenRequested(double span, double gap, double step, double expected) =>
        Assert.Equal(expected, OpeningRules.Size(span, gap, step), 6);

    [Fact]
    public void RejectsInvalidRoundingStep()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => OpeningRules.Size(105, 10, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => OpeningRules.Size(105, 10, double.NaN));
    }

    [Fact]
    public void SettingsRoundTripKeepsSkippedSlotsAndSeparateLinkSelections()
    {
        var settings = new OpeningSettings();
        Assert.Equal("20", settings.MinimumPipe);
        Assert.Equal("0", settings.MinimumDuct);
        Assert.Equal("10", settings.Step);
        Assert.False(settings.IncludeInsulation);
        settings.Link = "second";
        settings.Scope = "floor";
        settings.IncludeInsulation = true;
        settings.Step = "12,5";
        settings.Links.Add("first", new LinkSettings("ОВ", "трубы", new long[] { -1, -2 }));
        settings.Links.Add("second", new LinkSettings("ВК", "", Array.Empty<long>()));
        settings.Families.Add(Slot.FloorRound, new FamilyChoice("round.rfa", File: "round.rfa"));
        settings.Families.Add(Slot.WallRect, new FamilyChoice("Не создавать"));
        settings.Families.Add(Slot.WallRound, new FamilyChoice("Тип", "type-id"));

        var json = System.Text.Json.JsonSerializer.Serialize(settings);
        var saved = System.Text.Json.JsonSerializer.Deserialize<OpeningSettings>(json)!;
        Assert.Equal(settings.Scope, saved.Scope);
        Assert.True(saved.IncludeInsulation);
        Assert.Equal(settings.Step, saved.Step);
        Assert.Equal(settings.Families, saved.Families);
        Assert.Empty(saved.Links[saved.Link!].Categories);
        Assert.Equal("трубы", saved.Links["first"].Search);
        Assert.Equal(new long[] { -1, -2 }, saved.Links["first"].Categories);
        Assert.NotEqual(OpeningSettings.StoragePath("A"), OpeningSettings.StoragePath("B"));
    }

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
