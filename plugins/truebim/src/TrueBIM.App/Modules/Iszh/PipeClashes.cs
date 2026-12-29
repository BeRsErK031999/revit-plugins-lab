using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using TrueBIM.App.Commands;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.Iszh;

internal static class PipeClashes
{
    internal const string Title = "Просмотр коллизий";
    private static PipeClashWindow? current;

    public static Result Run(ExternalCommandData data, UIDocument ui, ref string message, ElementSet elements)
    {
        var doc = ui.Document;
        var pipes = ui.Selection.GetElementIds().Select(doc.GetElement).OfType<Pipe>()
            .Select(p => RevitElementIds.GetValue(p.Id)).OrderBy(id => id).ToArray();
        var dialog = new TaskDialog(Title)
        {
            MainInstruction = "Выберите источник коллизий",
            MainContent = "Для проверки выделите трубы на виде. Можно проверить текущую модель и конструкции " +
                "выбранных связей АР и КР. Изоляция труб не учитывается.",
            CommonButtons = TaskDialogCommonButtons.Cancel
        };
        if (pipes.Length > 0) dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, $"Проверить трубы на виде ({pipes.Length})");
        dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Открыть отчёт коллизий XML");
        switch (dialog.Show())
        {
            case TaskDialogResult.CommandLink2: return new ClashReportCommand().Execute(data, ref message, elements);
            case TaskDialogResult.CommandLink1: break;
            default: return Result.Cancelled;
        }

        var sources = Sources(doc);
        var owner = data.Application.MainWindowHandle;
        var selected = sources.Length == 1 ? sources : PipeClashWindow.ChooseSources(owner, sources);
        if (selected.Length == 0) return Result.Cancelled;
        var query = new PipeClashQuery(RevitElementIds.GetValue(ui.ActiveView.Id), pipes, selected);
        var result = Search(doc, query, owner);
        if (result == null) return Result.Cancelled;
        current?.Close();
        var window = new PipeClashWindow(doc, query, result, owner);
        current = window;
        window.Closed += (_, _) => { if (current == window) current = null; };
        window.Show();
        return Result.Succeeded;
    }

    internal static PipeClashSource[] Sources(Document doc) =>
        new[] { new PipeClashSource(-1, "Текущая модель", true) }
            .Concat(new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
                .Where(link => doc.GetElement(link.GetTypeId()) is RevitLinkType type && !type.IsNestedLink)
                .Select(link => new PipeClashSource(RevitElementIds.GetValue(link.Id),
                    $"{link.GetLinkDocument()?.Title ?? link.Name} · {link.Id}", link.GetLinkDocument() != null))
                .OrderByDescending(x => x.Loaded).ThenBy(x => x.Name)).ToArray();

    internal static PipeClashResult? Search(Document doc, PipeClashQuery query, IntPtr owner)
    {
        PipeClashResult? result = null;
        return WorkProgress.Run(owner, Title, report => result = PipeClashSearch.Find(doc, query, report))
            ? result : null;
    }
}
