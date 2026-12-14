using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.PlanAnnotations;

namespace TrueBIM.App.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class PlanAnnotationsCommand : IExternalCommand
{
    private const string Title = "Оформление планов";

    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        var ui = data.Application.ActiveUIDocument;
        if (ui?.ActiveView is not ViewPlan { ViewType: ViewType.FloorPlan, IsTemplate: false } view ||
            ui.Document.IsFamilyDocument || view.GenLevel == null)
        {
            TaskDialog.Show(Title, "Откройте план этажа в проекте.");
            return Result.Cancelled;
        }
        try
        {
            var plan = new PlanContext(view, ui.Selection.GetElementIds());
            var window = new PlanWindow(plan);
            new WindowInteropHelper(window).Owner = data.Application.MainWindowHandle;
            if (window.ShowDialog() != true || window.Settings is not { } settings) return Result.Cancelled;
            var input = settings.PickChain ? ChainInput.Pick(plan, ui.Selection) : null;

            using var preview = new TransactionGroup(ui.Document, Title);
            if (preview.Start() != TransactionStatus.Started) throw new InvalidOperationException("Не удалось начать просмотр.");
            if (!PlanProgress.Run(data.Application.MainWindowHandle, plan, () => Apply(plan, settings, input)))
            {
                preview.RollBack();
                return Result.Cancelled;
            }
            ui.RefreshActiveView();
            var dialog = new TaskDialog(Title)
            {
                MainInstruction = $"Марок: {plan.Tags}    Отметок: {plan.Spots}    Цепочек: {plan.Chains}",
                MainContent = $"Уже есть на плане: {plan.Existing}. Замечаний: {plan.Issues.Count}." +
                    (plan.Created == 0 ? "\nПроверьте область работы, типы марок и фильтры." :
                     "\nПроверьте расположение, значения и привязки на плане. Отмена уберёт всё созданное за этот запуск."),
                ExpandedContent = string.Join("\n", plan.Issues.Take(100)) +
                    (plan.Issues.Count > 100 ? "\nПоказаны первые 100 замечаний." : ""),
                CommonButtons = TaskDialogCommonButtons.Cancel
            };
            if (plan.Created > 0) dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Оставить оформление");
            if (dialog.Show() != TaskDialogResult.CommandLink1)
            {
                preview.RollBack();
                return Result.Cancelled;
            }
            if (preview.Assimilate() != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit не сохранил оформление.");
            return Result.Succeeded;
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
        catch (Exception ex)
        {
            message = $"{Title} · {ex.Message}";
            return Result.Failed;
        }
    }

    internal static void Apply(PlanContext plan, PlanSettings settings, ChainInput? input)
    {
        using var transaction = new Transaction(plan.Document, Title);
        if (transaction.Start() != TransactionStatus.Started) throw new InvalidOperationException("План недоступен для изменения.");
        new PlanDimensions(plan, settings).Place(input);
        new PlanMarks(plan).Place(settings);
        if (transaction.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit откатил изменения плана.");
        plan.CheckResult();
    }
}
