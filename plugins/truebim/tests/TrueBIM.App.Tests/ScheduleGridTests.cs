using System.IO.Compression;
using System.Xml.Linq;
using TrueBIM.App.Modules.Iszh;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class ScheduleGridTests
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    [Fact]
    public void HeaderSpansSplitBodyColumnsWithoutMovingTheUnits()
    {
        var header = new ScheduleSection([10, 40, 10]);
        header.AddRow([new(0, 2, 0, "Контроль")]);
        header.AddRow([new(0, 0, 1, "№"), new(1, 1, 1, "Наименование"), new(2, 2, 1, "Ед.\nизм.")]);
        var body = new ScheduleSection([10, 30, 2, 8, 10]);
        body.AddRow([new(0, 0, 0, "01"), new(1, 1, 0, "Труба"), new(2, 2, 0, "⌀"),
            new(3, 3, 0, "20"), new(4, 4, 0, "м")]);
        var xml = Sheet(ScheduleSection.Combine([header, body]));
        Assert.Equal(["A1:E1", "B2:D2"], Areas(xml));
        Assert.Equal("Ед.\nизм.", Text(xml, "E2"));
        Assert.Equal("м", Text(xml, "E3"));
        Assert.Equal("01", Text(xml, "A3"));
        Assert.Equal("32", xml.Descendants(Main + "row").ElementAt(1).Attribute("ht")!.Value);
    }

    [Fact]
    public void NestedGroupsAndVerticalMergesRespectTheSectionOffset()
    {
        var title = new ScheduleSection([25]);
        title.AddRow([new(0, 0, 0, "Таблица")]);
        var groups = new ScheduleSection([1, 1, 1]);
        groups.AddRow([new(0, 0, 1, "Поз."), new(1, 2, 0, "Изоляция")]);
        groups.AddRow([new(1, 1, 1, "Тип"), new(2, 2, 1, "Толщина")]);
        groups.AddRow([new(0, 0, 2, "001"), new(1, 1, 2, "=1+2"), new(2, 2, 2, "10 мм")]);
        var xml = Sheet(ScheduleSection.Combine([title, groups]));
        Assert.Equal(["A1:C1", "A2:A3", "B2:C2"], Areas(xml));
        Assert.Equal("Тип", Text(xml, "B3"));
        Assert.Equal("=1+2", Text(xml, "B4"));
        Assert.Empty(xml.Descendants(Main + "f"));
    }

    [Fact]
    public void CrossingColumnEdgesKeepBothSetsOfCells()
    {
        var title = new ScheduleSection([1, 2]);
        title.AddRow([new(0, 0, 0, "A"), new(1, 1, 0, "B")]);
        var body = new ScheduleSection([2, 1]);
        body.AddRow([new(0, 0, 0, "1"), new(1, 1, 0, "2")]);
        var xml = Sheet(ScheduleSection.Combine([title, body]));
        Assert.Equal(["B1:C1", "A2:B2"], Areas(xml));
        Assert.Equal("2", Text(xml, "C2"));
        Assert.Throws<InvalidDataException>(() => Sheet(ScheduleSection.Combine([])));
    }

    [Fact]
    public void AddressesContinuePastZ()
    {
        var row = Enumerable.Range(1, 28).Select(n => n.ToString()).ToArray();
        var xml = Sheet(new ScheduleGrid([row], []));
        Assert.Equal("26", Text(xml, "Z1"));
        Assert.Equal("27", Text(xml, "AA1"));
        Assert.Equal("28", Text(xml, "AB1"));
    }

    private static string[] Areas(XDocument doc) => doc.Descendants(Main + "mergeCell")
        .Select(cell => cell.Attribute("ref")!.Value).ToArray();

    private static string Text(XDocument doc, string address) => doc.Descendants(Main + "c")
        .Single(cell => cell.Attribute("r")!.Value == address).Value;

    private static XDocument Sheet(ScheduleGrid grid)
    {
        using var buffer = new MemoryStream();
        ScheduleBook.Write(buffer, grid, _ => { });
        using var zip = new ZipArchive(buffer, ZipArchiveMode.Read);
        using var part = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        return XDocument.Load(part);
    }
}
