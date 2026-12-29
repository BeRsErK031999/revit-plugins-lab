using Xunit;

namespace TrueBIM.App.Tests;

public sealed class SectionSelectionTests
{
    [Theory]
    [InlineData(null, "BIM,АР,КР,ИСЖ,ЭОМ")]
    [InlineData("BIM", "BIM")]
    [InlineData("ИОС,ТГВ,ИСЖ,ИОС", "BIM,ИСЖ")]
    [InlineData("BIM,ЭОМ,АР", "BIM,АР,ЭОМ")]
    public void ReadsInstallerFormatAndKeepsBimOnlyDistinctFromFirstRun(string? raw, string expected)
    {
        Assert.Equal(expected, SectionSelection.Parse(raw).Serialize());
    }

    [Fact]
    public void AllCombinationsKeepCommonToolsAndOnlyRegisterSelectedDisciplines()
    {
        string[] names = ["АР", "КР", "ИСЖ", "ЭОМ"];
        Assert.Equal(names, SectionSelection.Names);
        for (int mask = 0; mask < 16; mask++)
        {
            var enabled = names.Where((_, i) => (mask & (1 << i)) != 0).ToArray();
            var selection = SectionSelection.Parse(new SectionSelection(enabled).Serialize());
            var panels = RibbonGroups.Filter(TrueBimRibbon.Panels, typeof(RibbonGroups).Assembly.GetManifestResourceNames(),
                null, selection).ToArray();
            var buttons = panels.SelectMany(p => p.Buttons).ToArray();
            var disciplines = RibbonSections.Shortcuts(panels).Select(p => p.Name)
                .Concat(panels.Where(p => p.Name == "ИСЖ").Select(p => p.Name));
            Assert.Equal(enabled.OrderBy(s => s), disciplines.OrderBy(s => s));
            Assert.Equal(new[] { "Быстрый доступ", "Виды", "Инструменты" },
                panels.Where(p => RibbonSections.IsBimPanel(p.Name)).Select(p => p.Name));
            Assert.Contains(buttons, b => b.Name == "TrueBIM_CheckForUpdates");
            Assert.Contains(buttons, b => b.Name == "TrueBIM_ModelMenu");
            Assert.Contains(buttons, b => b.Name == "TrueBIM_DocumentsMenu");
            Assert.Contains(buttons, b => b.Name == "TrueBIM_ParametersMenu");
            Assert.Equal(enabled.Contains("ИСЖ"), buttons.Any(b => b.Name == "TrueBIM_SystemDesignation"));
            Assert.Equal(enabled.Contains("ИСЖ"), buttons.Any(b => b.Name == "TrueBIM_EngineeringParameters"));
            Assert.All(panels, panel => Assert.NotEmpty(panel.Buttons));
            var items = buttons.SingleOrDefault(b => b.Name == "TrueBIM_DisciplinesMenu")?.Items ?? [];
            if (items.Count > 0) Assert.False(items[0].BeginsGroup);
            Assert.Equal(enabled.Contains("КР"), items.Any(i => i.Name == "TrueBIM_CollapseScheduleColumns"));
            Assert.Equal(enabled.Contains("АР"), items.Any(i => i.Name == "TrueBIM_Acoustics"));
            Assert.Equal(enabled.Contains("ЭОМ"), items.Any(i => i.Name == "TrueBIM_ElectricalSchematic"));
        }
    }

    [Fact]
    public void StructuralMenuIsExcludedBeforeItsAssemblyCanBeLoaded()
    {
        TrueBimRibbonButtonDefinition menu = new("Команды разделов", "TrueBIM_StructuresMenu", "КР", "", default, "",
            PulldownItems: [new("TrueBIM_KrSlab", "Сетки", "TrueBIM.Structures.Revit.SlabCommand", default, "")]);
        TrueBimRibbonPanelDefinition[] panels = [new("Команды разделов", [menu])];
        Assert.Empty(RibbonGroups.Filter(panels, [], null, SectionSelection.Parse("BIM,АР")));
        Assert.Single(RibbonGroups.Filter(panels, [], null, SectionSelection.Parse("BIM,КР")));
    }

    [Fact]
    public void FiltersOnlyTaggedNotesAndMapsOldEngineeringNotes()
    {
        var selection = SectionSelection.Parse("BIM,ИСЖ");
        Assert.True(selection.IncludesNote("ИОС • Заполнение параметров"));
        Assert.True(selection.IncludesNote("ИСЖ · Выпуск"));
        Assert.True(selection.IncludesNote("Общие инструменты и КР"));
        Assert.False(selection.IncludesNote("«АР · Оформление планов»"));
        Assert.False(selection.IncludesNote("КР · Армирование"));
    }
}
