using System.Text;
using System.Text.Json;
using TrueBIM.App.Modules.LinkedOpenings;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class OpeningHistoryTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "TrueBIM-Openings-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Time = new(2026, 12, 24, 12, 16, 10, TimeSpan.FromHours(7));
    private static OpeningResult Result(params long[] ids) => new(Time.AddTicks(13245), "АР", "ОВ (ID 456)",
        "Этаж: Первый (ID 120)", $"Создано отверстий: {ids.Length}.\nПроверено 300.", 53.38, 405.75,
        ids, new[] { "Трубы связи ID 123, 124 → отверстие 500" }, new[] { "Основа ID 789 — пропуск" });

    private static void Fail(Exception ex) => throw new InvalidOperationException("Unexpected history error", ex);

    [Fact]
    public void NavigationPreservesEachOpeningAndEachFailedPassageOnTheSameHost()
    {
        var rows = new[]
        {
            new OpeningRow(10_000_000_000, 42, "first", "301, 302", "540 × 200"),
            new OpeningRow(10_000_000_001, 42, "second", "303", "Ø160"),
            new OpeningRow(null, 42, "wall", "304", "Не выбрано семейство."),
            new OpeningRow(null, 42, "wall", "305", "Ошибка выреза.")
        };
        var saved = Result(10_000_000_000, 10_000_000_001) with { Rows = rows };
        var read = new OpeningHistory(root).Add(saved, Fail).Read();
        Assert.Equal(rows, read.NavigationRows());
        Assert.Equal("10000000000; 10000000001", read.ClipboardIds());
        Assert.Equal(saved.Format(), read.Format());
    }

    [Fact]
    public void LegacyReportsResolveOnlyExplicitHostIdsAndKeepEveryCreatedId()
    {
        var saved = Result(45, 46) with
        {
            Notes = new[]
            {
                "Связь ID 12 — нет твёрдого тела.",
                "Связь ID 13 — ошибка: основа ID 42 — текст сообщения",
                "Связь ID 14, основа ID 77 — Не выбрано семейство.",
                "Трубы связи ID 15, 16, основа ID 10000000001 — Пропуск группы.",
                "Элементы связи ID 17, 18, основа ID 78 — Ошибка на стыке."
            }
        };
        var entry = new OpeningHistory(root).Add(saved, Fail);
        File.WriteAllText(entry.FilePath!, JsonSerializer.Serialize(saved, new JsonSerializerOptions
            { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }));
        var rows = entry.Read().NavigationRows().ToArray();
        Assert.Equal(new long?[] { 45, 46, null, null, null }, rows.Select(row => row.OpeningId));
        Assert.Equal(new long?[] { null, null, 77, 10000000001, 78 }, rows.Select(row => row.HostId));
        Assert.Equal("15, 16", rows[3].Sources);
        Assert.Equal("Ошибка на стыке.", rows[4].Description);
        Assert.All(rows, row => Assert.Null(row.UniqueId));
    }

    [Fact]
    public void ARunWithoutOpeningsMayStillOfferSelectionButNeverCopiesHostIds()
    {
        var host = new OpeningRow(null, 56, "floor", "17", "Ошибка.");
        var result = Result() with { Rows = new[] { host } };
        var read = new OpeningHistory(root).Add(result, Fail).Read();
        Assert.Equal(host, Assert.Single(read.NavigationRows()));
        Assert.Empty(read.ClipboardIds());
        Assert.Empty((result with { Rows = Array.Empty<OpeningRow>() }).NavigationRows());
    }

    [Fact]
    public void ReopensAll160IdsAndExportsTheFullReport()
    {
        long[] ids = Enumerable.Range(0, 160).Select(i => 10_000_000_000L + i).ToArray();
        var original = Result(ids) with { Details = new[] { "Стык ID 40, 41. Раздел ОВ." } };
        new OpeningHistory(root).Add(original, Fail);
        var entry = Assert.Single(new OpeningHistory(root).List(Fail));
        var read = entry.Read();
        Assert.Equal(160, entry.Count);
        Assert.Equal(original.Completed, read.Completed);
        Assert.Equal(ids, read.Created);
        Assert.Equal(string.Join("; ", ids), read.ClipboardIds());
        var path = Path.Combine(root, "отчёт.txt");
        read.Export(path);
        Assert.Equal(Encoding.UTF8.GetPreamble(), File.ReadAllBytes(path).Take(3).ToArray());
        var text = File.ReadAllText(path);
        Assert.Equal(original.Format(), text);
        Assert.Contains("Стык ID 40, 41. Раздел ОВ.", text);
        foreach (string value in new[] { "АР", "ОВ (ID 456)", "Этаж: Первый", "Проверено 300.",
                     string.Join(", ", ids), "Трубы связи ID 123, 124", "Основа ID 789", "405" })
            Assert.Contains(value, text);
    }

    [Fact]
    public void EmptyAndConcurrentRunsDoNotReplaceThePreviousResult()
    {
        var history = new OpeningHistory(root);
        Assert.Empty(history.List(Fail));
        history.Add(Result(10), Fail);
        history.Add(Result(20), Fail);
        history.Add(Result() with { Completed = Time.AddSeconds(1) }, Fail);
        var entries = history.List(Fail);
        Assert.Equal(3, entries.Count);
        Assert.Empty(entries.First().Read().ClipboardIds());
        Assert.Contains("Нет новых отверстий", entries.First().Read().Format());
        Assert.Equal(new long[] { 10, 20 }, entries.SelectMany(e => e.Read().Created).OrderBy(i => i));
        Assert.Empty(new OpeningHistory(Path.Combine(root, "other")).List(Fail));
    }

    [Fact]
    public void BrokenOrPartialFileDoesNotPreventOpeningAnotherReport()
    {
        var history = new OpeningHistory(root);
        var first = history.Add(Result(33), Fail);
        var second = history.Add(Result(44), Fail);
        File.WriteAllText(first.FilePath!, "{");
        File.WriteAllText(second.FilePath + ".tmp", "partial");
        File.WriteAllText(Path.Combine(root, "unrelated.json"), "{}");
        var entries = history.List(Fail);
        Assert.Equal(2, entries.Count);
        Assert.Throws<JsonException>(() => entries.Single(e => e == first).Read());
        Assert.Equal("44", entries.Single(e => e == second).Read().ClipboardIds());
    }

    [Fact]
    public void IfStorageIsUnavailableTheReportCanStillBeExported()
    {
        Directory.CreateDirectory(root);
        var blocked = Path.Combine(root, "file");
        File.WriteAllText(blocked, "keep");
        var history = new OpeningHistory(blocked);
        Exception? error = null;
        var entry = history.Add(Result(77), ex => error = ex);
        Assert.NotNull(error);
        Assert.Null(entry.FilePath);
        var read = Assert.Single(history.List(_ => { })).Read();
        Assert.Equal("77", read.ClipboardIds());
        read.Export(Path.Combine(root, "copy.txt"));
        Assert.Equal("keep", File.ReadAllText(blocked));
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
