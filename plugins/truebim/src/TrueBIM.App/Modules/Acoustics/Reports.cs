using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using static TrueBIM.App.Modules.Acoustics.Spectrum;

namespace TrueBIM.App.Modules.Acoustics;

public static class Reports
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static void Put(ZipArchive z, string path, XElement root)
    {
        using var stream = z.CreateEntry(path).Open();
        root.Save(stream, SaveOptions.DisableFormatting);
    }
    private static XElement Link(string id, string kind, string part) => new(Rel + "Relationship",
        new XAttribute("Id", id), new XAttribute("Type", R.NamespaceName + "/" + kind), new XAttribute("Target", part));
    private static void Start(ZipArchive z, string path, string kind, bool sheet = false)
    {
        XNamespace n = "http://schemas.openxmlformats.org/package/2006/content-types";
        XElement TypeFor(string target, string xml) => new(n + "Override", new XAttribute("PartName", "/" + target),
            new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument." + xml + "+xml"));
        Put(z, "[Content_Types].xml", new XElement(n + "Types",
            new XElement(n + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(n + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            sheet ? null : new XElement(n + "Default", new XAttribute("Extension", "png"), new XAttribute("ContentType", "image/png")),
            TypeFor(path, kind), sheet ? TypeFor("xl/worksheets/sheet1.xml", "spreadsheetml.worksheet") : null,
            sheet ? TypeFor("xl/worksheets/sheet2.xml", "spreadsheetml.worksheet") : null,
            sheet ? TypeFor("xl/styles.xml", "spreadsheetml.styles") : null));
        Put(z, "_rels/.rels", new XElement(Rel + "Relationships", Link("rId1", "officeDocument", path)));
    }

    private static string Clean(string s) => new(s.Where(ch => ch == '\n' || ch == '\t' || ch >= ' ').ToArray());
    private static XElement Para(string text, int size = 21, bool bold = false, string color = "253341", bool page = false)
    {
        XAttribute Val(string s) => new(W + "val", s);
        return new XElement(W + "p",
            new XElement(W + "pPr", size >= 23 ? new XElement(W + "keepNext") : null, new XElement(W + "keepLines"), page ? new XElement(W + "pageBreakBefore") : null,
                new XElement(W + "spacing", new XAttribute(W + "before", size > 22 ? 120 : 35), new XAttribute(W + "after", 65))),
            new XElement(W + "r", new XElement(W + "rPr",
                new XElement(W + "rFonts", new XAttribute(W + "ascii", "Arial"), new XAttribute(W + "hAnsi", "Arial")),
                bold ? new XElement(W + "b") : null, new XElement(W + "color", Val(color)),
                new XElement(W + "sz", Val(size.ToString(CultureInfo.InvariantCulture)))),
                new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), Clean(text))));
    }

    private static XElement BandTable(Assessment item)
    {
        int[] widths = { 1750, 890, 890, 890, 890, 890, 890, 890, 890 };
        var table = new XElement(W + "tbl", new XElement(W + "tblPr", new XElement(W + "tblW", new XAttribute(W + "w", 8870), new XAttribute(W + "type", "dxa"))),
            new XElement(W + "tblGrid", widths.Select(n => new XElement(W + "gridCol", new XAttribute(W + "w", n)))));
        int row = 0;
        void Line(string name, IEnumerable<string> d)
        {
            var cells = new[] { name }.Concat(d).Select((v, i) => new XElement(W + "tc",
                new XElement(W + "tcPr", new XElement(W + "tcW", new XAttribute(W + "w", widths[i]), new XAttribute(W + "type", "dxa")),
                    new XElement(W + "shd", new XAttribute(W + "fill", row == 0 ? "23465A" : row % 2 == 1 ? "EAF2F5" : "F6F8F9"))),
                Para(v, 17, i == 0 || row == 0, row == 0 ? "FFFFFF" : "183643")));
            table.Add(new XElement(W + "tr", cells)); row++;
        }
        Line("Частота, Гц", Hz.Select(x => x.ToString()));
        if (item.Isolation != null) Line("R′, дБ", item.Isolation.Select(x => F(x)));
        if (item.Pressure != null) Line("Сумма, дБ", item.Pressure.Select(x => F(x)));
        if (item.Limits != null) Line("Предел, дБ", item.Limits.Select(x => F(x)));
        if (item.Limits != null && item.Pressure != null) Line("Запас, дБ", Eight(i => item.Limits[i] - item.Pressure[i]).Select(x => F(x)));
        return table;
    }

    public static void Word(Stream stream, string project, IReadOnlyList<Assessment> items, Action<string>? progress = null)
    {
        using var z = new ZipArchive(stream, ZipArchiveMode.Create, true);
        Start(z, "word/document.xml", "wordprocessingml.document.main");
        var body = new XElement(W + "body");
        var drawings = new XElement(Rel + "Relationships");
        int imageId = 0;
        void Plot(string title, double[] data, string referenceName, double[]? reference, int? critical)
        {
            string file = $"media/bands{++imageId}.png";
            string id = "rId" + imageId;
            using (var stream = z.CreateEntry("word/" + file, CompressionLevel.NoCompression).Open())
                ReportPlots.Render(stream, title, data, referenceName, reference, critical);
            drawings.Add(Link(id, "image", file));
            body.Add(ReportPlots.Image(imageId, title));
        }
        for (int i = 0; i < items.Count; i++)
        {
            var x = items[i];
            progress?.Invoke($"Документ · {i + 1} из {items.Count}");
            string color = x.Verdict == Verdict.Pass ? "176649" : x.Verdict == Verdict.Review ? "915500" : "A42834";
            body.Add(Para($"TrueBIM    /    {project}    /    {DateTime.Today:dd.MM.yyyy}    /    пара {i + 1} из {items.Count}", 18, true, "456478", i != 0),
                Para("Звукоизоляция между помещениями", 30, true), Para(x.Name + " → " + x.Receiver, 23, true),
                Para(x.Status + "   ·   " + x.Pair.Kind + "   ·   " + x.Pair.Key, 22, true, color),
                Para($"Rw {F(x.Rw)} дБ     Lnw {F(x.Ln)} дБ     LA {F(x.Total)} дБА     Wm {(x.Pair.Wm.Length == 0 && x.Wm != null ? "≤ " : "")}{F(x.Wm)} дБ", 21, true),
                BandTable(x), Para("Прочерк означает отсутствие результата. Звёздочкой отмечено превышение при неполных либо условных данных.", 17, false, "536674"));
            foreach (var m in x.Failures.Distinct()) body.Add(Para(m, 20, true, "A42834"));
            foreach (var m in x.Gaps.Distinct()) body.Add(Para("Уточнить · " + m, 20, false, "915500"));
            if (x.JournalNote.Length > 0) body.Add(Para(x.JournalNote, 18, false, "536674"));
            if (x.Margin.HasValue) body.Add(Para($"Минимальный запас по октавам {F(x.Margin)} дБ на {x.Critical} Гц. Предел LA {F(x.Limit)} дБА.", 21, true));
            if (x.Isolation != null) Plot("Итоговая изоляция R′", x.Isolation, "Прямой путь", x.DirectIsolation, null);
            if (x.Pressure != null) Plot("Сумма в точке приёма", x.Pressure, "Допустимый уровень", x.Limits, x.Critical);
            body.Add(Para("Исходные данные и расчёт", 24, true));
            foreach (var m in x.Details) body.Add(Para(m));
            body.Add(Para("Вывод и варианты защиты", 24, true));
            foreach (var m in x.Advice) body.Add(Para(m));
            body.Add(Para(x.Lines().Last(), 21, true, color));
        }
        body.Add(new XElement(W + "sectPr", new XElement(W + "pgSz", new XAttribute(W + "w", 11906), new XAttribute(W + "h", 16838)),
            new XElement(W + "pgMar", new XAttribute(W + "left", 1490), new XAttribute(W + "right", 1150), new XAttribute(W + "top", 1080), new XAttribute(W + "bottom", 1080))));
        if (drawings.HasElements) Put(z, "word/_rels/document.xml.rels", drawings);
        Put(z, "word/document.xml", new XElement(W + "document", new XAttribute(XNamespace.Xmlns + "w", W.NamespaceName), body));
    }

    private static XElement ExcelStyles()
    {
        XElement Font(string rgb, bool bold = false) => new(S + "font", bold ? new XElement(S + "b") : null,
            new XElement(S + "sz", new XAttribute("val", 11)), new XElement(S + "color", new XAttribute("rgb", rgb)),
            new XElement(S + "name", new XAttribute("val", "Calibri")));
        XElement Fill(string pattern, string? rgb = null) => new(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", pattern),
            rgb == null ? null : new XElement(S + "fgColor", new XAttribute("rgb", rgb))));
        XElement Format(int fill = 0, int format = 0, bool wrap = false) => new(S + "xf",
            new XAttribute("numFmtId", format), new XAttribute("fontId", fill == 2 ? 1 : 0), new XAttribute("fillId", fill),
            new XAttribute("borderId", 0), new XAttribute("xfId", 0), new XAttribute("applyFill", 1),
            new XAttribute("applyFont", 1), new XAttribute("applyNumberFormat", 1), new XAttribute("applyAlignment", 1),
            new XElement(S + "alignment", new XAttribute("vertical", "center"), new XAttribute("wrapText", wrap ? 1 : 0)));
        return new XElement(S + "styleSheet",
            new XElement(S + "fonts", new XAttribute("count", 2), Font("FF253341"), Font("FFFFFFFF", true)),
            new XElement(S + "fills", new XAttribute("count", 6), Fill("none"), Fill("gray125"), Fill("solid", "FF23465A"),
                Fill("solid", "FFDEF5E9"), Fill("solid", "FFFFF2C8"), Fill("solid", "FFFFE5E1")),
            new XElement(S + "borders", new XAttribute("count", 1), new XElement(S + "border")),
            new XElement(S + "cellStyleXfs", new XAttribute("count", 1), new XElement(S + "xf", new XAttribute("numFmtId", 0),
                new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0))),
            new XElement(S + "cellXfs", new XAttribute("count", 7), Format(), Format(2), Format(0, 2), Format(0, 0, true), Format(3), Format(4), Format(5)),
            new XElement(S + "cellStyles", new XAttribute("count", 1), new XElement(S + "cellStyle", new XAttribute("name", "Normal"),
                new XAttribute("xfId", 0), new XAttribute("builtinId", 0))));
    }

    public static void Excel(Stream stream, string project, IReadOnlyList<Assessment> items, Action<string>? progress = null)
    {
        using var z = new ZipArchive(stream, ZipArchiveMode.Create, true);
        Start(z, "xl/workbook.xml", "spreadsheetml.sheet.main", true);
        Put(z, "xl/workbook.xml", new XElement(S + "workbook", new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName),
            new XElement(S + "sheets", new[] { "Сводка", "Проверка" }.Select((name, i) => new XElement(S + "sheet",
                new XAttribute("name", name), new XAttribute("sheetId", i + 1), new XAttribute(R + "id", "rId" + (i + 1)))))));
        Put(z, "xl/_rels/workbook.xml.rels", new XElement(Rel + "Relationships",
            Link("rId1", "worksheet", "worksheets/sheet1.xml"), Link("rId2", "worksheet", "worksheets/sheet2.xml"), Link("rId3", "styles", "styles.xml")));
        Put(z, "xl/styles.xml", ExcelStyles());
        void Sheet(int n, int[] widths, IEnumerable<object?[]> rows)
        {
            int row = 0;
            var data = new XElement(S + "sheetData");
            foreach (var cells in rows)
            {
                ++row;
                if (row > 1048576) throw new FormatException("Слишком много строк для Excel. Разделите расчёт по источникам.");
                if (row % 100 == 0) progress?.Invoke($"Excel · лист {n}, строка {row}");
                data.Add(new XElement(S + "row", new XAttribute("r", row), row == 1 ? new XAttribute("ht", 23) : null,
                    row == 1 ? new XAttribute("customHeight", 1) : null, cells.Select((value, i) =>
                {
                    string pos = ((char)('A' + i)).ToString() + row;
                    int style = row == 1 ? 1 : n == 1 && i == 14 ? 4 + (int)items[row - 2].Verdict : value is double ? 2 : value is string ? 3 : 0;
                    var cell = new XElement(S + "c", new XAttribute("r", pos), new XAttribute("s", style));
                    if (value is double || value is int) cell.Add(new XElement(S + "v", Convert.ToString(value, CultureInfo.InvariantCulture)));
                    else if (value != null)
                    {
                        cell.Add(new XAttribute("t", "inlineStr"), new XElement(S + "is", new XElement(S + "t", Clean(value.ToString() ?? ""))));
                    }
                    return cell;
                })));
            }
            Put(z, $"xl/worksheets/sheet{n}.xml", new XElement(S + "worksheet",
                new XElement(S + "sheetViews", new XElement(S + "sheetView", new XAttribute("workbookViewId", 0),
                    new XElement(S + "pane", new XAttribute("ySplit", 1), new XAttribute("topLeftCell", "A2"), new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen")))),
                new XElement(S + "cols", widths.Select((v, i) => new XElement(S + "col", new XAttribute("min", i + 1), new XAttribute("max", i + 1), new XAttribute("width", v), new XAttribute("customWidth", 1)))), data,
                new XElement(S + "autoFilter", new XAttribute("ref", $"A1:{(char)('A' + widths.Length - 1)}{row}"))));
        }
        IEnumerable<object?[]> Rows()
        {
            yield return new object[] { "Проект", "Ключ", "Источник", "Приёмник", "Ограждение", "S, м²", "Rw, дБ", "Lnw, дБ", "Через ограждение, дБА", "LA учт., дБА", "Предел, дБА", "Мин. запас, дБ", "Частота, Гц", "Wm, дБ", "Статус", "Замечания" };
            foreach (var x in items)
            {
                progress?.Invoke("Сводка · " + x.Pair.Key);
                yield return new object?[] { project, x.Pair.Key, x.Name, x.Receiver, x.Pair.Kind, x.Pair.Area, x.Rw, x.Ln, x.AirA, x.Total, x.Limit, x.Margin, x.Critical, x.Wm, x.Status, x.Summary };
            }
        }
        Sheet(1, new[] { 25, 36, 45, 45, 20, 13, 13, 13, 27, 17, 17, 17, 16, 14, 30, 85 }, Rows());
        Sheet(2, new[] { 36, 128 }, new[] { new object[] { "Ключ", "Сведения и основания" } }.Concat(items.SelectMany(x => x.Lines().Select(l => new object[] { x.Pair.Key, l }))));
    }

    // Only the private automation instance is closed. Never attach to a running Word session.
    public static void Pdf(string input, string output)
    {
        Type cls = Type.GetTypeFromProgID("Word.Application") ?? throw new InvalidOperationException("Для PDF требуется Microsoft Word. Сохраните DOCX.");
        dynamic? word = null, docs = null, doc = null;
        try
        {
            word = Activator.CreateInstance(cls);
            word!.Visible = false; word.DisplayAlerts = 0; word.AutomationSecurity = 3;
            docs = word.Documents;
            doc = docs.Open(input, false, true, false);
            doc.ExportAsFixedFormat(output, 17);
        }
        finally
        {
            try { doc?.Close(0); }
            finally
            {
                try { word?.Quit(0); }
                finally
                {
                    foreach (object? o in new object?[] { doc, docs, word }) if (o != null && Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o);
                }
            }
        }
    }

    public static void Save(string path, string project, IReadOnlyList<Assessment> items, Action<string> progress)
    {
        if (items.Count == 0) throw new FormatException("Сначала выполните расчёт.");
        string ext = Path.GetExtension(path).ToLowerInvariant();
        string tmp = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N"));
        var result = tmp + ext;
        try
        {
            if (ext == ".xlsx") { using var f = File.Create(result); Excel(f, project, items, progress); }
            else
            {
                using (var f = File.Create(tmp + ".docx")) Word(f, project, items, progress);
                if (ext == ".pdf") { progress("Экспорт PDF через Microsoft Word"); Pdf(tmp + ".docx", result); }
            }
            if (File.Exists(path)) File.Replace(result, path, null); else File.Move(result, path);
        }
        finally
        {
            if (File.Exists(tmp + ".docx")) File.Delete(tmp + ".docx");
            if (File.Exists(result)) File.Delete(result);
        }
    }
}
