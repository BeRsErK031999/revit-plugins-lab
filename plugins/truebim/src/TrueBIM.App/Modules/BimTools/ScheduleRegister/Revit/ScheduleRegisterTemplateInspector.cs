using Autodesk.Revit.DB;
using TrueBIM.App.Modules.BimTools.ScheduleRegister.Models;
using TrueBIM.App.Modules.BimTools.ScheduleRegister.Services;
using TrueBIM.App.Services;
using TrueBIM.App.Services.Logging;

namespace TrueBIM.App.Modules.BimTools.ScheduleRegister.Revit;

public sealed class ScheduleRegisterTemplateInspector
{
    private readonly ScheduleRegisterTemplateValidator validator;

    public ScheduleRegisterTemplateInspector(ScheduleRegisterTemplateValidator validator)
    {
        this.validator = validator ?? throw new ArgumentNullException(nameof(validator));
    }

    public ScheduleRegisterTemplateInspection Inspect(Document document)
    {
        Guard.NotNull(document, nameof(document));
        ViewSchedule? schedule = FindTemplate(document);
        if (schedule is null)
        {
            return new ScheduleRegisterTemplateInspection(
                null,
                ScheduleRegisterTemplateValidation.Missing(
                    $"Спецификация «{ScheduleRegisterConstants.TemplateScheduleName}» не найдена."),
                0);
        }

        ScheduleRegisterTemplateValidation validation = Validate(schedule);
        int placementCount = new FilteredElementCollector(document)
            .OfClass(typeof(ScheduleSheetInstance))
            .Cast<ScheduleSheetInstance>()
            .Count(instance => instance.ScheduleId == schedule.Id);
        if (placementCount > 0)
        {
            validation = validation with
            {
                IsValid = false,
                Issues =
                [
                    .. validation.Issues,
                    $"Шаблон размещён на листах ({placementCount} экз.) и не должен использоваться как рабочая спецификация."
                ]
            };
        }

        return new ScheduleRegisterTemplateInspection(
            RevitElementIds.GetValue(schedule.Id),
            validation,
            placementCount);
    }

    public ViewSchedule? FindTemplate(Document document)
    {
        Guard.NotNull(document, nameof(document));
        return new FilteredElementCollector(document)
            .OfClass(typeof(ViewSchedule))
            .Cast<ViewSchedule>()
            .FirstOrDefault(schedule =>
                !schedule.IsTemplate
                && string.Equals(
                    schedule.Name,
                    ScheduleRegisterConstants.TemplateScheduleName,
                    StringComparison.CurrentCultureIgnoreCase));
    }

    public IReadOnlyList<ScheduleRegisterTarget> FindTargets(Document document, ITrueBimLogger logger)
    {
        List<ScheduleRegisterTarget> targets = [];
        foreach (ViewSchedule schedule in new FilteredElementCollector(document)
                     .OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>().Where(IsCandidate))
        {
            try
            {
                using TableData table = schedule.GetTableData();
                using TableSectionData header = table.GetSectionData(SectionType.Header);
                if (header.NumberOfColumns == 3 && header.NumberOfRows >= 3
                    && Validate(schedule).HasValidStructure)
                {
                    targets.Add(new(RevitElementIds.GetValue(schedule.Id), schedule.Name));
                }
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                logger.Warning($"Schedule Register: skipped schedule {schedule.Id}. {ex.Message}");
            }
        }

        return targets.OrderBy(target => target.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static bool IsCandidate(ViewSchedule schedule) =>
        !schedule.IsTemplate && !schedule.IsTitleblockRevisionSchedule && !schedule.IsInternalKeynoteSchedule
        && !string.Equals(schedule.Name, ScheduleRegisterConstants.TemplateScheduleName,
            StringComparison.CurrentCultureIgnoreCase);

    public static bool CanUpdate(ViewSchedule schedule, ScheduleRegisterTemplateValidation validation)
    {
        if (!IsCandidate(schedule) || !validation.HasValidStructure)
        {
            return false;
        }

        using TableData table = schedule.GetTableData();
        using TableSectionData header = table.GetSectionData(SectionType.Header);
        if (header.NumberOfColumns != 3)
        {
            return false;
        }

        for (int row = header.FirstRowNumber + validation.DataStartRowIndex; row <= header.LastRowNumber; row++)
        {
            for (int column = header.FirstColumnNumber; column <= header.LastColumnNumber; column++)
            {
                using TableMergedCell? cell = header.GetMergedCell(row, column);
                if (cell != null && (cell.Top != cell.Bottom || cell.Left != cell.Right))
                {
                    return false;
                }
            }
        }

        return true;
    }

    public ScheduleRegisterTemplateValidation Validate(ViewSchedule schedule)
    {
        Guard.NotNull(schedule, nameof(schedule));
        return validator.Validate(CreateSnapshot(schedule));
    }

    public static ScheduleRegisterTemplateSnapshot CreateSnapshot(ViewSchedule schedule)
    {
        Guard.NotNull(schedule, nameof(schedule));
        using TableData table = schedule.GetTableData();
        using TableSectionData header = table.GetSectionData(SectionType.Header);
        header.RefreshData();

        List<IReadOnlyList<string>> rows = [];
        for (int row = header.FirstRowNumber; row <= header.LastRowNumber; row++)
        {
            List<string> values = [];
            for (int column = header.FirstColumnNumber; column <= header.LastColumnNumber; column++)
            {
                values.Add(schedule.GetCellText(SectionType.Header, row, column) ?? string.Empty);
            }

            rows.Add(values);
        }

        return new ScheduleRegisterTemplateSnapshot(rows);
    }
}
