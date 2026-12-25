using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Services.Logging;

namespace TrueBIM.App.Modules.Iszh;

internal static class IszhAction
{
    internal static void Log(string text, Exception? error = null)
    {
        try
        {
            var log = new FileTrueBimLogger(new TrueBimLogPaths());
            if (error == null) log.Info("ИСЖ · " + text);
            else log.Error("ИСЖ · " + text, error);
        }
        catch (System.IO.IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static Result RunLogged(string title, UIDocument ui, IntPtr owner,
        Func<UIDocument, IntPtr, Result> run, ref string message)
    {
        try
        {
            Log($"{title} · Revit {ui.Application.Application.VersionNumber}, TrueBIM {typeof(IszhAction).Assembly.GetName().Version}, вид {ui.ActiveView?.Id} ({ui.ActiveView?.ViewType})");
            var result = run(ui, owner);
            Log($"{title} · {result}");
            return result;
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
        catch (Exception ex)
        {
            message = title + " · " + ex.Message;
            Log(title, ex);
            return Result.Failed;
        }
    }

    public static bool Project(ExternalCommandData data, out UIDocument ui)
    {
        ui = data.Application.ActiveUIDocument;
        if (ui != null && !ui.Document.IsFamilyDocument) return true;
        TaskDialog.Show("ИСЖ", "Откройте проект Revit.");
        return false;
    }

    public static Result Explain(string title, string reason)
    {
        TaskDialog.Show(title, reason);
        return Result.Cancelled;
    }

    public static bool Confirm(string title, string summary, string details, string action, string expanded = "")
    {
        var dialog = new TaskDialog(title)
        {
            MainInstruction = summary, MainContent = details,
            ExpandedContent = expanded, CommonButtons = TaskDialogCommonButtons.Cancel
        };
        dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, action);
        return dialog.Show() == TaskDialogResult.CommandLink1;
    }

    public static void Write(Document doc, string title, Action run)
    {
        using var tx = new Transaction(doc, title);
        if (tx.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Проект недоступен для записи.");
        run();
        if (tx.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit отменил изменения.");
    }

    public static Result Preview(UIDocument ui, string title, Func<bool> applyAndReview)
    {
        using var group = new TransactionGroup(ui.Document, title);
        if (group.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Просмотр изменений недоступен.");
        if (!applyAndReview())
        {
            group.RollBack();
            ui.RefreshActiveView();
            return Result.Cancelled;
        }
        if (group.Assimilate() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit не сохранил результат.");
        return Result.Succeeded;
    }
}
