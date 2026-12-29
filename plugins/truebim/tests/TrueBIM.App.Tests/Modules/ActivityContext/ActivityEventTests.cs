using System.Text.Json;
using Autodesk.Revit.DB;
using TrueBIM.App.Modules.ActivityContext;
using Xunit;

namespace TrueBIM.App.Tests.Modules.ActivityContext;

public sealed class ActivityEventTests
{
    private const string Session = "0123456789abcdef0123456789abcdef";

    private sealed record Wrapper(int Id);

    [Fact]
    public void RecreatedWrappersShareStateOnlyUntilCloseInvalidationOrLogout()
    {
        Wrapper? invalid = null;
        var documents = new DocumentSessions<Wrapper>(wrapper => !ReferenceEquals(wrapper, invalid));
        var first = new Wrapper(1);
        var state = documents.For(first);
        Assert.Same(state, documents.For(new Wrapper(1)));
        Assert.NotSame(state, documents.For(new Wrapper(2)));
        invalid = first;
        var reopened = documents.For(new Wrapper(1));
        Assert.NotSame(state, reopened);
        documents.Remove(new Wrapper(1));
        var afterClose = documents.For(new Wrapper(1));
        Assert.NotSame(reopened, afterClose);
        documents.Clear();
        Assert.NotSame(afterClose, documents.For(new Wrapper(1)));
    }

    [Fact]
    public void LiveSheetWindowRequiresOneMatchingOpenViewportAndCurrentPlacement()
    {
        Assert.True(ActiveViewContext.ConfirmedViewport(1, 2, [3, 2], [2, 4]));
        Assert.False(ActiveViewContext.ConfirmedViewport(1, 2, [1, 2], [2]));
        Assert.False(ActiveViewContext.ConfirmedViewport(1, 2, [2, 2], [2]));
        Assert.False(ActiveViewContext.ConfirmedViewport(1, 2, [2], [3]));
        Assert.False(ActiveViewContext.ConfirmedViewport(1, 2, [3], [2]));
    }

    [Fact]
    public void SheetWindowRequiresAnActiveSheetAndUnambiguousViewportEvidence()
    {
        Assert.Equal(1, ActiveViewContext.ResolveSheetWindow(1, null, [1, 2], [2]));
        Assert.Null(ActiveViewContext.ResolveSheetWindow(1, 2, [1, 2], [2]));
        Assert.Null(ActiveViewContext.ResolveSheetWindow(1, 2, [2], [3]));
        Assert.Null(ActiveViewContext.ResolveSheetWindow(1, 2, [3], [2]));
        Assert.Null(ActiveViewContext.ResolveSheetWindow(1, null, [2, 3], [2, 3]));
        Assert.Equal(2, ActiveViewContext.ResolveSheetWindow(1, null, [2, 4], [2, 3]));
        Assert.Equal(3, ActiveViewContext.ResolveSheetWindow(1, 3, [2, 3], [2, 3]));
    }

    [Fact]
    public void WireLabelsMatchBuiltInRevitNames()
    {
        var type = ActiveViewContext.From(nameof(ViewType.FloorPlan), nested: true);
        Assert.Equal("FloorPlan", type.ViewType);
        Assert.Equal("DrawingSheet", ActiveViewContext.From(nameof(ViewType.DrawingSheet)).ViewType);
        Assert.Equal("OST_Walls", new ChangeCount("added", nameof(BuiltInCategory.OST_Walls), 1).Category);
    }

    [Theory]
    [InlineData("DrawingSheet", false, false, "DrawingSheet", true, false)]
    [InlineData("FloorPlan", true, false, "FloorPlan", true, true)]
    [InlineData("FloorPlan", false, false, "FloorPlan", null, null)]
    [InlineData("FloorPlan", true, true, "FloorPlan", null, null)]
    [InlineData("ThreeD", false, true, "ThreeD", false, false)]
    [InlineData("PresureLossReport", false, false, "PresureLossReport", null, null)]
    [InlineData("PressureLossReport", false, false, "PressureLossReport", null, null)]
    [InlineData("Undefined", false, false, null, null, null)]
    [InlineData("Project name", false, false, null, null, null)]
    [InlineData(null, false, false, null, null, null)]
    public void RequiresEvidenceForBothSheetFlags(string? input, bool nested, bool unplaced, string? type,
        bool? sheet, bool? inside)
    {
        Assert.Equal(new ActiveViewContext(type, sheet, inside), ActiveViewContext.From(input, nested, unplaced));
    }

    [Fact]
    public void UnknownViewAndTimeBoundariesStayUnknown()
    {
        var item = new ActivityEvent(Session, 100, 2022, "view", null, null, null, null, []);
        using var parsed = JsonDocument.Parse(item.Serialize());
        var evt = parsed.RootElement;
        foreach (var key in new[] { "operation", "viewType", "sheetActive", "insideSheet" })
            Assert.Equal(JsonValueKind.Null, evt.GetProperty(key).ValueKind);
        Assert.Equal(0, evt.GetProperty("changes").GetArrayLength());
        Assert.False(evt.TryGetProperty("startedAtMs", out _));
        Assert.False(evt.TryGetProperty("endedAtMs", out _));
    }

    [Fact]
    public void TimesArePairedByDocumentAndOperationOnlyOnce()
    {
        var first = new DocumentActivity();
        var second = new DocumentActivity();
        first.Begin(FileAction.Save, 100);
        first.Begin(FileAction.Sync, 101);
        Assert.Null(second.Finish(FileAction.Save, 104));
        Assert.Null(first.Finish(FileAction.SaveAs, 105));
        Assert.Equal(100, first.Finish(FileAction.Save, 106));
        Assert.Null(first.Finish(FileAction.Save, 107));
        var start = first.Finish(FileAction.Sync, 108);
        var item = new ActivityEvent(Session, 108, 2024, "sync", null, null, null, null, [], start);
        using var parsed = JsonDocument.Parse(item.Serialize());
        Assert.Equal(101, parsed.RootElement.GetProperty("startedAtMs").GetInt64());
        Assert.Equal(108, parsed.RootElement.GetProperty("endedAtMs").GetInt64());
        first.Begin(FileAction.SaveAs, 110);
        Assert.Null(first.Finish(FileAction.SaveAs, 109));
        Assert.Null(first.Finish(FileAction.SaveAs, 111));
    }

    [Fact]
    public void DeletedCategoryRequiresPriorObservationInTheSameDocument()
    {
        var first = new DocumentActivity();
        var second = new DocumentActivity();
        long id = 9876543210;
        first.Remember(id, "OST_Walls");
        Assert.Null(second.Forget(id));
        Assert.Equal("OST_Walls", first.Forget(id));
        Assert.Null(first.Forget(id));
        first.Remember(id, "OST_Floors");
        first.Remember(id, null);
        Assert.Null(first.Forget(id));
        first.Remember(id, "OST_Floors");
        first.InvalidateCategories();
        Assert.Null(first.Forget(id));
    }

    [Fact]
    public void LargeTransactionsKeepExactTotalsPerActionAndLimitRows()
    {
        var changes = new ChangeSummary();
        for (int i = 0; i < 2500; i++) changes.Add("modified", "OST_Test" + i);
        changes.Add("added", "OST_Walls", 3);
        changes.Add("added", "OST_Walls", 2);
        changes.Add("deleted", null, 15);
        var rows = changes.Rows();
        Assert.True(rows.Length <= 1000);
        Assert.Equal(2500, rows.Where(row => row.Action == "modified").Sum(row => row.Count));
        Assert.Equal(5, Assert.Single(rows, row => row.Action == "added").Count);
        Assert.Equal(15, Assert.Single(rows, row => row.Action == "deleted").Count);
        Assert.Contains(rows, row => row.Action == "modified" && row.Category is null);
    }

    [Fact]
    public void PayloadByteLimitCoalescesByActionPreservingCounts()
    {
        var changes = Enumerable.Range(0, 900).Select(i => new ChangeCount("added",
            "OST_" + new string('A', 180) + i, 3)).Append(new ChangeCount("deleted", null, 2)).ToArray();
        var bytes = new ActivityEvent(Session, 123, 2024, "change", "undo", null, null, null, changes).Serialize();
        Assert.True(bytes.Length <= 128 * 1024);
        using var parsed = JsonDocument.Parse(bytes);
        var rows = parsed.RootElement.GetProperty("changes");
        Assert.Equal(2, rows.GetArrayLength());
        Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("category").ValueKind);
        Assert.Equal(2700, rows[0].GetProperty("count").GetInt32());
        Assert.Equal(2, rows[1].GetProperty("count").GetInt32());
    }
}
