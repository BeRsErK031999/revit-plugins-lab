using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using TrueBIM.App.Modules.BimTools.LinkedElementId;
using TrueBIM.App.Services;
using TrueBIM.App.Services.Logging;
using TrueBIM.App.UI;

namespace TrueBIM.App.Commands;

[Transaction(TransactionMode.ReadOnly)]
public sealed class LinkedElementIdCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        UIDocument? uiDocument = commandData.Application.ActiveUIDocument;
        if (uiDocument is null || uiDocument.Document.IsFamilyDocument)
        {
            TaskDialog.Show(LinkedElementIdWindow.Caption, "Откройте проект с загруженной RVT-связью.");
            return Result.Cancelled;
        }

        try
        {
            Reference reference = uiDocument.Selection.PickObject(
                ObjectType.LinkedElement, "Выберите элемент в RVT-связи. Esc — отмена.");
            long? id = ResolveId(uiDocument.Document, reference);
            if (id is null)
            {
                TaskDialog.Show(LinkedElementIdWindow.Caption,
                    "Не удалось получить ID. Выберите элемент в загруженной RVT-связи первого уровня.");
                return Result.Cancelled;
            }

            var window = new LinkedElementIdWindow(id.Value, System.Windows.Clipboard.SetText);
            RevitModalWindowService.ShowDialog(window, commandData.Application.MainWindowHandle);
            return Result.Succeeded;
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException)
        {
            return Result.Cancelled;
        }
        catch (Exception exception)
        {
            new FileTrueBimLogger(new TrueBimLogPaths()).Error("Reading linked element ID failed.", exception);
            message = "Не удалось показать ID элемента из связи. " + exception.Message;
            return Result.Failed;
        }
    }

    internal static long? ResolveId(Document host, Reference reference)
    {
        // ElementId belongs to the link instance in the host. Only LinkedElementId identifies the picked element.
        if (reference.LinkedElementId == ElementId.InvalidElementId ||
            host.GetElement(reference.ElementId) is not RevitLinkInstance link)
            return null;

        Element? element = link.GetLinkDocument()?.GetElement(reference.LinkedElementId);
        return element is null or RevitLinkInstance ? null : RevitElementIds.GetValue(element.Id);
    }
}
