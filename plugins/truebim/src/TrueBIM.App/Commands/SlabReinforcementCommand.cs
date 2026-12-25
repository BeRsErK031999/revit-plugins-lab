#if TRUEBIM_SLAB_OPENINGS && (REVIT2022_OR_GREATER || TRUEBIM_SLAB_LEGACY)
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.SlabReinforcement;
using TrueBIM.App.UI;

namespace TrueBIM.App.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class SlabReinforcementCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        var ui = data.Application.ActiveUIDocument;
        if (ui == null || ui.Document.IsFamilyDocument)
            return Result.Cancelled;
        try
        {
            var floor = SlabSelection.PickFloor(ui);
            var owned = SlabReinforcementService.Owned(floor);
            var manual = SlabReinforcementService.Manual(floor, new HashSet<ElementId>(owned.Select(e => e.Id)));
            int oldFrames = owned.OfType<FamilyInstance>().Count();
            var window = new SlabWindow(floor, manual.Count, oldFrames);
            if (RevitModalWindowService.ShowDialog(window, data.Application.MainWindowHandle) != true)
                return Result.Cancelled;
            var options = window.Settings!;
            var first = SlabSelection.PickEdge(ui, floor, "Укажите прямую кромку или боковую грань вдоль буквенных осей");
            Line? second = null;
            if (options.PlaceFrames && (oldFrames == 0 || options.ReplaceFrames))
                second = SlabSelection.PickEdge(ui, floor, "Укажите вторую сторону угла начала сетки каркасов вдоль цифровых осей");
            var result = SlabReinforcementService.Apply(floor, first.Direction, first, second, options);
            var report = new TaskDialog("Армирование плиты")
            {
                MainInstruction = $"Плита {floor.Id} · создано областей: {result.Areas}",
                MainContent = $"Форма 200: {result.EndBars}. Хомутов Х1: {result.Stirrups}. Коротких участков без арматуры: {result.EmptySpans}. Каркасов на плите: {result.Frames}. Заменено элементов: {result.Deleted}."};
            if (result.Warnings.Count > 0)
                report.MainContent += "\n\n" + string.Join("\n", result.Warnings);
            if (result.ReviewBars.Count > 0)
            {
                report.MainIcon = TaskDialogIcon.TaskDialogIconWarning;
                report.MainInstruction = $"Армирование плиты {floor.Id} · требуется проверка торцов";
                report.ExpandedContent = "ID фоновых стержней для проверки: " + string.Join(", ", result.ReviewBars.OrderBy(Services.RevitElementIds.GetValue));
                report.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Выделить ряды с пропущенными торцами");
            }

            if (report.Show() == TaskDialogResult.CommandLink1)
                ui.Selection.SetElementIds(result.ReviewBars);
            return Result.Succeeded;
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException)
        {
            return Result.Cancelled;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return Result.Failed;
        }
    }
}
#endif
