using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.RepeatSheets;
using TrueBIM.App.Services.Logging;
using TrueBIM.App.UI;

namespace TrueBIM.App.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class RepeatSheetsCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        const string title = "Листы по образцу";
        var ui = commandData.Application.ActiveUIDocument;
        if (ui == null || ui.Document.IsFamilyDocument) return Result.Cancelled;
        var logger = new FileTrueBimLogger(new TrueBimLogPaths());
        try
        {
            var catalog = new SheetCatalog(ui.Document);
            if (catalog.Samples.Count == 0 || catalog.Targets.Count == 0)
            {
                TaskDialog.Show(title, catalog.Samples.Count == 0
                    ? "Нужен оформленный лист с маркой в названии, например «Пилон Пм-1» или «Стена Стм-1»."
                    : $"Заполните «{SheetRules.MarkField}» у одного пилона или стены каждой марки. Без марки — {catalog.Empty.Count}.");
                return Result.Cancelled;
            }
            var sample = catalog.Samples.FirstOrDefault(s => s.Sheet.Id == ui.ActiveView.Id) ??
                         catalog.Samples.FirstOrDefault(s => s.Sheet.SheetNumber == "21") ?? catalog.Samples[0];
            var window = new RepeatSheetsWindow(catalog, sample);
            if (RevitModalWindowService.ShowDialog(window, commandData.Application.MainWindowHandle) != true)
                return Result.Cancelled;
            if (window.Error != null) throw new InvalidOperationException(window.Error.Message, window.Error);
            var result = window.Result!;
            logger.Info("Листы по образцу\n" + result.Report);
            new TaskDialog(title)
            {
                MainInstruction = $"Обработано листов {result.Completed} из {catalog.Targets.Count(t => t.Selected)}",
                MainContent = result.Completed == 0 ? result.Report :
                    "Подробности по маркам приведены ниже. Проверьте оформление видов и количество в примечаниях. Все изменения можно отменить одной командой.",
                ExpandedContent = result.Completed > 0 ? result.Report : "",
                CommonButtons = TaskDialogCommonButtons.Close
            }.Show();
            return result.Completed > 0 ? Result.Succeeded : Result.Cancelled;
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
        catch (Exception ex)
        {
            logger.Error(title, ex);
            message = ex.Message;
            return Result.Failed;
        }
    }
}
