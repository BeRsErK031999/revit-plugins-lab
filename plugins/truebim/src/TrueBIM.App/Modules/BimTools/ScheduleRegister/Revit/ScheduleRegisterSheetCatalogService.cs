using Autodesk.Revit.DB;
using TrueBIM.App.Modules.BimTools.ScheduleRegister.Models;
using TrueBIM.App.Modules.BimTools.ScheduleRegister.Services;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.BimTools.ScheduleRegister.Revit;

public sealed class ScheduleRegisterSheetCatalogService
{
    public IReadOnlyList<ScheduleRegisterSheetOption> Collect(
        Document document,
        IReadOnlyCollection<ElementId> selectedSheetIds,
        ISet<long> registerIds)
    {
        Guard.NotNull(document, nameof(document));
        Guard.NotNull(selectedSheetIds, nameof(selectedSheetIds));

        HashSet<long> selectedIds = selectedSheetIds
            .Where(id => document.GetElement(id) is ViewSheet { IsTemplate: false, IsPlaceholder: false })
            .Select(RevitElementIds.GetValue)
            .ToHashSet();

        Dictionary<long, HashSet<long>> scheduleIdsBySheet = [];
        foreach (ScheduleSheetInstance instance in new FilteredElementCollector(document)
                     .OfClass(typeof(ScheduleSheetInstance))
                     .Cast<ScheduleSheetInstance>())
        {
            if (instance.IsTitleblockRevisionSchedule
                || registerIds.Contains(RevitElementIds.GetValue(instance.ScheduleId))
                || document.GetElement(instance.ScheduleId) is not ViewSchedule schedule
                || ScheduleRegisterNameService.IsTemplateOrGeneratedCopy(schedule.Name))
            {
                continue;
            }

            long sheetId = RevitElementIds.GetValue(instance.OwnerViewId);
            if (!scheduleIdsBySheet.TryGetValue(sheetId, out HashSet<long>? scheduleIds))
            {
                scheduleIds = [];
                scheduleIdsBySheet.Add(sheetId, scheduleIds);
            }

            scheduleIds.Add(RevitElementIds.GetValue(instance.ScheduleId));
        }

        BrowserOrganization organization = BrowserOrganization.GetCurrentBrowserOrganizationForSheets(document);
        if (organization is null)
        {
            return Array.Empty<ScheduleRegisterSheetOption>();
        }

        var comparer = Comparer<string>.Create(NamingUtils.CompareNames);
        ElementId sortId = organization.SortingParameterId;
        var visible = new FilteredElementCollector(document)
            .OfClass(typeof(ViewSheet))
            .Cast<ViewSheet>()
            .Where(sheet => !sheet.IsTemplate && !sheet.IsPlaceholder)
            .Where(sheet => organization.AreFiltersSatisfied(sheet.Id))
            .ToArray();
        var sorted = organization.SortingOrder == SortingOrder.Descending
            ? visible.OrderByDescending(sheet => SortKey(sheet, sortId), comparer)
            : visible.OrderBy(sheet => SortKey(sheet, sortId), comparer);
        var options = sorted.ThenBy(sheet => sheet.SheetNumber, comparer)
            .ThenBy(sheet => sheet.Name, comparer)
            .Select(sheet =>
            {
                long sheetId = RevitElementIds.GetValue(sheet.Id);
                int scheduleCount = scheduleIdsBySheet.TryGetValue(sheetId, out HashSet<long>? ids)
                    ? ids.Count
                    : 0;
                return new ScheduleRegisterSheetOption(
                    sheetId,
                    sheet.SheetNumber ?? string.Empty,
                    sheet.Name ?? string.Empty,
                    scheduleCount,
                    selectedIds.Count == 0 || selectedIds.Contains(sheetId),
                    organization.GetFolderItems(sheet.Id).Select(folder => folder.Name ?? "???").ToArray());
            })
            .ToArray();

        // WPF creates folders in encounter order. Stable sorting from leaf to root
        // retains the browser's sheet order inside each folder.
        int depth = options.Select(sheet => sheet.Folders.Count).DefaultIfEmpty().Max();
        for (int level = depth - 1; level >= 0; level--)
        {
            options = options.OrderBy(sheet => sheet.Folders.ElementAtOrDefault(level) ?? "???", comparer).ToArray();
        }

        return options;
    }

    private static string SortKey(ViewSheet sheet, ElementId sortId)
    {
        if (sortId is null || sortId == ElementId.InvalidElementId)
        {
            return sheet.SheetNumber;
        }

        long id = RevitElementIds.GetValue(sortId);
        Parameter? parameter = id < 0
            ? sheet.get_Parameter((BuiltInParameter)id)
            : sheet.Parameters.Cast<Parameter>().FirstOrDefault(p => p.Id == sortId);
        return (parameter?.StorageType == StorageType.String ? parameter.AsString() : parameter?.AsValueString())
               ?? string.Empty;
    }
}
