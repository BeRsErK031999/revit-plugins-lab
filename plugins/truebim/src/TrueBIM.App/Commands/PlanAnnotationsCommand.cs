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
            if (window.Separate && settings.Sample is { } sample)
            {
                var confirm = new TaskDialog(Title)
                {
                    MainInstruction = $"Создать независимый план по виду «{sample.Name}»?",
                    MainContent = "На новый вид перейдут все аннотации и графика образца, включая неутверждённые облака изменений. " +
                        "Revit может предупредить о повторяющихся марках. Текущий план останется без изменений.",
                    CommonButtons = TaskDialogCommonButtons.Cancel
                };
                confirm.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Создать и открыть план");
                if (confirm.Show() != TaskDialogResult.CommandLink1) return Result.Cancelled;
                using var group = new TransactionGroup(ui.Document, "Оформление нового плана");
                if (group.Start() != TransactionStatus.Started) throw new InvalidOperationException("План недоступен.");
                var copy = PlanDetails.Independent(sample);
                if (group.Assimilate() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не сохранил новый план.");
                ui.RequestViewChange(copy);
                return Result.Succeeded;
            }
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
                MainInstruction = $"Марок: {plan.Tags}    Отметок: {plan.Spots}    Цепочек: {plan.Chains}" +
                    (plan.Details > 0 ? $"    Деталей: {plan.Details}" : ""),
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
        // Keep space in the corridor and on stair landings before the wall
        // chains consume the only free positions for the level frames.
        var spots = settings.Choices.Where(c => c.Rule.Role == PlanRole.Elevation).ToList();
        if (settings.Sample == null && settings.WallChains && spots.Count > 0 && !settings.EveryFloor)
        {
            new PlanMarks(plan).Place(settings with { Choices = spots });
            settings = settings with { Choices = settings.Choices.Except(spots).ToList() };
        }
        // A shelf must be reachable from the opening. Place it after the
        // jamb dimensions but before searching for cross-wall sections.
        var holes = settings.Choices.Where(c => c.Rule.Role is PlanRole.Opening or PlanRole.SlabOpening).ToList();
        var dimensions = new PlanDimensions(plan, settings);
        void CheckNumbers()
        {
#if REVIT2022_OR_GREATER
            if (input == null && settings.Sample == null && settings.WallChains && !settings.RepeatDimensions)
                PlanInternalDimensions.Arrange(plan);
#endif
        }
        if (settings.Sample == null && settings.WallChains && holes.Count > 0)
        {
            var openings = new PlanMarks(plan);
            dimensions.Place(input,
                () => openings.Place(settings with { Choices = holes }));
            CheckNumbers();
            openings.ClearOpeningLines();
            settings = settings with { Choices = settings.Choices.Except(holes).ToList() };
        }
        else
        {
            dimensions.Place(input);
            CheckNumbers();
        }
        new PlanMarks(plan).Place(settings);
        if (transaction.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit откатил изменения плана.");
        if (input == null) dimensions.CheckTightRows();
        plan.CheckResult();
    }
}
