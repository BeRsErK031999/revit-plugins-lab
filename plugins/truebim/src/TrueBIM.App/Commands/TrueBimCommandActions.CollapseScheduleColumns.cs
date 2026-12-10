using Autodesk.Revit.UI;
using TrueBIM.App.Modules.ScheduleColumnCollapse.Models;
using TrueBIM.App.Modules.ScheduleColumnCollapse.Services;
using TrueBIM.App.Services.Logging;

namespace TrueBIM.App.Commands;

internal static partial class TrueBimCommandActions
{
    public static void CollapseScheduleColumns(ExternalCommandData commandData, ITrueBimLogger logger)
    {
        try
        {
            logger.Info("Running Schedule Column Collapse.");

            UIDocument? activeUiDocument = commandData.Application.ActiveUIDocument;
            if (activeUiDocument is null)
            {
                logger.Warning("Schedule Column Collapse requested without an active document.");
                TaskDialog.Show("Свернуть ВРС", "Откройте документ Revit перед запуском сворачивания спецификации.");
                return;
            }

            ScheduleColumnCollapseResult result = new ScheduleColumnCollapseService(
                new ScheduleColumnVisibilityAnalyzer(),
                logger).Collapse(activeUiDocument, commandData.Application.MainWindowHandle);

            TaskDialog.Show(
                "Свернуть ВРС",
                result.Succeeded
                    ? $"Обновлена спецификация: {result.ScheduleName}\nСкрыто столбцов: {result.HiddenColumnCount}\nПоказано столбцов: {result.VisibleColumnCount}\nБез изменения: {result.UnchangedColumnCount}"
                    : result.Message);
        }
        catch (Exception exception)
        {
            logger.Error("Failed to collapse schedule columns.", exception);
            TaskDialog.Show("Свернуть ВРС", "Не удалось свернуть спецификацию. Используйте логи для диагностики.");
        }
    }
}
