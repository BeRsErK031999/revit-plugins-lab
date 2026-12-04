using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System.Windows.Interop;
using TrueBIM.App.Modules.CurtainWallElevations;
using TrueBIM.App.Services;
using TrueBIM.App.Services.Logging;

namespace TrueBIM.App.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class CurtainWallElevationsCommand : IExternalCommand
{
    private const string Caption = "Схемы витражей";

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        FileTrueBimLogger logger = new(new TrueBimLogPaths());
        try
        {
            UIDocument? ui = commandData.Application.ActiveUIDocument;
            if (ui is null || ui.Document.IsFamilyDocument || ui.Document.IsReadOnly)
            {
                TaskDialog.Show(Caption, "Откройте редактируемый проект Revit.");
                return Result.Cancelled;
            }
            Document doc = ui.Document;
            var rows = CurtainService.Collect(doc, ui.Selection.GetElementIds());
            var types = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>().Where(t => t.ViewFamily == ViewFamily.Section)
                .OrderBy(t => t.Name)
                .Select(t => new CurtainChoice(RevitElementIds.GetValue(t.Id), t.Name)).ToList();
            if (rows.Count == 0 || types.Count == 0)
            {
                TaskDialog.Show(Caption, rows.Count == 0 ? "В проекте нет витражных стен." : "В проекте нет типа разреза.");
                return Result.Cancelled;
            }
            var dimTypes = new List<CurtainChoice> { new(long.MinValue, "По умолчанию в проекте") };
            dimTypes.AddRange(new FilteredElementCollector(doc).OfClass(typeof(DimensionType)).Cast<DimensionType>()
                .Where(x => x.StyleType == DimensionStyleType.Linear).OrderBy(x => x.Name)
                .Select(x => new CurtainChoice(RevitElementIds.GetValue(x.Id), x.Name)));
            var textTypes = new List<CurtainChoice> { new(long.MinValue, "По умолчанию в проекте") };
            textTypes.AddRange(new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>()
                .OrderBy(x => x.Name).Select(x => new CurtainChoice(RevitElementIds.GetValue(x.Id), x.Name)));
            var window = new CurtainWindow(rows, types, dimTypes, textTypes, CurtainPreferences.PathFor(doc.PathName));
            new WindowInteropHelper(window).Owner = commandData.Application.MainWindowHandle;
            if (window.ShowDialog() != true) return Result.Cancelled;
            var report = CurtainService.Create(doc, window.SelectedRows, window.SectionTypeId,
                window.ViewScale, window.Outside, window.MarginMm, logger, window.Format, window.UpdateExisting);
            var dialog = new TaskDialog(Caption)
            {
                MainInstruction = $"Создано: {report.Created}; обновлено: {report.Updated}; пропущено: {report.Skipped}; ошибки: {report.Errors}; замечания: {report.AnnotationWarnings}.",
                MainContent = string.Join("\n", report.Lines.Take(8)),
                ExpandedContent = string.Join("\n", report.Lines.Take(100)),
                FooterText = "Контур проёма расчётный. Радиусные витражи — чертёжные схемы по оси дуги, не модельные виды. После изменения модели обновите оформление. Полный отчёт в логах."
            };
            dialog.Show();
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            logger.Error("Curtain wall elevations command failed.", ex);
            message = ex.Message;
            TaskDialog.Show(Caption, $"Не удалось выполнить команду: {ex.Message}");
            return Result.Failed;
        }
    }
}
