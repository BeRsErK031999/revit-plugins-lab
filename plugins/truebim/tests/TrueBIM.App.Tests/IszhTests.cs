using System.IO.Compression;
using System.Xml.Linq;
using TrueBIM.App.Modules.Iszh;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class IszhTests
{
    private static TrueBimRibbonPanelDefinition[] Filter(string? choice) =>
        RibbonGroups.Filter(TrueBimRibbon.Panels, typeof(RibbonGroups).Assembly.GetManifestResourceNames(), choice).ToArray();

    [Fact]
    public void SelectingIszhShowsPipePlanAndNoOtherSection()
    {
        var panels = Filter(null);
        var section = Assert.Single(panels, p => p.Name == "ИСЖ");
        Assert.Equal(new[] { "Дубликатор листов", "Нумератор листов", "Экспорт листов",
            "Размеры на плане", "Оформление труб", "Обрезка вида", "Просмотр коллизий", "Раскраска элементов", "Экспорт в Excel",
            "Обозначение системы", "Заполнение параметров" },
            section.Buttons.Select(b => b.Text));
        Assert.Equal(11, section.Buttons.Select(b => b.CommandClassName).Distinct().Count());
        Assert.Equal("TrueBIM.App.Commands.IszhPipePlanCommand",
            Assert.Single(section.Buttons, b => b.Name == "TrueBIM_IszhPipePlan").CommandClassName);
        Assert.Equal("TrueBIM_IszhPipeDimensions", Assert.Single(section.Buttons, b => b.Text.Contains("размеры", StringComparison.OrdinalIgnoreCase)).Name);
        var shortcuts = RibbonSections.Shortcuts(panels).ToList();
        Assert.Equal(new[] { "АР", "КР", "ЭОМ" }, shortcuts.Select(p => p.Name));
        var all = shortcuts.Append(section).ToList();
        foreach (var active in all)
        {
            Assert.Same(active, Assert.Single(all, p => RibbonSections.Show(p.Name, active.Name)));
            Assert.NotEmpty(active.Buttons);
        }
        Assert.Same(section, Assert.Single(all, p => RibbonSections.Show(p.Name, RibbonSections.All)));
        Assert.DoesNotContain(all, p => p.Name == "ТГВ" || p.Name == "ИОС");
        Assert.DoesNotContain(panels.SelectMany(p => p.Buttons).SelectMany(b => b.Items),
            item => item.Name.StartsWith("TrueBIM_Lagarma", StringComparison.Ordinal));
        var ids = panels.Concat(shortcuts).SelectMany(p => p.Buttons).SelectMany(b =>
            b.Items.Select(i => i.Name).Prepend(b.Name)).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void HiddenCommandsHaveNoSectionShortcut()
    {
        var panels = Filter("experimental,project,");
        Assert.Equal(new[] { "Обозначение системы", "Заполнение параметров" },
            Assert.Single(panels, p => p.Name == "ИСЖ").Buttons.Select(b => b.Text));
        var tools = panels.SelectMany(p => p.Buttons).SelectMany(b => b.Items);
        Assert.Contains(tools, i => i.Name == "TrueBIM_SheetNumbering");
        var filtered = RibbonGroups.Filter(TrueBimRibbon.Panels, ["TrueBIM.Groups.project.EngineeringParametersCommand"], "common");
        var iszh = Assert.Single(filtered, p => p.Name == "ИСЖ");
        Assert.Contains(iszh.Buttons, b => b.Name == "TrueBIM_SystemDesignation");
        Assert.DoesNotContain(iszh.Buttons, b => b.Name == "TrueBIM_EngineeringParameters");
    }

    [Fact]
    public void CreatesSeriesAndRejectsAnOccupiedMiddleNumber()
    {
        var numbers = SheetSeries.Numbers("ВК-", "001", "20", []);
        Assert.Equal(20, numbers.Length);
        Assert.Equal("ВК-001", numbers.First());
        Assert.Equal("ВК-020", numbers.Last());
        Assert.Throws<ArgumentException>(() => SheetSeries.Numbers("ВК-", "001", "20", ["вк-013"]));
        Assert.Throws<ArgumentException>(() => SheetSeries.Numbers("", "2147483647", "2", []));
        Assert.Throws<ArgumentException>(() => SheetSeries.Numbers("", "1", "0", []));
    }

    [Fact]
    public void ExportPreservesVisibleTextAndDoesNotRunFormulas()
    {
        using var buffer = new MemoryStream();
        ScheduleBook.Write(buffer, [["№", "Трубы"], ["001", "=2+3"], ["", " А & Б\n2 "]], _ => { });
        using var archive = new ZipArchive(buffer, ZipArchiveMode.Read);
        XNamespace s = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var part = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var xml = XDocument.Load(part);
        Assert.Empty(xml.Descendants(s + "f"));
        Assert.Equal(new[] { "№", "Трубы", "001", "=2+3", "", " А & Б\n2 " }, xml.Descendants(s + "t").Select(t => t.Value));
        Assert.Throws<InvalidDataException>(() => ScheduleBook.Write(buffer, [], _ => { }));
    }

    [Fact]
    public void CompositePdfKeepsFrameCoordinatesAndRejectsOverlapsAndWrongScale()
    {
        string path = Path.GetTempFileName();
        try
        {
            using var builder = new PdfDocumentBuilder();
            builder.AddPage(600, 900).DrawRectangle(new(12, 340), 510, 480, 1);
            File.WriteAllBytes(path, builder.Build());
            using var output = new MemoryStream();
            SheetFrame[] frames = [new(10, 330, 530, 845), new(0, 0, 600, 320)];
            FramePdf.Split(path, output, 600, 900, frames, _ => { });
            using var pdf = PdfDocument.Open(output.ToArray());
            Assert.Equal(2, pdf.NumberOfPages);
            Assert.Equal(520, pdf.GetPage(1).Width, 3);
            Assert.Equal(330, pdf.GetPage(1).MediaBox.Bounds.Bottom, 3);
            Assert.Equal(320, pdf.GetPage(2).Height, 3);
            Assert.Throws<InvalidDataException>(() => FramePdf.Split(path, output, 600, 900, [frames[0], frames[0]], _ => { }));
            Assert.Throws<InvalidDataException>(() => FramePdf.Split(path, output, 600, 990, frames, _ => { }));
        }
        finally { File.Delete(path); }
    }
}
