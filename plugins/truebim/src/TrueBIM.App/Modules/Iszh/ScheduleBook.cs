using System.IO;
using System.IO.Compression;
using System.Xml.Linq;

namespace TrueBIM.App.Modules.Iszh;

public static class ScheduleBook
{
    // Inline strings preserve leading zeros, unit suffixes and literal text beginning with '='.
    public static void Write(Stream stream, IReadOnlyList<string[]> rows, Action<string> report)
        => Write(stream, new ScheduleGrid(rows, []), report);

    internal static void Write(Stream stream, ScheduleGrid grid, Action<string> report)
    {
        var rows = grid.Rows;
        if (rows.Count == 0 || !rows.Any(r => r.Any(s => !string.IsNullOrEmpty(s))))
            throw new InvalidDataException("В спецификации нет отображаемых значений.");
        int columns = rows.Max(r => r.Length);
        if (rows.Count > 1048576 || columns > 16384) throw new InvalidDataException("Таблица превышает размер листа Excel.");
        XNamespace s = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace ct = "http://schemas.openxmlformats.org/package/2006/content-types";
        XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        const string mime = "application/vnd.openxmlformats-officedocument.spreadsheetml.";
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, true);
        void Put(string name, XElement root)
        {
            using var entry = zip.CreateEntry(name).Open();
            root.Save(entry, SaveOptions.DisableFormatting);
        }
        XElement Relation(string type, string target) => new(rel + "Relationships",
            new XElement(rel + "Relationship", new XAttribute("Id", "rId1"), new XAttribute("Type", r.NamespaceName + "/" + type),
                new XAttribute("Target", target)));
        XElement Override(string path, string type) => new(ct + "Override",
            new XAttribute("PartName", "/" + path), new XAttribute("ContentType", mime + type + "+xml"));
        Put("[Content_Types].xml", new XElement(ct + "Types",
            new XElement(ct + "Default", new XAttribute("Extension", "rels"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            Override("xl/styles.xml", "styles"), Override("xl/workbook.xml", "sheet.main"), Override("xl/worksheets/sheet1.xml", "worksheet")));
        Put("_rels/.rels", Relation("officeDocument", "xl/workbook.xml"));
        var links = Relation("worksheet", "worksheets/sheet1.xml");
        links.Add(new XElement(rel + "Relationship", new XAttribute("Id", "rId2"),
            new XAttribute("Type", r.NamespaceName + "/styles"), new XAttribute("Target", "styles.xml")));
        Put("xl/_rels/workbook.xml.rels", links);
        Put("xl/styles.xml", XElement.Parse("""
            <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <fonts count="1"><font><sz val="11"/><name val="Calibri"/></font></fonts>
              <fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills>
              <borders count="1"><border/></borders>
              <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
              <cellXfs count="3">
                <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
                <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1">
                  <alignment wrapText="1" vertical="center"/>
                </xf>
                <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1">
                  <alignment wrapText="1" vertical="center" horizontal="center"/>
                </xf>
              </cellXfs>
              <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
            </styleSheet>
            """));
        Put("xl/workbook.xml", new XElement(s + "workbook", new XAttribute(XNamespace.Xmlns + "r", r.NamespaceName),
            new XElement(s + "sheets", new XElement(s + "sheet", new XAttribute("name", "Спецификация"),
                new XAttribute("sheetId", 1), new XAttribute(r + "id", "rId1")))));
        var widths = Enumerable.Repeat(12, columns).ToArray();
        var spans = grid.Spans.ToDictionary(x => (x.Top, x.Left));
        var merged = new XElement(s + "mergeCells", new XAttribute("count", spans.Count));
        foreach (var span in grid.Spans)
            merged.Add(new XElement(s + "mergeCell", new XAttribute("ref",
                $"{Address(span.Top, span.Left)}:{Address(span.Bottom, span.Right)}")));
        var content = new XElement(s + "sheetData");
        for (int i = 0; i < rows.Count; i++)
        {
            report($"Запись Excel · {i + 1} из {rows.Count}");
            var row = new XElement(s + "row", new XAttribute("r", i + 1));
            int height = 1;
            for (int j = 0; j < rows[i].Length; j++)
            {
                if (rows[i][j] is not { } text) continue;
                if (text.Length > 32767) throw new InvalidDataException($"Строка {i + 1} содержит слишком длинную ячейку.");
                int count = spans.TryGetValue((i, j), out var span) ? span.Right - j + 1 : 1;
                var lines = text.Split('\n');
                int width = Math.Min(65, (lines.Max(line => line.Length) + 3 + count - 1) / count);
                height = Math.Max(height, lines.Sum(line => 1 + Math.Max(0, line.Length - 1) / (60 * count)));
                for (int k = j; k < j + count; k++) widths[k] = Math.Max(widths[k], width);
                row.Add(new XElement(s + "c", new XAttribute("r", Address(i, j)), new XAttribute("t", "inlineStr"),
                    new XAttribute("s", count > 1 ? 2 : 1),
                    new XElement(s + "is", new XElement(s + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text))));
            }
            if (height > 1)
            {
                row.SetAttributeValue("ht", Math.Min(409, 16 * height));
                row.SetAttributeValue("customHeight", 1);
            }
            content.Add(row);
        }
        Put("xl/worksheets/sheet1.xml", new XElement(s + "worksheet",
            new XElement(s + "cols", widths.Select((w, j) => new XElement(s + "col", new XAttribute("min", j + 1),
                new XAttribute("max", j + 1), new XAttribute("width", w), new XAttribute("customWidth", 1)))), content,
            spans.Count == 0 ? null : merged));
    }

    private static string Address(int row, int column)
    {
        string letters = "";
        for (int n = column + 1; n > 0; n = (n - 1) / 26)
            letters = (char)('A' + (n - 1) % 26) + letters;
        return letters + (row + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
