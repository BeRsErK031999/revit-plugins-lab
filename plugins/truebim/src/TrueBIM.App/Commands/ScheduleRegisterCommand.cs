using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.BimTools.ScheduleRegister.Models;
using TrueBIM.App.Modules.BimTools.ScheduleRegister.Revit;
using TrueBIM.App.Modules.BimTools.ScheduleRegister.Services;
using TrueBIM.App.Modules.BimTools.ScheduleRegister.UI;
using TrueBIM.App.Services;
using TrueBIM.App.Services.Logging;
using TrueBIM.App.UI;

namespace TrueBIM.App.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class ScheduleRegisterCommand : IExternalCommand
{
    private const string DialogTitle = "Ведомость спецификаций";

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        FileTrueBimLogger logger = new(new TrueBimLogPaths());
        try
        {
            UIDocument? uiDocument = commandData.Application.ActiveUIDocument;
            if (uiDocument is null)
            {
                TaskDialog.Show(DialogTitle, "Откройте проект Revit перед запуском команды.");
                return Result.Succeeded;
            }

            Document document = uiDocument.Document;
            ElementId[] selectedElementIds = uiDocument.Selection.GetElementIds().ToArray();
            ScheduleRegisterSettingsStorage settingsStorage = ScheduleRegisterSettingsStorage.ForRevitVersion(
                commandData.Application.Application.VersionNumber,
                logger);
            ScheduleRegisterTemplateInspector inspector = new(new ScheduleRegisterTemplateValidator());
            ScheduleRegisterTemplateInspection inspection = inspector.Inspect(document);
            SchedulePlacementCollector collector = new();
            IReadOnlyList<ScheduleRegisterTarget> targets = inspector.FindTargets(document, logger);
            HashSet<long> registerIds = targets.Select(target => target.ScheduleId!.Value).ToHashSet();
            IReadOnlyList<ScheduleRegisterSheetOption> sheetOptions = new ScheduleRegisterSheetCatalogService()
                .Collect(document, selectedElementIds, registerIds);

            logger.Info(
                $"Schedule Register window opening. Document='{document.Title}'; "
                + $"AvailableSheets={sheetOptions.Count}; SelectedSheets={sheetOptions.Count(sheet => sheet.IsSelected)}; "
                + $"TemplateExists={inspection.Exists}; TemplateValid={inspection.IsValid}; "
                + $"TemplateCanRepairLocally={inspection.CanRepairLocally}.");

            ScheduleRegisterWindow window = new(
                settingsStorage,
                collector.CollectParameterNames(document),
                inspection,
                sheetOptions,
                targets,
                RevitElementIds.GetValue(uiDocument.ActiveView.Id));
            if (RevitModalWindowService.ShowDialog(
                    window,
                    commandData.Application.MainWindowHandle) != true)
            {
                logger.Info("Schedule Register canceled in the sheet-selection window.");
                return Result.Cancelled;
            }

            ElementId[] selectedSheetIds = window.SelectedSheetIds
                .Select(RevitElementIds.Create)
                .ToArray();
            ScheduleRegisterSettings settings = settingsStorage.Load();
            IReadOnlyList<string> settingsIssues = ScheduleRegisterSettingsStorage.Validate(settings);
            if (settingsIssues.Count > 0)
            {
                ShowSettingsError(settingsIssues);
                return Result.Succeeded;
            }

            ScheduleRegisterCollectionResult collection = collector.Collect(
                document,
                selectedSheetIds,
                settings,
                registerIds);
            ScheduleRegisterAggregationResult aggregation = new ScheduleRegisterAggregationService()
                .Aggregate(collection.Placements);
            logger.Info(
                $"Schedule Register collected placements. Sheets={selectedSheetIds.Length}; "
                + $"Placements={collection.Placements.Count}; Excluded={collection.ExcludedByFilterCount}; "
                + $"Rows={aggregation.Rows.Count}; "
                + $"Warnings={collection.Warnings.Count + aggregation.Warnings.Count}.");
            if (aggregation.Rows.Count == 0)
            {
                ShowEmptyResult(selectedSheetIds.Length, collection.ExcludedByFilterCount);
                return Result.Succeeded;
            }

            string[] warnings = collection.Warnings
                .Concat(aggregation.Warnings)
                .Distinct()
                .ToArray();
            ScheduleRegisterWriter writer = new(inspector, logger);
            ScheduleRegisterCreationResult result;
            if (window.UpdateTargetId is long targetId)
            {
                if (!registerIds.Contains(targetId)
                    || document.GetElement(RevitElementIds.Create(targetId)) is not ViewSchedule target)
                {
                    throw new InvalidOperationException("Выбранная ведомость недоступна.");
                }

                var rows = ConfirmUpdate(target, aggregation.Rows, selectedSheetIds.Length);
                if (rows is null)
                {
                    return Result.Cancelled;
                }

                result = writer.Update(document, target, rows, warnings);
            }
            else
            {
                inspection = inspector.Inspect(document);
                PrepareTemplate(
                    commandData.Application.Application,
                    uiDocument,
                    document,
                    selectedSheetIds,
                    settings,
                    inspection,
                    inspector,
                    logger);
                inspection = inspector.Inspect(document);
                if (!inspection.IsValid)
                {
                    throw new InvalidOperationException(
                        "Подготовленный шаблон не прошёл контрольную проверку: "
                        + string.Join(" ", inspection.Validation.Issues));
                }

                ViewSchedule template = inspector.FindTemplate(document)
                                        ?? throw new InvalidOperationException("Проверенный шаблон не найден перед копированием.");
                result = writer.Create(document, template, aggregation.Rows, warnings);
            }
            ViewSchedule? resultSchedule = document.GetElement(
                RevitElementIds.Create(result.ScheduleId)) as ViewSchedule;
            if (resultSchedule is not null && uiDocument.ActiveView.Id != resultSchedule.Id)
            {
                uiDocument.ActiveView = resultSchedule;
            }

            logger.Info(
                $"Schedule Register completed. ScheduleId={result.ScheduleId}; "
                + $"Name='{result.ScheduleName}'; Rows={result.RowCount}; Warnings={result.Warnings.Count}.");
            ShowCompletion(result, selectedSheetIds.Length, collection.ExcludedByFilterCount, window.UpdateTargetId.HasValue);
            return Result.Succeeded;
        }
        catch (OperationCanceledException)
        {
            logger.Info("Schedule Register canceled by the user.");
            return Result.Cancelled;
        }
        catch (Exception exception)
        {
            logger.Error("Schedule Register failed.", exception);
            message = exception.Message;
            TaskDialog dialog = new(DialogTitle)
            {
                TitleAutoPrefix = false,
                MainInstruction = "Не удалось сформировать ведомость спецификаций.",
                MainContent = "Изменения отменены. Подробности сохранены в логах TrueBIM.",
                ExpandedContent = exception.Message,
                CommonButtons = TaskDialogCommonButtons.Close
            };
            dialog.Show();
            return Result.Failed;
        }
    }

    private static void PrepareTemplate(
        Autodesk.Revit.ApplicationServices.Application application,
        UIDocument uiDocument,
        Document document,
        IReadOnlyList<ElementId> selectedSheetIds,
        ScheduleRegisterSettings settings,
        ScheduleRegisterTemplateInspection inspection,
        ScheduleRegisterTemplateInspector inspector,
        ITrueBimLogger logger)
    {
        if (inspection.IsValid)
        {
            return;
        }

        MoveAwayFromTemplateView(uiDocument, document, selectedSheetIds, inspection.ScheduleId);
        if (inspection.CanRepairLocally)
        {
            ViewSchedule damagedTemplate = inspector.FindTemplate(document)
                                           ?? throw new InvalidOperationException(
                                               "Шаблон для локального восстановления не найден.");
            new ScheduleRegisterTemplateRepairService(inspector, logger)
                .Repair(document, damagedTemplate);
            return;
        }

        if (!ScheduleRegisterSettingsStorage.IsUsableTemplateProjectPath(settings.TemplateProjectPath))
        {
            throw new InvalidOperationException(
                "Структура шаблонной спецификации повреждена. "
                + "Выберите эталонный файл .rte или .rvt в настройках ведомости.");
        }

        new ScheduleRegisterTemplateRestoreService(inspector, logger)
            .Restore(application, document, settings.TemplateProjectPath);
    }

    private static void MoveAwayFromTemplateView(
        UIDocument uiDocument,
        Document document,
        IReadOnlyList<ElementId> selectedSheetIds,
        long? templateId)
    {
        if (!templateId.HasValue
            || RevitElementIds.GetValue(uiDocument.ActiveView.Id) != templateId.Value)
        {
            return;
        }

        ViewSheet? safeView = selectedSheetIds
            .Select(document.GetElement)
            .OfType<ViewSheet>()
            .FirstOrDefault();
        if (safeView is not null)
        {
            uiDocument.ActiveView = safeView;
        }
    }

    private static void ShowSettingsError(IReadOnlyList<string> issues)
    {
        TaskDialog dialog = new(DialogTitle)
        {
            TitleAutoPrefix = false,
            MainInstruction = "Настройки фильтра заполнены не полностью.",
            MainContent = "Исправьте настройки или отключите фильтрацию.",
            ExpandedContent = string.Join(Environment.NewLine, issues.Select(issue => $"• {issue}")),
            CommonButtons = TaskDialogCommonButtons.Close
        };
        dialog.Show();
    }

    private static void ShowEmptyResult(int sheetCount, int excludedCount)
    {
        TaskDialog dialog = new(DialogTitle)
        {
            TitleAutoPrefix = false,
            MainInstruction = "На выбранных листах нет спецификаций для ведомости.",
            MainContent = $"Проверено листов: {sheetCount}. Исключено фильтром: {excludedCount}. Проект не изменён.",
            CommonButtons = TaskDialogCommonButtons.Close
        };
        dialog.Show();
    }

    private static IReadOnlyList<ScheduleRegisterRow>? ConfirmUpdate(
        ViewSchedule target, IReadOnlyList<ScheduleRegisterRow> rows, int sheetCount)
    {
        var snapshot = ScheduleRegisterTemplateInspector.CreateSnapshot(target);
        var validation = new ScheduleRegisterTemplateValidator().Validate(snapshot);
        if (!ScheduleRegisterTemplateInspector.CanUpdate(target, validation))
        {
            TaskDialog.Show(DialogTitle, "Проверьте заголовок, три столбца и отсутствие объединённых ячеек в строках данных. Ведомость не изменена.");
            return null;
        }

        var previous = snapshot.HeaderRows.Skip(validation.DataStartRowIndex).ToArray();
        ScheduleRegisterNotePlan plan = ScheduleRegisterNoteService.Match(previous, rows);
        TaskDialog dialog = new(DialogTitle)
        {
            TitleAutoPrefix = false,
            MainInstruction = $"Обновить «{target.Name}»?",
            MainContent = $"Выбрано листов — {sheetCount}. Строк после пересчёта — {rows.Count}. "
                          + "Все текущие строки будут заменены, включая добавленные вручную.",
            CommonButtons = TaskDialogCommonButtons.Cancel,
            DefaultButton = TaskDialogResult.Cancel,
            AllowCancellation = true
        };
        if (plan.NoteCount == 0)
        {
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Обновить ведомость");
            return dialog.Show() == TaskDialogResult.CommandLink1 ? rows : null;
        }

        dialog.MainContent += Environment.NewLine + $"В столбце «Примечание» заполнено ячеек — {plan.NoteCount}.";
        dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Сохранить примечания",
            "Сопоставить строки по наименованию, а при совпадении названий также по листам.");
        dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Очистить примечания и обновить");
        TaskDialogResult choice = dialog.Show();
        if (choice == TaskDialogResult.CommandLink2)
        {
            return rows;
        }

        if (choice != TaskDialogResult.CommandLink1)
        {
            return null;
        }

        if (plan.Unmatched.Count == 0)
        {
            return plan.Rows;
        }

        new TaskDialog(DialogTitle)
        {
            TitleAutoPrefix = false,
            MainInstruction = "Не все примечания удалось сопоставить. Ведомость не изменена.",
            MainContent = "Проверьте выбор листов и совпадающие наименования. Спорные строки приведены в подробностях.",
            ExpandedContent = string.Join(Environment.NewLine, plan.Unmatched),
            CommonButtons = TaskDialogCommonButtons.Close
        }.Show();
        return null;
    }

    private static void ShowCompletion(
        ScheduleRegisterCreationResult result,
        int sheetCount,
        int excludedCount,
        bool updated)
    {
        TaskDialog dialog = new(DialogTitle)
        {
            TitleAutoPrefix = false,
            MainInstruction = updated ? $"Обновлена «{result.ScheduleName}»." : $"Создана «{result.ScheduleName}».",
            MainContent = $"Обработано листов: {sheetCount}. Строк в ведомости: {result.RowCount}. Исключено фильтром: {excludedCount}.",
            CommonButtons = TaskDialogCommonButtons.Close
        };
        if (result.Warnings.Count > 0)
        {
            dialog.MainContent += Environment.NewLine
                                  + $"Предупреждений: {result.Warnings.Count}. Операция выполнена полностью.";
            dialog.ExpandedContent = string.Join(
                Environment.NewLine,
                result.Warnings.Select(warning => $"• {warning}"));
        }

        dialog.Show();
    }
}
