using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.Iszh;

namespace TrueBIM.App.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class IszhBatchSheetsCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        if (!IszhAction.Project(data, out var ui)) return Result.Cancelled;
        try { return BatchSheets.Run(ui, data.Application.MainWindowHandle); }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
        catch (Exception ex) { message = "Дубликатор листов · " + ex.Message; return Result.Failed; }
    }
}

[Transaction(TransactionMode.Manual)]
public sealed class IszhPipePlanCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        if (!IszhAction.Project(data, out var ui)) return Result.Cancelled;
        return IszhAction.RunLogged("Оформление труб", ui, data.Application.MainWindowHandle,
            PipeAnnotationDialog.Run, ref message);
    }
}

[Transaction(TransactionMode.Manual)]
public sealed class IszhCropViewCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        if (!IszhAction.Project(data, out var ui)) return Result.Cancelled;
        try { return ViewCrop.Run(ui); }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
        catch (Exception ex) { message = "Обрезка вида · " + ex.Message; return Result.Failed; }
    }
}

[Transaction(TransactionMode.Manual)]
public sealed class IszhPipeDimensionsCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        if (!IszhAction.Project(data, out var ui)) return Result.Cancelled;
        try { return PlanTools.Run(ui, data.Application.MainWindowHandle); }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
        catch (Exception ex) { message = "Размеры на плане · " + ex.Message; return Result.Failed; }
    }
}

// Revit 2023 rejects ViewSchedule.GetTableData in ReadOnly mode even for
// reading displayed cells. The export itself opens no model transaction.
[Transaction(TransactionMode.Manual)]
public sealed class IszhScheduleExcelCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        if (!IszhAction.Project(data, out var ui)) return Result.Cancelled;
        return IszhAction.RunLogged("Экспорт в Excel", ui, data.Application.MainWindowHandle,
            ScheduleExcel.Run, ref message);
    }
}

[Transaction(TransactionMode.Manual)]
public sealed class IszhPipeClashesCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        if (!IszhAction.Project(data, out var ui)) return Result.Cancelled;
        try { return PipeClashes.Run(data, ui, ref message, elements); }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
        catch (Exception ex) { message = "Просмотр коллизий · " + ex.Message; return Result.Failed; }
    }
}

[Transaction(TransactionMode.Manual)]
public sealed class IszhSheetExportCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        if (!IszhAction.Project(data, out var ui)) return Result.Cancelled;
        try { return SheetExport.Run(data, ui, ref message, elements); }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
        catch (Exception ex) { message = "Экспорт листов · " + ex.Message; return Result.Failed; }
    }
}
