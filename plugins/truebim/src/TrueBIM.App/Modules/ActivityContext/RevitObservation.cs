using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.ActivityContext;

// Only called in a Revit API callback. No model scans, names, transaction text or parameters.
internal sealed class RevitObservation
{
    private (DocumentActivity Owner, long SheetId, UIView Window)? sheetWindow;

    internal void ReleaseSheet()
    {
        var previous = sheetWindow;
        sheetWindow = null;
        try { previous?.Window.Dispose(); }
        catch (Exception) { /* Host may already have destroyed the window. */ }
    }

    internal (long? Id, ActiveViewContext Context) ViewOf(Document document, DocumentActivity owner, View? activated = null)
    {
        try
        {
            if (sheetWindow is { } stored && stored.Owner != owner) ReleaseSheet();
            using var ui = new UIDocument(document);
            View? active = ui.ActiveView;
            if (active is null || active.IsTemplate)
            {
                ReleaseSheet();
                return default;
            }
            if (active.ViewType is not (ViewType.ProjectBrowser or ViewType.SystemBrowser or ViewType.Internal))
            {
                View? graphical = ui.ActiveGraphicalView;
                var sheet = active as ViewSheet ?? graphical as ViewSheet ?? activated as ViewSheet;
                if (sheet is not null)
                {
                    var focused = active is ViewSheet ? graphical : active;
                    var resolved = ResolveSheet(ui, owner, sheet, focused);
                    if (resolved is not null)
                        return (RevitElementIds.GetValue(resolved.Id),
                            ActiveViewContext.From(resolved.ViewType.ToString(), nested: resolved is not ViewSheet));
                    if (active is ViewSheet) return default;
                }
                else if (IsInsideSheet(ui, active))
                    return (RevitElementIds.GetValue(active.Id), ActiveViewContext.From(active.ViewType.ToString(), nested: true));
            }

            ReleaseSheet();
            bool unplaced = false;
#if REVIT2023_OR_GREATER
            if (active is not ViewSheet)
            {
                try
                {
                    unplaced = active.GetPlacementOnSheetStatus() is ViewPlacementOnSheetStatus.NotPlaced
                        or ViewPlacementOnSheetStatus.NotApplicable;
                }
                catch (Exception)
                {
                    // Retain the active view type even if placement information is unavailable.
                }
            }
#endif
            return (RevitElementIds.GetValue(active.Id), ActiveViewContext.From(active.ViewType.ToString(), unplaced: unplaced));
        }
        catch (Exception)
        {
            // A background document or a closing window may not have a usable UIDocument.
            ReleaseSheet();
            return default;
        }
    }

    private bool IsInsideSheet(UIDocument ui, View active)
    {
        // In Revit 2025 the original sheet UIView changes its live ViewId while
        // the viewport is active, even though no ViewActivated event is raised.
        // Never infer nesting from the last view or from placement by itself.
        if (sheetWindow is not { } held) return false;
        try
        {
            if (!held.Window.IsValidObject || held.Window.ViewId != active.Id ||
                ui.Document.GetElement(RevitElementIds.Create(held.SheetId)) is not ViewSheet source)
                return false;
            var open = ui.GetOpenUIViews();
            try
            {
                return ActiveViewContext.ConfirmedViewport(held.SheetId, RevitElementIds.GetValue(active.Id),
                    open.Select(window => RevitElementIds.GetValue(window.ViewId)),
                    source.GetAllPlacedViews().Select(RevitElementIds.GetValue));
            }
            finally { foreach (var window in open) window.Dispose(); }
        }
        catch (Exception) { return false; }
    }

    private View? ResolveSheet(UIDocument ui, DocumentActivity owner, ViewSheet sheet, View? focused)
    {
        // Never use placement alone or assume that the first open UI view has focus.
        var open = ui.GetOpenUIViews();
        try
        {
            long sheetId = RevitElementIds.GetValue(sheet.Id);
            long? child = focused is null or ViewSheet ? null : RevitElementIds.GetValue(focused.Id);
            var windows = new HashSet<long>(open.Select(view => RevitElementIds.GetValue(view.ViewId)));
            if (windows.Contains(sheetId))
            {
                ReleaseSheet();
                if (child is not null) return null;
                var matching = open.Where(window => window.ViewId == sheet.Id).ToArray();
                if (matching.Length == 1) sheetWindow = (owner, sheetId, matching[0]);
                return sheet;
            }
            long? id = ActiveViewContext.ResolveSheetWindow(sheetId, child, windows,
                sheet.GetAllPlacedViews().Select(RevitElementIds.GetValue));
            return id is long value ? ui.Document.GetElement(RevitElementIds.Create(value)) as View : null;
        }
        finally
        {
            foreach (var view in open)
                if (!ReferenceEquals(view, sheetWindow?.Window)) view.Dispose();
        }
    }

    internal static ChangeCount[] Changes(DocumentChangedEventArgs args, Document document, DocumentActivity state)
    {
        var summary = new ChangeSummary();
        var elapsed = new Stopwatch();
        int remaining = 1024;
        Count(args.GetDeletedElementIds(), "deleted");
        Count(args.GetAddedElementIds(), "added");
        Count(args.GetModifiedElementIds(), "modified");
        return summary.Rows();

        void Count(ICollection<ElementId> ids, string action)
        {
            int unseen = ids.Count;
            foreach (ElementId id in ids)
            {
                if (remaining-- <= 0 || elapsed.ElapsedMilliseconds >= 12)
                {
                    // Keep exact totals, but never let a bulk edit trigger unbounded lookups
                    // or reuse evidence for IDs we could not inspect.
                    summary.Add(action, null, unseen);
                    state.InvalidateCategories();
                    break;
                }

                // Start the category budget with the first lookup, excluding the
                // cost of fetching the event's ID collections on a cold start.
                if (!elapsed.IsRunning) elapsed.Start();
                unseen--;
                long key = RevitElementIds.GetValue(id);
                if (action == "deleted")
                {
                    summary.Add(action, state.Forget(key));
                    continue;
                }

                string? category = BuiltInName(document, id);
                state.Remember(key, category);
                summary.Add(action, category);
            }
        }
    }

    private static string? BuiltInName(Document document, ElementId id)
    {
        try
        {
            var category = document.GetElement(id)?.Category;
            if (category is null) return null;
            long code = RevitElementIds.GetValue(category.Id);
            if (code is >= 0 or < int.MinValue) return null;
            string? name = Enum.GetName(typeof(BuiltInCategory), (BuiltInCategory)code);
            return name?.StartsWith("OST_", StringComparison.Ordinal) == true ? name : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
