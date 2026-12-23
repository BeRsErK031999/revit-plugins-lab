using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.ActivityContext;

// Only called in a Revit API callback. No model scans, names, transaction text or parameters.
internal static class RevitObservation
{
    internal static (long? Id, ActiveViewContext Context) ViewOf(Document document, View? activated = null)
    {
        try
        {
            using var ui = new UIDocument(document);
            View? active = ui.ActiveView;
            if (active is null || active.IsTemplate) return default;
            if (active.ViewType is not (ViewType.ProjectBrowser or ViewType.SystemBrowser or ViewType.Internal))
            {
                View? graphical = ui.ActiveGraphicalView;
                var sheet = active as ViewSheet ?? graphical as ViewSheet ?? activated as ViewSheet;
                if (sheet is not null)
                {
                    var focused = active is ViewSheet ? graphical : active;
                    var resolved = ResolveSheet(ui, sheet, focused);
                    if (resolved is not null)
                        return (RevitElementIds.GetValue(resolved.Id),
                            ActiveViewContext.From(resolved.ViewType.ToString(), nested: resolved is not ViewSheet));
                    if (active is ViewSheet) return default;
                }
            }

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
            return default;
        }
    }

    private static View? ResolveSheet(UIDocument ui, ViewSheet sheet, View? focused)
    {
        // Never use placement alone or assume that the first open UI view has focus.
        var open = ui.GetOpenUIViews();
        try
        {
            long sheetId = RevitElementIds.GetValue(sheet.Id);
            long? child = focused is null or ViewSheet ? null : RevitElementIds.GetValue(focused.Id);
            var windows = new HashSet<long>(open.Select(view => RevitElementIds.GetValue(view.ViewId)));
            if (windows.Contains(sheetId)) return child is null ? sheet : null;
            long? id = ActiveViewContext.ResolveSheetWindow(sheetId, child, windows,
                sheet.GetAllPlacedViews().Select(RevitElementIds.GetValue));
            return id is long value ? ui.Document.GetElement(RevitElementIds.Create(value)) as View : null;
        }
        finally
        {
            foreach (var view in open) view.Dispose();
        }
    }

    internal static ChangeCount[] Changes(DocumentChangedEventArgs args, Document document, DocumentActivity state)
    {
        var summary = new ChangeSummary();
        var elapsed = Stopwatch.StartNew();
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
