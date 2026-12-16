using System.Globalization;
using System.IO;
using System.Xml.Linq;
using System.Security.Cryptography;
using System.Text;
using TrueBIM.App.Modules.BimTools.ClashReport.Models;

namespace TrueBIM.App.Modules.BimTools.ClashReport.Services;

/// <summary>A review session on an exported Clash Detective report. Other XML dialects use local state.</summary>
public sealed class NavisworksReport
{
    private readonly string path;
    private readonly List<Entry> entries = [];

    public sealed record ElementIdProperty(string Name, bool IsQuickProperty);

    public IReadOnlyList<ElementIdProperty> ElementIdProperties { get; private set; } = [];

    private sealed record Entry(string Key, ClashItem Item, ClashStatus Status, string Comment);
    private sealed record Endpoint(long? Id, ClashElementInfo Info);

    private NavisworksReport(string path) => this.path = path;

    internal static bool IsReport(XDocument xml) => xml.Descendants().Any(e => Is(e, "clashtest"));

    public static IReadOnlyDictionary<string, string> ReadCheckFingerprints(string path)
    {
        XDocument xml = XDocument.Load(path);
        Dictionary<string, string> checks = new(StringComparer.Ordinal);
        int index = 0;
        foreach (XElement test in xml.Descendants().Where(element => Is(element, "clashtest")))
        {
            string name = Field(test, "name");
            string key = $"{index++}:{name}";
            using SHA256 sha = SHA256.Create();
            checks[key] = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(test.ToString(SaveOptions.DisableFormatting))));
        }
        return checks;
    }

    internal static ClashImportResult Open(XDocument xml, string path, ElementIdProperty? idProperty)
    {
        NavisworksReport report = new(path);
        HashSet<ElementIdProperty> properties = [];
        if (idProperty != null) properties.Add(idProperty);
        foreach (XElement result in Results(xml))
        {
            XElement? test = result.Ancestors().FirstOrDefault(e => Is(e, "clashtest"));
            XElement[] objects = result.Descendants().Where(e => Is(e, "clashobject")).Take(2).ToArray();
            Endpoint first = ReadEndpoint(objects.ElementAtOrDefault(0), idProperty, properties);
            Endpoint second = ReadEndpoint(objects.ElementAtOrDefault(1), idProperty, properties);
            XElement? point = Child(result, "clashpoint");
            point = point?.Elements().FirstOrDefault(e => Is(e, "pos3f")) ?? point;
            string units = result.AncestorsAndSelf().Select(e => (string?)e.Attribute("units"))
                .FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)) ?? "ft";
            double? feet = FeetPerUnit(units);
            string name = Field(result, "name");
            string id = Field(result, "guid", "id");
            string location = Field(result, "gridlocation");
            int separator = location.IndexOfAny([':', '·']);
            string axes = separator < 0 ? location : location.Substring(0, separator).Trim();
            string level = separator < 0 ? "" : location.Substring(separator + 1).Trim();
            ClashItem item = new(id.Length > 0 ? id : name, name, first.Id, second.Id,
                Coordinate(point, "x") * feet, Coordinate(point, "y") * feet, Coordinate(point, "z") * feet,
                ReadStatus(result), ReadComment(result), source: Path.GetFileName(path))
            {
                IsNavisworks = true,
                CheckName = Field(test, "name"),
                Distance = ParseDistance(result, units),
                GridAxes = axes,
                Level = level.Length > 0 ? level : Field(result, "level"),
                ImageReference = Field(result, "href", "image"),
                ReportElement1 = first.Info,
                ReportElement2 = second.Info,
                CommentHistory = ReadHistory(result)
            };
            report.entries.Add(new Entry(Key(result), item, item.Status, item.Comment));
        }

        report.ElementIdProperties = properties.OrderBy(property => property.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(property => property.IsQuickProperty).ToArray();
        return new ClashImportResult(report.entries.Select(entry => entry.Item).ToList(),
            [$"Проверки Navisworks загружены. Коллизий: {report.entries.Count}."], report);
    }

    public bool HasChanges => entries.Any(Changed);

    public void Save()
    {
        Entry[] changes = entries.Where(Changed).ToArray();
        if (changes.Length == 0)
        {
            return;
        }

        // All TrueBIM writers on the share hold this lock across the read/merge/replace sequence.
        using FileStream writeLock = new(path + ".truebim.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        using FileStream source = new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        XDocument xml = XDocument.Load(source, LoadOptions.PreserveWhitespace);
        var results = Results(xml).ToLookup(Key, StringComparer.Ordinal);
        foreach (Entry change in changes)
        {
            XElement[] matches = results[change.Key].Take(2).ToArray();
            if (matches.Length != 1)
            {
                throw new InvalidOperationException($"Строка «{change.Item.Name}» исчезла или неоднозначна. Откройте свежий отчёт.");
            }

            XElement result = matches[0];
            if (change.Item.Status != change.Status)
            {
                ClashStatus current = ReadStatus(result);
                if (current != change.Status && current != change.Item.Status)
                {
                    throw Conflict(change.Item, "статус");
                }

                if (current != change.Item.Status) WriteStatus(result, current, change.Item.Status);
            }

            if (change.Item.Comment != change.Comment)
            {
                string current = ReadComment(result);
                if (current != change.Comment && current != change.Item.Comment)
                {
                    throw Conflict(change.Item, "комментарий");
                }

                if (current != change.Item.Comment) WriteComment(result, change.Item.Comment);
            }
        }

        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (FileStream output = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                xml.Save(output, SaveOptions.DisableFormatting);
                output.Flush(true);
            }
            File.Replace(temporary, path, null);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }

        for (int i = 0; i < entries.Count; i++)
        {
            Entry entry = entries[i];
            XElement? latest = results[entry.Key].FirstOrDefault();
            if (latest == null) continue;
            entry.Item.Status = ReadStatus(latest);
            entry.Item.Comment = ReadComment(latest);
            entry.Item.CommentHistory = ReadHistory(latest);
            entries[i] = entry with { Status = entry.Item.Status, Comment = entry.Item.Comment };
        }
    }

    private static bool Changed(Entry entry) => entry.Status != entry.Item.Status || entry.Comment != entry.Item.Comment;

    private static InvalidOperationException Conflict(ClashItem item, string field) =>
        new($"Другой специалист изменил {field} коллизии «{item.Name}». Файл сохранён им. Скопируйте свои правки и откройте отчёт заново.");

    private static IEnumerable<XElement> Results(XDocument xml) =>
        xml.Descendants().Where(e => Is(e, "clashresult") && e.Ancestors().Any(a => Is(a, "clashtest")));

    private static string Key(XElement result)
    {
        string id = Field(result, "guid", "id");
        if (id.Length > 0) return "ID:" + id;
        return string.Concat(result.AncestorsAndSelf()
            .Where(e => Is(e, "clashtest") || Is(e, "clashgroup") || Is(e, "clashresult"))
            .Select(e => Field(e, "name")).Select(s => $"{s.Length}:{s}"));
    }

    private static Endpoint ReadEndpoint(
        XElement? element, ElementIdProperty? idProperty, HashSet<ElementIdProperty> properties)
    {
        if (element == null) return new Endpoint(null, new ClashElementInfo("", "", ""));
        List<string> path = element.Descendants().Where(e => Is(e, "node"))
            .Select(e => e.Value.Trim()).Where(v => v.Length > 0).ToList();
        string source = path.LastOrDefault(v => v.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase)
            || v.EndsWith(".nwc", StringComparison.OrdinalIgnoreCase)
            || v.EndsWith(".ifc", StringComparison.OrdinalIgnoreCase)
            || v.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)) ?? "";
        string name = "", type = "";
        long? id = null;
        foreach (XElement property in element.Descendants().Where(e => Is(e, "objectattribute") || Is(e, "smarttag")))
        {
            string propertyName = Field(property, "name", "displayname");
            string key = propertyName.ToLowerInvariant();
            string value = Field(property, "value", "displayvalue");
            bool isQuickProperty = Is(property, "smarttag");
            if (propertyName.Length > 0 && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long number) && number > 0)
            {
                bool standardId = !isQuickProperty && IsStandardId(key);
                if (!standardId) properties.Add(new ElementIdProperty(propertyName, isQuickProperty));
                if (idProperty != null)
                {
                    if (idProperty.IsQuickProperty == isQuickProperty
                        && string.Equals(idProperty.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                        id = number;
                }
                else if (standardId)
                {
                    id = number;
                }
            }
            if (key == "элемент имя" || key == "объект имя" || key == "item name" || key == "имя объекта" || key == "имя элемента" || key == "name") name = value;
            if (key == "элемент тип" || key == "объект тип" || key == "item type" || key == "тип объекта" || key == "тип элемента" || key == "type") type = value;
            if (source.Length == 0 && (key.EndsWith("source file", StringComparison.Ordinal) || key.EndsWith("исходный файл", StringComparison.Ordinal))) source = value;
        }
        if (name.Length == 0 && path.LastOrDefault() != source) name = path.LastOrDefault() ?? "";
        return new Endpoint(id, new ClashElementInfo(name, type, source));
    }

    private static bool IsStandardId(string key) =>
        key == "id" || key.Contains("element id") || key.Contains("elementid")
        || key.Contains("id объекта") || key.Contains("идентификатор объекта")
        || key.Contains("id элемента") || key.Contains("код элемента") || key.Contains("идентификатор элемента");

    private static double? FeetPerUnit(string units) => units.Trim().ToLowerInvariant() switch
    {
        "m" or "meter" or "meters" or "metres" => 1 / 0.3048,
        "mm" or "millimeters" => 1 / 304.8,
        "cm" or "centimeters" => 1 / 30.48,
        "ft" or "feet" or "foot" => 1,
        "in" or "inches" => 1 / 12d,
        "yd" or "yards" => 3,
        _ => null
    };

    private static double? ParseDistance(XElement result, string units)
    {
        string value = Field(result, "distance").Replace(',', '.');
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double distance)
            || double.IsNaN(distance) || double.IsInfinity(distance))
            return null;
        double? feetPerUnit = FeetPerUnit(units);
        return feetPerUnit.HasValue ? -distance * feetPerUnit.Value * 304.8 : null;
    }

    private static double? Coordinate(XElement? point, string axis) =>
        double.TryParse(Field(point, axis).Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
        && !double.IsNaN(v) && !double.IsInfinity(v) ? v : null;

    private static ClashStatus ReadStatus(XElement result)
    {
        ClashStatus status = ClashStatuses.Parse(Field(result, "status", "resultstatus"));
        return status == ClashStatus.Approved && Field(result, "resultstatus") == ClashStatuses.RussianName(ClashStatus.Ignored)
            ? ClashStatus.Ignored : status;
    }

    private static void WriteStatus(XElement result, ClashStatus previous, ClashStatus next)
    {
        // Navisworks has five machine-readable states. An accepted false positive is an approved result.
        string Bucket(ClashStatus state) => ClashStatuses.ToDisplayName(state == ClashStatus.Ignored ? ClashStatus.Approved : state).ToLowerInvariant();
        string from = Bucket(previous), to = Bucket(next);
        result.SetAttributeValue("status", to);
        XElement? display = Child(result, "resultstatus");
        if (display == null)
        {
            display = new XElement(result.Name.Namespace + "resultstatus");
            XElement? anchor = result.Elements().LastOrDefault(e => Is(e, "parentgroup") || Is(e, "description"));
            if (anchor == null) result.AddFirst(display);
            else anchor.AddAfterSelf(display);
        }
        display.Value = ClashStatuses.RussianName(next);
        XElement? test = result.Ancestors().FirstOrDefault(e => Is(e, "clashtest"));
        XElement? summary = test == null ? null : Child(test, "summary");
        if (from != to && summary != null && int.TryParse((string?)summary.Attribute(from), out int before) && before > 0
            && int.TryParse((string?)summary.Attribute(to), out int after))
        {
            summary.SetAttributeValue(from, before - 1);
            summary.SetAttributeValue(to, after + 1);
        }
    }

    private static string ReadComment(XElement result)
    {
        XElement? last = Child(result, "comments")?.Elements().LastOrDefault(e => Is(e, "comment"));
        return last == null ? Field(result, "comment", "comments") : Field(last, "body", "text");
    }

    private static string ReadHistory(XElement result) => string.Join(Environment.NewLine,
        (Child(result, "comments")?.Elements().Where(e => Is(e, "comment")) ?? [])
        .Select(e => string.Join(" · ", new[] { Field(e, "user"), Field(e, "body", "text") }.Where(s => s.Length > 0))));

    private static void WriteComment(XElement result, string text)
    {
        if (result.Attribute("comment") is { } attribute) { attribute.Value = text; return; }
        if (Child(result, "comment") is { HasElements: false } simple) { simple.Value = text; return; }
        XNamespace ns = result.Name.Namespace;
        XElement? comments = Child(result, "comments");
        if (comments == null)
        {
            comments = new XElement(ns + "comments");
            XElement? following = result.Elements().FirstOrDefault(e => Is(e, "clashobjects") || Is(e, "clashtasklink"));
            if (following == null) result.Add(comments);
            else following.AddBeforeSelf(comments);
        }
        if (!comments.HasElements && !string.IsNullOrWhiteSpace(comments.Value)) { comments.Value = text; return; }
        long next = comments.Elements().Select(c => long.TryParse((string?)c.Attribute("id"), out long n) ? n : 0).DefaultIfEmpty().Max() + 1;
        DateTime now = DateTime.Now;
        comments.Add(new XElement(ns + "comment", new XAttribute("id", next),
            new XElement(ns + "user", Environment.UserName), new XElement(ns + "body", text),
            new XElement(ns + "createddate", new XElement(ns + "date", new XAttribute("year", now.Year),
                new XAttribute("month", now.Month), new XAttribute("day", now.Day), new XAttribute("hour", now.Hour),
                new XAttribute("minute", now.Minute), new XAttribute("second", now.Second)))));
    }

    private static bool Is(XElement e, string name) => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase);
    private static XElement? Child(XElement e, string name) => e.Elements().FirstOrDefault(c => Is(c, name));

    private static string Field(XElement? e, params string[] names)
    {
        if (e == null) return "";
        foreach (string name in names)
        {
            string? value = (string?)e.Attribute(name) ?? Child(e, name)?.Value;
            if (!string.IsNullOrWhiteSpace(value)) return value!.Trim();
        }
        return "";
    }
}
