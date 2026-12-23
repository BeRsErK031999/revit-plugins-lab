using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using TrueBIM.App.Commands;
using TrueBIM.App.Modules.SelectionBox;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.Iszh;

internal static class PipeClashes
{
    private const string Title = "Просмотр коллизий";

    public static Result Run(ExternalCommandData data, UIDocument ui, ref string message, ElementSet elements)
    {
        var pipes = ui.Selection.GetElementIds().Select(ui.Document.GetElement).OfType<Pipe>().ToList();
        var dialog = new TaskDialog(Title)
        {
            MainInstruction = "Выберите источник коллизий",
            MainContent = "Для локальной проверки предварительно выделите трубы на виде. Проверяются пересечения с трубами, " +
                "воздуховодами, лотками, стенами, перекрытиями и несущими конструкциями текущей модели. Связи и изоляция исключены.",
            CommonButtons = TaskDialogCommonButtons.Cancel
        };
        if (pipes.Count > 0) dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, $"Проверить трубы на виде ({pipes.Count})");
        dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Открыть отчёт коллизий XML");
        switch (dialog.Show())
        {
            case TaskDialogResult.CommandLink2: return new ClashReportCommand().Execute(data, ref message, elements);
            case TaskDialogResult.CommandLink1: break;
            default: return Result.Cancelled;
        }

        var pairs = new List<(ElementId Pipe, ElementId Other)>();
        if (!WorkProgress.Run(data.Application.MainWindowHandle, Title,
            report => pairs = Find(ui.ActiveView, pipes, report))) return Result.Cancelled;
        if (pairs.Count == 0)
        {
            TaskDialog.Show(Title, "Пересечений по выбранным категориям на активном виде не найдено.");
            return Result.Succeeded;
        }
        var result = new TaskDialog(Title)
        {
            MainInstruction = $"Пересечений на виде: {pairs.Count}",
            MainContent = "Проверьте пары элементов. Проектные проходки также могут попасть в список. " +
                "В подробностях указаны ID первых 100 пар.",
            ExpandedContent = string.Join("\n", pairs.Take(100).Select(p => $"Труба {p.Pipe} ↔ {p.Other}")),
            CommonButtons = TaskDialogCommonButtons.Cancel
        };
        result.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Выделить все пары на текущем виде");
        result.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Показать первую пару в 3D с рамкой");
        var choice = result.Show();
        if (choice == TaskDialogResult.CommandLink1)
            ui.Selection.SetElementIds(pairs.SelectMany(p => new[] { p.Pipe, p.Other }).Distinct().ToList());
        else if (choice == TaskDialogResult.CommandLink2)
        {
            ui.Selection.SetElementIds(new[] { pairs[0].Pipe, pairs[0].Other });
            SelectionBoxRequest.Start(data.Application);
        }
        else return Result.Cancelled;
        return Result.Succeeded;
    }

    internal static List<(ElementId Pipe, ElementId Other)> Find(View view, List<Pipe> pipes, Action<string> report)
    {
        var categories = new ElementMulticategoryFilter(new List<BuiltInCategory>
        {
            BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_CableTray,
            BuiltInCategory.OST_Walls, BuiltInCategory.OST_Floors, BuiltInCategory.OST_StructuralFraming,
            BuiltInCategory.OST_StructuralColumns
        });
        var result = new List<(ElementId, ElementId)>();
        var seen = new HashSet<(long, long)>();
        var visible = new HashSet<ElementId>(new FilteredElementCollector(view.Document, view.Id)
            .OfClass(typeof(Pipe)).ToElementIds());
        int count = 0;
        foreach (var pipe in pipes)
        {
            report($"Проверка трубы {pipe.Id} · {++count} из {pipes.Count}");
            if (!visible.Contains(pipe.Id) || pipe.get_BoundingBox(null) is not { } box)
                throw new InvalidOperationException($"Труба {pipe.Id} недоступна на виде. Выберите видимые трубы.");
            var bounds = new BoundingBoxIntersectsFilter(new Outline(box.Min, box.Max));
            var hits = new FilteredElementCollector(view.Document, view.Id).WhereElementIsNotElementType()
                .WherePasses(categories).WherePasses(bounds).WherePasses(new ElementIntersectsElementFilter(pipe));
            var a = RevitElementIds.GetValue(pipe.Id);
            foreach (var hit in hits)
            {
                var b = RevitElementIds.GetValue(hit.Id);
                if (a != b && seen.Add((Math.Min(a, b), Math.Max(a, b)))) result.Add((pipe.Id, hit.Id));
            }
        }
        return result;
    }
}
