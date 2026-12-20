#if REVIT2021_OR_GREATER && !REVIT2022_OR_GREATER
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using System;
using System.IO;
using System.Linq;
using System.Windows.Interop;
using TrueBIM.App.Modules.Lagarma;
using Microsoft.Win32;

namespace TrueBIM.App.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class LagarmaCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var app = commandData.Application;
        var ui = app.ActiveUIDocument;
        if (ui == null || ui.Document.IsFamilyDocument)
        {
            TaskDialog.Show(CutWindow.Caption, "Откройте проект с системными трубами ЛАГАРМА.");
            return Result.Cancelled;
        }
        try
        {
            var doc = ui.Document;
            var ids = ui.Selection.GetElementIds().ToList();
            if (ids.Count == 0)
                ids = ui.Selection.PickObjects(ObjectType.Element, "Выберите прямые трубы ЛАГАРМА и нажмите «Готово».")
                    .Select(x => x.ElementId).Distinct().ToList();
            if (ids.Count == 0) return Result.Cancelled;
            var sections = ids.OrderBy(x => x.IntegerValue).Select(id => Section.Inspect(doc, id)).ToList();
            var dialog = new CutWindow(sections);
            new WindowInteropHelper(dialog).Owner = app.MainWindowHandle;
            if (dialog.ShowDialog() != true)
            {
                if (dialog.ExportRequested) Export(app);
                return Result.Cancelled;
            }
            var ready = sections.Where(s => s.Problem.Length == 0).ToArray();
            var skipped = sections.Except(ready).ToArray();
            if (skipped.Length != 0)
            {
                var confirm = new TaskDialog(CutWindow.Caption)
                {
                    MainInstruction = "Применить к готовым участкам — " + ready.Length + "?",
                    MainContent = "Пропуски\n" + string.Join("\n", skipped.Select(s => s.Id + " • " + s.Problem)),
                    CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.Cancel,
                    DefaultButton = TaskDialogResult.Cancel
                };
                if (confirm.Show() != TaskDialogResult.Yes) return Result.Cancelled;
            }
            var result = CutEngine.Apply(doc, ready);
            var report = new TaskDialog(CutWindow.Caption)
            {
                MainInstruction = $"Участков {result.Count}   •   Труб {result.Sum(x => x.Segments.Count)}   •   Стыков {result.Sum(x => x.Sockets.Count)}",
                MainContent = "Ведомости в диспетчере проекта\n" + Register.Install + "\n" + Register.Purchase,
                ExpandedContent = string.Join("\n", result.Select(x => x.Source.Key + "   трубы " + string.Join(", ", x.Segments) +
                    "   раструбы " + string.Join(", ", x.Sockets)))
            };
            report.Show();
            return Result.Succeeded;
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
        catch (Exception ex)
        {
            message = ex.Message;
            return Result.Failed;
        }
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
