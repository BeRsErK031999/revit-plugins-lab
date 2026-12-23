#if REVIT2021_OR_GREATER && !REVIT2022_OR_GREATER
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.DB.Plumbing;
using System.Collections.Generic;
using Autodesk.Revit.UI.Selection;
using System;
using System.IO;
using System.Linq;
using System.Windows.Interop;
using TrueBIM.App.Modules.Lagarma;
using Microsoft.Win32;

namespace TrueBIM.App.Commands;

internal enum LagarmaAction { Cut, Frame, Pipes, Elbows, Install, Settings, Project }

[Transaction(TransactionMode.Manual)]
public sealed class LagarmaCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) =>
        LagarmaActions.Run(data.Application, LagarmaAction.Cut);
}

[Transaction(TransactionMode.Manual)]
public sealed class LagarmaFrameCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) =>
        LagarmaActions.Run(data.Application, LagarmaAction.Frame);
}

[Transaction(TransactionMode.Manual)]
public sealed class LagarmaPipesCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) =>
        LagarmaActions.Run(data.Application, LagarmaAction.Pipes);
}

[Transaction(TransactionMode.Manual)]
public sealed class LagarmaElbowsCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) =>
        LagarmaActions.Run(data.Application, LagarmaAction.Elbows);
}

[Transaction(TransactionMode.Manual)]
public sealed class LagarmaInstallCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) =>
        LagarmaActions.Run(data.Application, LagarmaAction.Install);
}

[Transaction(TransactionMode.Manual)]
public sealed class LagarmaSettingsCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) =>
        LagarmaActions.Run(data.Application, LagarmaAction.Settings);
}

internal static class LagarmaActions
{
    private sealed class PipeFilter : ISelectionFilter
    {
        public bool AllowElement(Element element) => element is Pipe pipe && !Schedules.IsSample(pipe) &&
            pipe.PipeType.Name.IndexOf("ЛАГАРМА", StringComparison.OrdinalIgnoreCase) >= 0;
        public bool AllowReference(Reference reference, XYZ position) => false;
    }

    private static bool Show(UIApplication app, System.Windows.Window dialog)
    {
        new WindowInteropHelper(dialog).Owner = app.MainWindowHandle;
        return dialog.ShowDialog() == true;
    }

    internal static Result Run(UIApplication app, LagarmaAction action)
    {
        try
        {
            if (action == LagarmaAction.Settings)
            {
                var settings = CutSettings.Load();
                if (!Show(app, new LagarmaDialog(settings))) return Result.Cancelled;
                settings.Save();
                return Result.Succeeded;
            }
            var ui = app.ActiveUIDocument;
            if (ui == null || ui.Document.IsFamilyDocument || ui.Document.IsReadOnly || ui.Document.IsModifiable)
                throw new InvalidOperationException("Откройте доступный для редактирования проект Revit.");
            return action switch
            {
                LagarmaAction.Pipes => Schedule(app, ui, ScheduleKind.Pipes, Schedules.Pipes),
                LagarmaAction.Elbows => Schedule(app, ui, ScheduleKind.Elbows, Schedules.Elbows),
                LagarmaAction.Install => Schedule(app, ui, ScheduleKind.Installation, Schedules.Install),
                _ => Cut(app, ui, action)
            };
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
        catch (Exception ex)
        {
            TaskDialog.Show("ЛАГАРМА", ex.Message);
            return Result.Cancelled;
        }
    }

    internal static List<ElementId> ProjectPipes(Document doc)
    {
        var filter = new PipeFilter();
        return new FilteredElementCollector(doc).OfClass(typeof(Pipe))
            .Where(filter.AllowElement).Select(p => p.Id).ToList();
    }

    private static Result Cut(UIApplication app, UIDocument ui, LagarmaAction action)
    {
        var doc = ui.Document;
        var filter = new PipeFilter();
        var selection = ui.Selection;
        bool project = action == LagarmaAction.Project;
        var ids = project ? ProjectPipes(doc) : action == LagarmaAction.Frame
            ? selection.PickElementsByRectangle(filter, "Обведите рамкой трубы ЛАГАРМА для нарезки. Esc — отмена.")
                .Select(p => p.Id).ToList()
            : selection.GetElementIds().Where(id => filter.AllowElement(doc.GetElement(id))).ToList();
        if (project && ids.Count == 0)
        {
            TaskDialog.Show("ЛАГАРМА", "В проекте нет рабочих труб ЛАГАРМА. Образцы каталога пропускаются.");
            return Result.Cancelled;
        }
        if (action == LagarmaAction.Cut && ids.Count == 0)
            ids = selection.PickObjects(ObjectType.Element, filter,
                "Выберите одну или несколько труб ЛАГАРМА. «Готово» — нарезать, Esc — отменить.")
                .Select(r => r.ElementId).ToList();
        if (ids.Count == 0) return Result.Cancelled;
        var options = CutSettings.Load();
        var sections = ids.Distinct().OrderBy(id => id.IntegerValue).Select(id => Section.Inspect(doc, id)).ToList();
        foreach (var s in sections) options.Apply(s);
        if (options.Preview || sections.Any(s => s.Issue.Length == 0 && s.Problem.Length > 0))
        {
            var dialog = new CutWindow(sections);
            if (!Show(app, dialog))
            {
                if (dialog.ExportRequested) Export(app);
                return Result.Cancelled;
            }
        }
        var ready = sections.Where(s => s.Problem.Length == 0).ToArray();
        var skipped = sections.Except(ready).ToArray();
        if (project || skipped.Length != 0)
        {
            var details = skipped.Select(s => s.Id + " • " + s.Problem).ToArray();
            string scope = project ? "Все системные трубы ЛАГАРМА в текущем проекте, включая скрытые на виде. Образцы каталога и связи пропускаются.\n\n" : "";
            string totals = ready.Length == 0 ? "" : $"Отрезков — {ready.Sum(s => s.Layout!.Parts.Length)}, новых раструбов — {ready.Sum(s => s.Layout!.Stations.Length)}.\n";
            var confirm = new TaskDialog("ЛАГАРМА Р11")
            {
                MainInstruction = ready.Length == 0 ? "Нет участков для нарезки" : $"Обработать {ready.Length} из {sections.Count} участков?",
                MainContent = scope + totals + string.Join("\n", details.Take(8)),
                ExpandedContent = string.Join("\n", details.Skip(8)),
                CommonButtons = ready.Length == 0 ? TaskDialogCommonButtons.Close : TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.Cancel,
                DefaultButton = ready.Length == 0 ? TaskDialogResult.Close : TaskDialogResult.Cancel
            };
            if (confirm.Show() != TaskDialogResult.Yes) return Result.Cancelled;
        }
        var result = CutEngine.Apply(doc, ready);
        selection.SetElementIds(result.SelectMany(r => r.Segments).ToList());
        var notes = ready.Where(s => s.Advisory.Length > 0).Select(s => s.Id + " • " + s.Advisory).ToArray();
        if (notes.Length > 0)
        {
            new TaskDialog("ЛАГАРМА Р11")
            {
                MainInstruction = $"Обработано участков — {result.Count}. Подключения сохранены.",
                MainContent = "Проверьте соседние фитинги. Их положение и параметры не менялись.\n" +
                    string.Join("\n", notes.Take(5)),
                ExpandedContent = string.Join("\n", notes.Skip(5)),
                CommonButtons = TaskDialogCommonButtons.Close
            }.Show();
        }
        return Result.Succeeded;
    }

    private static Result Schedule(UIApplication app, UIDocument ui, ScheduleKind kind, string initial)
    {
        var doc = ui.Document;
        var existing = new HashSet<string>(new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule))
            .Select(v => v.Name), StringComparer.OrdinalIgnoreCase);
        var filter = new PipeFilter();
        var manual = ui.Selection.GetElementIds().Select(id => doc.GetElement(id)).OfType<Pipe>()
            .Where(p => kind != ScheduleKind.Elbows && filter.AllowElement(p) &&
                p.get_Parameter(Register.Ids[Register.Created])?.AsInteger() != 1).ToList();
        var dialog = new LagarmaDialog(kind, initial, existing, manual.Count);
        if (!Show(app, dialog)) return Result.Cancelled;
        ViewSchedule view;
        using (var tx = new Transaction(doc, "ЛАГАРМА — " + dialog.ScheduleName))
        {
            tx.Start();
            try
            {
                if (dialog.Record) Schedules.RecordManual(doc, manual);
                view = Schedules.Create(doc, kind, dialog.ScheduleName);
                if (tx.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit отменил создание спецификации.");
            }
            catch
            {
                if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
                throw;
            }
        }
        try { ui.RequestViewChange(view); }
        catch (Exception) { TaskDialog.Show("ЛАГАРМА", "Откройте спецификацию «" + view.Name + "» в диспетчере проекта."); }
        return Result.Succeeded;
    }

    private static void Export(UIApplication app)
    {
        var save = new SaveFileDialog
        {
            Title = "Сохранить раструб в отдельной папке",
            Filter = "Revit (*.rfa)|*.rfa",
            FileName = SocketFactory.Name + ".rfa",
            OverwritePrompt = false
        };
        if (save.ShowDialog() != true) return;
        if (Path.GetFileNameWithoutExtension(save.FileName) != SocketFactory.Name)
            throw new InvalidOperationException("Сохраните файл с именем «" + SocketFactory.Name + "».");
        var template = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            @"Autodesk\RVT 2021\Family Templates\English\Metric Generic Model.rft");
        if (!File.Exists(template))
        {
            var choose = new OpenFileDialog { Title = "Метрический шаблон типовой модели", Filter = "Revit (*.rft)|*.rft" };
            if (choose.ShowDialog() != true) return;
            template = choose.FileName;
        }
        SocketFactory.Create(app.Application, save.FileName, template);
        TaskDialog.Show(CutWindow.Caption, "Загрузите созданное семейство в проект и повторите нарезку.\n" + save.FileName);
    }
}
#endif
