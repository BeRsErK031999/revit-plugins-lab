using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace TrueBIM.App.Modules.Iszh;

internal static class IszhAction
{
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
