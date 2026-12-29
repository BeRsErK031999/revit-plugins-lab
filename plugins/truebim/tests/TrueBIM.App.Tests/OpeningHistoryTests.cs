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
