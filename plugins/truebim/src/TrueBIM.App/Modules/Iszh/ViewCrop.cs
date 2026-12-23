using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace TrueBIM.App.Modules.Iszh;

internal static class ViewCrop
{
    private const string Title = "Обрезка вида";

    public static Result Run(UIDocument ui)
    {
        var view = ui.ActiveView;
        if (view is not (ViewPlan or ViewSection) || view.IsTemplate || view.CropBox == null)
            return IszhAction.Explain(Title, "Откройте план, разрез или фасад и обведите нужный фрагмент.");
        var manager = view.GetCropRegionShapeManager();
        if (manager.ShapeSet || manager.Split)
            return IszhAction.Explain(Title, "Фигурная или разделённая область обрезки сохранена. Выберите прямоугольный вид.");
        if (view.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP)?.AsElementId() is { } scope &&
            scope != ElementId.InvalidElementId)
            return IszhAction.Explain(Title, "Границы задаёт область видимости. Её привязка сохранена.");

        var box = ui.Selection.PickBox(PickBoxStyle.Crossing, "Обведите нужную часть вида. Esc — отмена");
        return IszhAction.Preview(ui, Title, () =>
        {
            IszhAction.Write(ui.Document, Title, () => Apply(view, box.Min, box.Max));
            ui.RefreshActiveView();
            return IszhAction.Confirm(Title, "Оставить новые границы?", "Проверьте вид «" + view.Name +
                "». Отмена вернёт исходную обрезку.", "Оставить обрезку");
        });
    }

    internal static void Apply(View view, XYZ first, XYZ second)
    {
        var crop = view.CropBox;
        var inverse = crop.Transform.Inverse;
        var a = inverse.OfPoint(first);
        var b = inverse.OfPoint(second);
        var low = new XYZ(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), crop.Min.Z);
        var high = new XYZ(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), crop.Max.Z);
        if (Math.Min(high.X - low.X, high.Y - low.Y) <= view.Document.Application.ShortCurveTolerance)
            throw new InvalidOperationException("Рамка слишком мала. Обведите участок ещё раз.");
        crop.Min = low;
        crop.Max = high;
        view.CropBoxActive = true;
        view.CropBox = crop;
        view.Document.Regenerate();
        var actual = view.CropBox;
        if (!view.CropBoxActive || !actual.Min.IsAlmostEqualTo(low, 1e-6) || !actual.Max.IsAlmostEqualTo(high, 1e-6))
            throw new InvalidOperationException("Revit не принял границы. Проверьте шаблон и настройки вида.");
    }
}
