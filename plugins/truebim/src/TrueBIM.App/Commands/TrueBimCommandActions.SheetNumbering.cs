using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.SheetNumbering.Models;
using TrueBIM.App.Modules.SheetNumbering.Services;
using TrueBIM.App.Modules.SheetNumbering.UI;
using TrueBIM.App.Services.Logging;
using TrueBIM.App.UI;

namespace TrueBIM.App.Commands;

internal static partial class TrueBimCommandActions
{
    public static void OpenSheetNumbering(ExternalCommandData commandData, System.Windows.Window? owner, ITrueBimLogger logger)
    {
        try
        {
            const string windowKey = "truebim.sheet-numbering";
            if (ModelessWindowService.Activate(windowKey, logger))
            {
                return;
            }

            logger.Info("Opening Sheet Numbering window.");

            Document? activeDocument = commandData.Application.ActiveUIDocument?.Document;
            if (activeDocument is null)
            {
                logger.Warning("Sheet Numbering requested without an active document.");
                TaskDialog.Show("Нумератор листов", "Откройте документ Revit перед запуском нумератора листов.");
                return;
            }

            IReadOnlyList<SheetInfo> sheets = new SheetCollectorService().Collect(activeDocument);
            logger.Info($"Sheet Numbering collected {sheets.Count} sheets from the active document.");
            SheetNumberingWindow sheetNumberingWindow = new(
                activeDocument,
                sheets,
                new SheetNumberingPreviewWorkflow(
                    new SheetNumberPreviewService(),
                    new DuplicateSheetNumberDetector()),
                new SheetNumberApplyService(),
                logger)
            {
                ShowInTaskbar = true
            };
            ModelessWindowService.Show(windowKey, sheetNumberingWindow, commandData.Application.MainWindowHandle, logger);
        }
        catch (Exception exception)
        {
            logger.Error("Failed to open Sheet Numbering window.", exception);
            TaskDialog.Show("Нумератор листов", "Не удалось открыть нумератор листов. Используйте логи для диагностики.");
        }
    }
}
