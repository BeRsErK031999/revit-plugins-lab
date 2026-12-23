using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

[assembly: InternalsVisibleTo("TrueBIM.App.Tests")]

namespace TrueBIM.App.Modules.ActivityContext;

internal sealed record ChangeCount(string Action, string? Category, int Count);

internal readonly record struct ActiveViewContext(string? ViewType, bool? SheetActive, bool? InsideSheet)
{
    internal static bool ConfirmedViewport(long sheet, long active, IEnumerable<long> windows, IEnumerable<long> placed)
    {
        int matches = 0;
        foreach (long window in windows)
        {
            if (window == sheet) return false;
            if (window == active) matches++;
        }
        return matches == 1 && placed.Contains(active);
    }

    // On an active sheet Revit replaces its window's ID by the activated viewport's view.
    // If more than one placed view is open, only an independent focus signal can disambiguate.
    internal static long? ResolveSheetWindow(long sheet, long? focusedChild,
        HashSet<long> open, IEnumerable<long> placed)
    {
        if (open.Contains(sheet)) return focusedChild is null ? sheet : null;
        if (focusedChild is long child)
            return open.Contains(child) && placed.Contains(child) ? child : null;

        long? candidate = null;
        foreach (long id in placed)
        {
            if (!open.Contains(id)) continue;
            if (candidate.HasValue) return null;
            candidate = id;
        }
        return candidate;
    }

    internal static ActiveViewContext From(string? type, bool nested = false, bool unplaced = false)
    {
        switch (type)
        {
            case "DrawingSheet":
                return new(type, true, false);
            case "AreaPlan" or "CeilingPlan" or "ColumnSchedule" or "CostReport" or "Detail"
                or "DraftingView" or "Elevation" or "EngineeringPlan" or "FloorPlan" or "Internal"
                or "Legend" or "LoadsReport" or "PanelSchedule" or "PresureLossReport" or "PressureLossReport" or "ProjectBrowser"
                or "Rendering" or "Report" or "Schedule" or "Section" or "SystemBrowser"
                or "SystemsAnalysisReport" or "ThreeD" or "Walkthrough":
                if (nested && !unplaced) return new(type, true, true);
                if (unplaced && !nested) return new(type, false, false);
                return new(type, null, null);
            default:
                return default;
        }
    }
}

// This is the entire data crossing the Revit UI thread boundary. Never enqueue API objects.
internal sealed record ActivityEvent(
    string Session, long AtMs, int RevitYear, string Kind, string? Operation,
    string? ViewType, bool? SheetActive, bool? InsideSheet, ChangeCount[] Changes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? StartedAtMs = null)
{
    public int SchemaVersion => 1;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? EndedAtMs => StartedAtMs.HasValue ? AtMs : null;

    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal byte[] Serialize()
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this, Options);
        if (bytes.Length <= 128 * 1024 && Changes.Length <= 1000) return bytes;

        // A future SDK may introduce longer built-in category labels.
        var totals = Changes.GroupBy(item => item.Action)
            .Select(group => new ChangeCount(group.Key, null, group.Sum(item => item.Count))).ToArray();
        return JsonSerializer.SerializeToUtf8Bytes(this with { Changes = totals }, Options);
    }
}

internal sealed class ChangeSummary
{
    private readonly Dictionary<(string Action, string? Category), int> counts = new();

    internal void Add(string action, string? category, int count = 1)
    {
        if (count <= 0) return;
        // Reserve one unknown row per action, including changes exceeding the API read budget.
        if (counts.Count >= 997 && !counts.ContainsKey((action, category))) category = null;
        counts.TryGetValue((action, category), out int previous);
        counts[(action, category)] = previous + count;
    }

    internal ChangeCount[] Rows() =>
        counts.Select(pair => new ChangeCount(pair.Key.Action, pair.Key.Category, pair.Value)).ToArray();
}

internal enum FileAction { Save, SaveAs, Sync }

// Revit can return a different managed wrapper for the same open document on each
// callback. Use native document equality on the UI thread, never wrapper identity.
internal sealed class DocumentSessions<T>(Func<T, bool> valid) where T : class
{
    private readonly List<(T Source, DocumentActivity State)> open = new();

    internal DocumentActivity For(T source)
    {
        open.RemoveAll(entry => !valid(entry.Source));
        foreach (var entry in open)
            if (entry.Source.Equals(source)) return entry.State;
        var state = new DocumentActivity();
        open.Add((source, state));
        return state;
    }

    internal void Remove(T source) => open.RemoveAll(entry => !valid(entry.Source) || entry.Source.Equals(source));

    internal void Clear() => open.Clear();
}

// One instance per document and permission. IDs stay in memory and never enter a ChangeCount.
internal sealed class DocumentActivity
{
    private readonly Dictionary<long, string> categories = new();
    private readonly Dictionary<FileAction, long> starts = new();

    internal void Remember(long elementId, string? category)
    {
        if (category is null)
        {
            categories.Remove(elementId);
            return;
        }
        if (categories.Count >= 16384) categories.Clear();
        categories[elementId] = category;
    }

    internal string? Forget(long elementId)
    {
        categories.TryGetValue(elementId, out string? category);
        categories.Remove(elementId);
        return category;
    }

    internal void InvalidateCategories() => categories.Clear();

    internal void Begin(FileAction action, long atMs) => starts[action] = atMs;

    internal long? Finish(FileAction action, long atMs)
    {
        if (!starts.TryGetValue(action, out long start)) return null;
        starts.Remove(action);
        return start <= atMs ? start : null;
    }
}
