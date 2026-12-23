using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using TrueBIM.App.Commands;
using TrueBIM.App.Modules.PlanAnnotations;

namespace TrueBIM.App.Modules.Iszh;

internal static class PlanTools
{
    private sealed class Pick<T> : ISelectionFilter where T : Element
    {
        public bool AllowElement(Element e) => e is T;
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
        var selected = ids.Select(doc.GetElement).OfType<Pipe>().ToList();
        var axes = plan.Visible.OfType<Grid>().Where(g => g.Curve is Line).ToList();
        Grid? grid = null;
        XYZ? position = null;
        if (pipes)
        {
            if (selected.Count == 0)
                selected = ui.Selection.PickObjects(ObjectType.Element, new Pick<Pipe>(), "Выберите трубы и нажмите «Готово»")
                    .Select(r => doc.GetElement(r.ElementId)).OfType<Pipe>().ToList();
            if (selected.Count == 0) return Result.Cancelled;
            var picked = ui.Selection.PickObject(ObjectType.Element, new Pick<Grid>(), "Укажите прямую ось параллельно трубам");
            grid = axes.FirstOrDefault(g => g.Id == picked.ElementId);
            if (grid == null) return IszhAction.Explain(title, "Выберите прямую видимую ось основной модели.");
            position = ui.Selection.PickPoint("Укажите место размерной линии");
        }
        else if (axes.Count < 2)
            return IszhAction.Explain(title, "Нужны хотя бы две параллельные прямые оси в текущей модели.");

        return IszhAction.Preview(ui, title, () =>
        {
            if (!PlanProgress.Run(owner, plan, () =>
            {
                if (grid == null) Outside(plan);
                else PipeChain(plan, selected, grid, position!);
            })) return false;
            ui.RefreshActiveView();
            var info = $"Уже есть: {plan.Existing}. Замечаний: {plan.Issues.Count}.";
            var notes = string.Join("\n", plan.Issues.Take(70));
            if (plan.Chains == 0)
            {
                new TaskDialog(title) { MainInstruction = "Новых цепочек нет", MainContent = info +
                    "\nПроверьте видимость, параллельность и привязки.", ExpandedContent = notes }.Show();
                return false;
            }
            return IszhAction.Confirm(title, $"Создано цепочек: {plan.Chains}. Оставить размеры?",
                info + "\nПроверьте положение и значения. Отмена уберёт этот результат.", "Оставить размеры", notes);
        });
    }

    internal static void Outside(PlanContext plan) =>
        PlanAnnotationsCommand.Apply(plan, new PlanSettings([], "", false, true, false, false, null,
            10, 6, null, false, false, ""), null);

    internal static void PipeChain(PlanContext plan, List<Pipe> pipes, Grid grid, XYZ point)
    {
        var doc = plan.Document;
        var view = plan.View;
        var direction = ((Line)grid.Curve).Direction;
        var normal = view.ViewDirection.CrossProduct(direction).Normalize();
        var origin = grid.Curve.GetEndPoint(0);
        var visible = new HashSet<ElementId>(new FilteredElementCollector(doc, view.Id)
            .OfClass(typeof(Pipe)).ToElementIds());
        var used = new HashSet<ElementId>();
        foreach (var dim in plan.Dimensions.Where(d => d is not SpotDimension && d.Curve is Line))
        {
            var refs = dim.References.Cast<Reference>().Select(r => r.ElementId).ToArray();
            if (refs.Contains(grid.Id)) used.UnionWith(refs);
        }
        var values = new List<(double Distance, Element Target)> { (0, grid) };
        foreach (var pipe in pipes)
        {
            plan.Progress?.Invoke($"Проверка трубы {pipe.Id}");
            if (!visible.Contains(pipe.Id) || pipe.Location is not LocationCurve { Curve: Line line } ||
                !Parallel(line.Direction.DotProduct(direction)))
            {
                plan.Issues.Add($"Труба {pipe.Id} недоступна на виде или не параллельна оси.");
                continue;
            }
            double distance = (line.GetEndPoint(0) - origin).DotProduct(normal);
            if (used.Contains(pipe.Id)) { plan.Existing++; continue; }
            if (values.Any(v => Math.Abs(v.Distance - distance) <= 0.5 / 304.8))
            {
                plan.Issues.Add($"Труба {pipe.Id} совпадает с другой привязкой.");
                continue;
            }
            values.Add((distance, pipe));
        }
        if (values.Count < 2) return;
        var ordered = values.OrderBy(v => v.Distance).ToList();
        var basePoint = point - normal * (point - origin).DotProduct(normal);
        var dimensionLine = Line.CreateBound(basePoint + normal * ordered.First().Distance, basePoint + normal * ordered.Last().Distance);
        IszhAction.Write(doc, "Привязки труб", () =>
        {
            if (plan.TryCreate($"Цепочка от оси {grid.Name}", () =>
            {
                var references = new ReferenceArray();
                foreach (var pair in ordered) references.Append(new Reference(pair.Target));
                var dimension = doc.Create.NewDimension(view, dimensionLine, references);
                doc.Regenerate();
                if (dimension == null) throw new InvalidOperationException("Revit не принял ссылки на трубы.");
                var actual = dimension.NumberOfSegments == 0 ? new[] { dimension.Value } :
                    dimension.Segments.Cast<DimensionSegment>().Select(s => s.Value).ToArray();
                var expected = ordered.Zip(ordered.Skip(1), (a, b) => b.Distance - a.Distance).ToArray();
                if (actual.Length != expected.Length || !(actual.Zip(expected, PlanLayout.Matches).All(ok => ok) ||
                    actual.Reverse().Zip(expected, PlanLayout.Matches).All(ok => ok)))
                    throw new InvalidOperationException("Размер не совпал с расстоянием между осями.");
            })) plan.Chains++;
        });
        plan.CheckResult();
    }

    private static bool Parallel(double cosine) => Math.Abs(cosine) >= 1 - 1e-10;
}
