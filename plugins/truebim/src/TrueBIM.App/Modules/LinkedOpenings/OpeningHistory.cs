#if REVIT2022_OR_GREATER
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TrueBIM.App.Modules.LinkedOpenings;

// Only plain data may outlive the Revit document or be used by the modeless report.
internal sealed record OpeningRow(long? OpeningId, long? HostId, string? UniqueId, string Sources, string Description);

internal sealed record OpeningResult(DateTimeOffset Completed, string Project, string Link, string Scope,
    string Summary, double SearchSeconds, double PlacementSeconds, long[] Created, string[] Groups, string[] Notes)
{
    public string[] Details { get; init; } = Array.Empty<string>();
    public OpeningRow[]? Rows { get; init; }
    public string ClipboardIds() => string.Join("; ", Created);

    public IEnumerable<OpeningRow> NavigationRows()
    {
        if (Rows != null) return Rows;
        // Reports before row-level navigation only stored opening IDs and formatted diagnostics.
        return Created.Select(id => new OpeningRow(id, null, null, "—", "—")).Concat(LegacyFailures());
    }

    private IEnumerable<OpeningRow> LegacyFailures()
    {
        const string pattern = @"^(?:Связь|Трубы связи|Элементы связи) ID ([0-9]+(?:, [0-9]+)*), основа ID ([0-9]+) — ";
        foreach (var note in Notes)
        {
            var match = Regex.Match(note, pattern);
            if (match.Success && long.TryParse(match.Groups[2].Value, out var host) && host > 0)
                yield return new OpeningRow(null, host, null, match.Groups[1].Value, note.Substring(match.Length));
        }
    }

    public string Format()
    {
        var text = new StringBuilder()
            .AppendLine($"Отверстия по связи ИОС · {Completed:dd.MM.yyyy HH:mm:ss zzz}")
            .AppendLine($"Проект: {Project}")
            .AppendLine($"Связь: {Link}")
            .AppendLine(Scope)
            .AppendLine()
            .AppendLine(Summary)
            .AppendLine($"Поиск пересечений — {SearchSeconds:0.00} с. Создание отверстий — {PlacementSeconds:0.00} с.")
            .AppendLine()
            .AppendLine(Created.Length == 0 ? "Нет новых отверстий. Проверьте область и выбранные категории."
                : "ID отверстий: " + string.Join(", ", Created));
        if (Groups.Length != 0) text.AppendLine().AppendLine("Общие отверстия для труб").AppendLine(string.Join("\n", Groups));
        if (Details.Length != 0) text.AppendLine().AppendLine("Проходы в месте стыка и системные проёмы").AppendLine(string.Join("\n", Details));
        if (Notes.Length != 0) text.AppendLine().AppendLine("Пропуски и замечания").AppendLine(string.Join("\n", Notes));
        return text.ToString().Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
    }

    public void Export(string path) => File.WriteAllText(path, Format(), new UTF8Encoding(true));
}

internal sealed record OpeningEntry(DateTimeOffset Completed, int Count, string? FilePath, OpeningResult? Unsaved = null)
{
    public override string ToString() =>
        $"{Completed.LocalDateTime:dd.MM.yyyy HH:mm:ss}    ·    Создано отверстий: {Count}" +
        (Unsaved == null ? "" : "    ·    Не сохранено");

    public OpeningResult Read()
    {
        if (Unsaved != null) return Unsaved;
        var result = JsonSerializer.Deserialize<OpeningResult>(File.ReadAllText(FilePath!, Encoding.UTF8));
        if (result?.Created == null || result.Created.Length != Count || result.Completed != Completed ||
            result.Groups == null || result.Notes == null || result.Summary == null)
            throw new InvalidDataException("Неполный отчёт.");
        return result;
    }
}

internal sealed class OpeningHistory
{
    private const string Stamp = "yyyyMMddHHmmssfffffff";
    private readonly string directory;
    private readonly List<OpeningEntry> unsaved = new();

    public OpeningHistory(string directory) => this.directory = directory;

    public static OpeningHistory ForProject(string settingsPath) => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TrueBIM", "LinkedOpenings",
        Path.GetFileNameWithoutExtension(settingsPath).Replace("-", "")));

    public OpeningEntry Add(OpeningResult result, Action<Exception> onError)
    {
        var count = result.Created.Length;
        try
        {
            Directory.CreateDirectory(directory);
            var stamp = result.Completed.UtcDateTime.ToString(Stamp, CultureInfo.InvariantCulture);
            var path = Path.Combine(directory, $"{stamp}_{count}_{Guid.NewGuid():N}.json");
            var temp = path + ".tmp";
            try
            {
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(result));
                File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            return new OpeningEntry(result.Completed, count, path);
        }
        catch (Exception ex)
        {
            var entry = new OpeningEntry(result.Completed, count, null, result);
            unsaved.Add(entry);
            onError(ex);
            return entry;
        }
    }

    // List by filename. A long report is loaded only when selected.
    public List<OpeningEntry> List(Action<Exception> onError)
    {
        var entries = new List<OpeningEntry>(unsaved);
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
            {
                var parts = Path.GetFileNameWithoutExtension(path).Split('_');
                if (parts.Length == 3 && DateTimeOffset.TryParseExact(parts[0], Stamp, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out var time) && int.TryParse(parts[1], out var count) &&
                    Guid.TryParseExact(parts[2], "N", out _))
                    entries.Add(new OpeningEntry(time, count, path));
            }
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) { onError(ex); }
        return entries.OrderByDescending(e => e.Completed).ToList();
    }
}
#endif
