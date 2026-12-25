using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.PlanAnnotations;

namespace TrueBIM.App.Modules.Iszh;

internal static class PlanTools
{
    private const string Title = "Размеры на плане";

    public static Result Run(UIDocument ui, IntPtr owner)
    {
        if (ui.ActiveView is not ViewPlan { ViewType: ViewType.FloorPlan, IsTemplate: false } view || view.GenLevel == null)
            return IszhAction.Explain(Title, "Откройте план этажа в проекте.");
        var plan = new PlanContext(view, Array.Empty<ElementId>());
        using var group = new TransactionGroup(view.Document, Title);
        if (group.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("План недоступен для изменения.");
        int moved = 0;
        if (!PlanProgress.Run(owner, plan, () => moved = Automatic(plan)))
        {
            group.RollBack();
            return Result.Cancelled;
        }
        if (plan.Chains == 0 && moved == 0)
        {
            group.RollBack();
            if (plan.Existing == 0 || plan.Issues.Count != 0)
                return IszhAction.Explain(Title, plan.Issues.FirstOrDefault() ??
                    "Нет доступных привязок. Проверьте видимость осей и труб на плане.");
            return Result.Succeeded;
        }
        if (group.Assimilate() != TransactionStatus.Committed)
            throw new InvalidOperationException("Не удалось сохранить размеры.");
        ui.RefreshActiveView();
        if (plan.Issues.Count > 0)
            new TaskDialog(Title)
            {
                MainInstruction = $"Новых цепочек: {plan.Chains}. Перенесено: {moved}.",
                MainContent = $"Замечаний: {plan.Issues.Count}. {plan.Issues[0]}",
                ExpandedContent = string.Join("\n", plan.Issues.Take(50)),
                CommonButtons = TaskDialogCommonButtons.Close
            }.Show();
        return Result.Succeeded;
    }

    internal static int Outside(PlanContext plan) => new ExteriorGridDimensions(plan).Place();

    internal static int Automatic(PlanContext plan)
    {
        var moved = Outside(plan);
        var apply = new AutomaticPipeDimensions(plan);
        apply.Place();
        return moved;
    }
}
