using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using TrueBIM.App.Modules.PlanAnnotations;

namespace TrueBIM.App.Modules.Iszh;

internal static class PlanTools
{
    private sealed class Pick<T>(Func<Element, bool> allow) : ISelectionFilter where T : Element
    {
        public bool AllowElement(Element e) => e is T && allow(e);
        public bool AllowReference(Reference r, XYZ p) => false;
    }

    public static Result Run(UIDocument ui, IntPtr owner, bool pipes)
    {
        string title = pipes ? "Размеры на плане" : "Наружные размеры на плане";
        if (ui.ActiveView is not ViewPlan { ViewType: ViewType.FloorPlan, IsTemplate: false } view || view.GenLevel == null)
            return IszhAction.Explain(title, "Откройте план этажа в проекте.");
        var doc = ui.Document;
        var ids = ui.Selection.GetElementIds();
        var plan = new PlanContext(view, ids);
        bool Allowed(Element e) => PipeWitness.Supports(e) || e is Group || e is RevitLinkInstance link && plan.Links.Any(l => l.Id == link.Id);
        var selected = ids.Select(doc.GetElement).Where(Allowed).ToList();
        IList<Reference> linked = new List<Reference>();
        var axes = plan.Visible.OfType<Grid>().Where(g => g.Curve is Line).ToList();
        Grid? grid = null;
        XYZ? position = null;
        if (pipes)
        {
            if (selected.Count == 0)
                selected = ui.Selection.PickObjects(ObjectType.Element, new Pick<Element>(Allowed), "Выберите элементы ВК, группы или связи с трубами и нажмите «Готово»")
                    .Select(r => doc.GetElement(r.ElementId)).Where(Allowed).ToList();
            if (selected.Count == 0) return Result.Cancelled;
            var links = selected.OfType<RevitLinkInstance>().ToList();
            if (links.Count > 0)
                linked = ui.Selection.PickObjects(ObjectType.LinkedElement, new LinkedPipeFilter(links),
                    "Укажите трубы в выбранных связях, затем нажмите «Готово»");
            var picked = ui.Selection.PickObject(ObjectType.Element, new Pick<Grid>(e => ((Grid)e).Curve is Line), "Укажите прямую ось для привязки");
            grid = axes.FirstOrDefault(g => g.Id == picked.ElementId);
            if (grid == null) return IszhAction.Explain(title, "Выберите прямую видимую ось основной модели.");
            position = ui.Selection.PickPoint("Укажите место размерной линии");
        }
        else if (axes.Count < 2)
            return IszhAction.Explain(title, "Нужны хотя бы две параллельные прямые оси в текущей модели.");

        return IszhAction.Preview(ui, title, () =>
        {
            int moved = 0;
            if (!PlanProgress.Run(owner, plan, () =>
            {
                if (grid == null) moved = Outside(plan);
                else new PipeDimensions(plan, grid, position!).Create(selected, ChooseEnd, linked,
                    (caption, options, many) => PipeSourceDialog.Pick(owner, caption, options, many));
            })) return false;
            ui.RefreshActiveView();
            var info = $"Уже есть: {plan.Existing}. Замечаний: {plan.Issues.Count}.";
            var notes = string.Join("\n", plan.Issues.Take(70));
            if (pipes && plan.Issues.Count != 0) info += "\n" + string.Join("\n", plan.Issues.Take(3));
            if (plan.Chains == 0 && moved == 0)
            {
                new TaskDialog(title) { MainInstruction = "Новых цепочек нет", MainContent = info +
                    "\nПроверьте видимость и привязки.", ExpandedContent = notes }.Show();
                return false;
            }
            var changes = moved == 0 ? "" : $" Возвращено внутрь осей: {moved}.";
            return IszhAction.Confirm(title, $"Создано цепочек: {plan.Chains}.{changes} Оставить размеры?",
                info + "\nПроверьте положение и значения. Отмена уберёт этот результат.", "Оставить размеры", notes);
        });
    }

    internal static int Outside(PlanContext plan) => new ExteriorGridDimensions(plan).Place();

    private static int ChooseEnd(Pipe pipe, double first, double second)
    {
        var line = ((LocationCurve)pipe.Location).Curve;
        string End(int i, double offset) =>
            $"Конец {i + 1} · от оси {Math.Abs(offset) * 304.8:0.##} мм · Z {line.GetEndPoint(i).Z * 304.8:0.##} мм";
        var dialog = new TaskDialog("Размеры на плане")
        {
            MainInstruction = $"Какой конец трубы {pipe.Id} привязать к оси?",
            MainContent = "Расстояния на плане различаются. Z указана от внутреннего начала координат.",
            CommonButtons = TaskDialogCommonButtons.Cancel
        };
        dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, End(0, first));
        dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, End(1, second));
        return dialog.Show() switch
        {
            TaskDialogResult.CommandLink1 => 0,
            TaskDialogResult.CommandLink2 => 1,
            _ => throw new OperationCanceledException()
        };
    }
}
