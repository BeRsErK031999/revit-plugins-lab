using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.Acoustics;
using TrueBIM.App.Services;
using TrueBIM.App.Services.Logging;
using TrueBIM.App.UI;

namespace TrueBIM.App.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class AcousticsCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var ui = commandData.Application.ActiveUIDocument;
        if (ui == null || ui.Document.IsFamilyDocument)
        {
            TaskDialog.Show("Звукоизоляция", "Откройте проект с помещениями или связями АР.");
            return Result.Cancelled;
        }
        try
        {
            var window = new AcousticWindow(
                (library, progress) => new ModelReader(progress).Scan(ui.Document, library),
                (study, results, progress) => ResultViews.Create(ui, study, results, progress));
            RevitModalWindowService.ShowDialog(window, commandData.Application.MainWindowHandle);
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            new FileTrueBimLogger(new TrueBimLogPaths()).Error("Acoustic analysis failed.", ex);
            message = ex.Message;
            return Result.Failed;
        }
    }
}
