using System.IO;
using System.IO.Compression;
using System.Xml.Linq;

namespace TrueBIM.App.Modules.Iszh;

public static class ScheduleBook
{
    // Inline strings preserve leading zeros, unit suffixes and literal text beginning with '='.
    public static void Write(Stream stream, IReadOnlyList<string[]> rows, Action<string> report)
    {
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
            Override("xl/workbook.xml", "sheet.main"), Override("xl/worksheets/sheet1.xml", "worksheet")));
        Put("_rels/.rels", Relation("officeDocument", "xl/workbook.xml"));
        Put("xl/_rels/workbook.xml.rels", Relation("worksheet", "worksheets/sheet1.xml"));
        Put("xl/workbook.xml", new XElement(s + "workbook", new XAttribute(XNamespace.Xmlns + "r", r.NamespaceName),
            new XElement(s + "sheets", new XElement(s + "sheet", new XAttribute("name", "Спецификация"),
                new XAttribute("sheetId", 1), new XAttribute(r + "id", "rId1")))));
        var widths = Enumerable.Repeat(12, columns).ToArray();
        var content = new XElement(s + "sheetData");
        for (int i = 0; i < rows.Count; i++)
        {
            report($"Запись Excel · {i + 1} из {rows.Count}");
            var row = new XElement(s + "row", new XAttribute("r", i + 1));
            for (int j = 0; j < rows[i].Length; j++)
            {
                string text = rows[i][j] ?? "";
                if (text.Length > 32767) throw new InvalidDataException($"Строка {i + 1} содержит слишком длинную ячейку.");
                widths[j] = Math.Max(widths[j], Math.Min(65, text.Length + 3));
                row.Add(new XElement(s + "c", new XAttribute("t", "inlineStr"),
                    new XElement(s + "is", new XElement(s + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text))));
            }
            content.Add(row);
        }
        Put("xl/worksheets/sheet1.xml", new XElement(s + "worksheet",
            new XElement(s + "cols", widths.Select((w, j) => new XElement(s + "col", new XAttribute("min", j + 1),
                new XAttribute("max", j + 1), new XAttribute("width", w), new XAttribute("customWidth", 1)))), content));
    }
}
