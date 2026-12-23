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
            if (ui is null || ui.Document.IsFamilyDocument)
            {
                TaskDialog.Show(Caption, "Откройте редактируемый проект Revit.");
                return Result.Cancelled;
            }
            Document doc = ui.Document;
            var selected = ui.Selection.GetElementIds();
            var dimensions = selected.Select(doc.GetElement).OfType<Dimension>().ToList();
            if (dimensions.Count > 0 && dimensions.Count == selected.Count &&
                TaskDialog.Show(Caption, "Показать диагностику привязок выбранных размеров без изменения проекта?",
                    TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No) == TaskDialogResult.Yes)
            {
                CurtainSample.Show(dimensions, commandData.Application.MainWindowHandle);
                return Result.Cancelled;
            }
            if (doc.IsReadOnly)
            {
                TaskDialog.Show(Caption, "Проект доступен только для чтения.");
                return Result.Cancelled;
            }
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
            var window = new CurtainWindow(rows, types, dimTypes, textTypes, CurtainService.FolderParameters(doc), CurtainPreferences.PathFor(doc.PathName), CurtainService.Levels(doc, rows));
            new WindowInteropHelper(window).Owner = commandData.Application.MainWindowHandle;
            if (window.ShowDialog() != true) return Result.Cancelled;
            var samples = window.Format.Doors ? CurtainSample.Choose(doc, commandData.Application.MainWindowHandle) : new List<CurtainSample>();
            if (samples == null) return Result.Cancelled;
            window.SavePreferences();
            var report = CurtainService.Create(doc, window.SelectedRows, window.SectionTypeId,
                window.ViewScale, window.Outside, window.MarginMm, logger, window.Format, samples, window.UpdateExisting, window.FolderParameterId, window.FolderValue);
            var dialog = new TaskDialog(Caption)
            {
                MainInstruction = report.Totals.Summary,
                MainContent = report.Totals.Annotation + $"\nВремя обработки: {report.Elapsed.TotalSeconds:0.0} с.\n" + string.Join("\n", report.Lines.Take(8).Select(CurtainReleaseRules.Explain)),
                ExpandedContent = string.Join("\n", report.Lines.Take(100).Select(CurtainReleaseRules.Explain)),
                FooterText = "Контур проёма расчётный. После изменения модели обновите оформление. Радиусные витражи оформляются вручную. " +
                    (report.LogFailed ? "Не удалось записать журнал." : "Полный отчёт в журнале.")
            };
            dialog.Show();
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            message = CurtainReleaseRules.Explain(ex.Message);
            try { logger.Error("Curtain wall elevations command failed.", ex); }
            catch (Exception io) when (io is System.IO.IOException or UnauthorizedAccessException)
            { message += " Не удалось записать журнал."; }
            TaskDialog.Show(Caption, $"Не удалось выполнить команду: {message}");
            return Result.Failed;
        }
    }
}
