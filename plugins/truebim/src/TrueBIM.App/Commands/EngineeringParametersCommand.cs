using System.IO;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.BimTools.Common.Services.Storage;
using TrueBIM.App.Modules.EngineeringParameters;
using TrueBIM.App.Services.Logging;
using TrueBIM.App.UI;

namespace TrueBIM.App.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class EngineeringParametersCommand : IExternalCommand
{
    private const string Title = "ИОС · Заполнение параметров";

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var app = commandData.Application;
        UIDocument? ui = app.ActiveUIDocument;
        if (ui == null || ui.Document.IsFamilyDocument)
        {
            TaskDialog.Show(Title, "Откройте проект Revit.");
            return Result.Cancelled;
        }

        var logger = new FileTrueBimLogger(new TrueBimLogPaths());
        try
        {
            Document doc = ui.Document;
            var selection = ui.Selection.GetElementIds();
            var storage = new JsonSettingsStorage(logger);
            string path = JsonSettingsStorage.CreateDefaultSettingsPath("EngineeringParameters", doc.ProjectInformation.UniqueId + ".json");
            var window = new EngineeringFillWindow(SizeTarget.List(doc), storage.LoadOrDefault(path, () => ""), selection.Count);
            if (RevitModalWindowService.ShowDialog(window, app.MainWindowHandle) != true) return Result.Cancelled;
            var scope = EngineeringScope.Collect(doc, window.Scope, selection, ui.ActiveView);
            if (scope.Count == 0)
            {
                TaskDialog.Show(Title, "В выбранной области нет подходящих элементов.");
                return Result.Cancelled;
            }

            var fill = new EngineeringFill(window.Options);
            fill.Apply(doc, scope);
            if (window.Options.Size is { } size)
            {
                try { storage.Save(path, size.Key); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { logger.Warning("Не удалось запомнить параметр размера: " + ex.Message); }
            }

            using var report = new TaskDialog(Title)
            {
                Id = "TrueBIM_EngineeringParameters_Report",
                MainInstruction = $"Обновлено параметров — {fill.Updated}",
                MainContent = $"Совпадало — {fill.Matching}\nПредупреждений — {fill.Warnings.Values.Sum(ids => ids.Count)}",
                CommonButtons = TaskDialogCommonButtons.Close
            };
            if (fill.Warnings.Count > 0)
                report.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Показать предупреждения и ID");
            if (report.Show() == TaskDialogResult.CommandLink1)
                RevitModalWindowService.ShowDialog(new EngineeringWarningsWindow(fill.Warnings), app.MainWindowHandle);
            return Result.Succeeded;
        }
        catch (Exception error)
        {
            logger.Error("Engineering parameter fill failed.", error);
            message = error.Message;
            return Result.Failed;
        }
    }
}
