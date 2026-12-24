using Autodesk.Revit.DB;
using TrueBIM.App.Modules.SheetNumbering.Models;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.SheetNumbering.Services;

public sealed class SheetNumberApplyService
{
    public SheetNumberApplyResult Apply(Document document, IReadOnlyList<SheetNumberChange> changes)
    {
        Guard.NotNull(document, nameof(document));
        Guard.NotNull(changes, nameof(changes));

        int unchangedCount = changes.Count(change => !change.IsChanged);
        List<SheetNumberChange> changedChanges = changes
            .Where(change => change.IsChanged)
            .ToList();

        if (changedChanges.Count == 0)
        {
            return new SheetNumberApplyResult(
                Succeeded: true,
                Message: "No changed sheet numbers to apply.",
                ChangedCount: 0,
                UnchangedCount: unchangedCount,
                SkippedCount: 0,
                FailedCount: 0);
        }

        Dictionary<long, ViewSheet> sheetsById = new FilteredElementCollector(document)
            .OfClass(typeof(ViewSheet))
            .Cast<ViewSheet>()
            .ToDictionary(sheet => RevitElementIds.GetValue(sheet.Id));
        IReadOnlyList<SheetNumberChange>? writes = SheetNumberWritePlan.Create(
            changedChanges,
            sheetsById.ToDictionary(pair => pair.Key, pair => pair.Value.SheetNumber));
        if (writes is null)
        {
            return Failure(unchangedCount, changedChanges.Count,
                "Номера листов изменились или заняты. Выполните предпросмотр заново.");
        }

        using Transaction transaction = new(document, "TrueBIM Sheet Numbering");
        transaction.Start();

        try
        {
            foreach (SheetNumberChange change in writes)
            {
                sheetsById[change.ElementId].SheetNumber = change.NewNumber;
            }

            if (transaction.Commit() != TransactionStatus.Committed)
            {
                return Failure(unchangedCount, changedChanges.Count, "Revit не подтвердил запись номеров.");
            }
        }
        catch (Exception exception) when (
            exception is Autodesk.Revit.Exceptions.ArgumentException
            or InvalidOperationException
            or Autodesk.Revit.Exceptions.ApplicationException)
        {
            if (transaction.HasStarted())
            {
                transaction.RollBack();
            }

            return new SheetNumberApplyResult(
                Succeeded: false,
                Message: "Apply failed during transaction. The transaction was rolled back.",
                ChangedCount: 0,
                UnchangedCount: unchangedCount,
                SkippedCount: 0,
                FailedCount: changedChanges.Count);
        }

        return new SheetNumberApplyResult(
            Succeeded: true,
            Message: "Apply committed successfully.",
            ChangedCount: changedChanges.Count,
            UnchangedCount: unchangedCount,
            SkippedCount: 0,
            FailedCount: 0);
    }

    private static SheetNumberApplyResult Failure(
        int unchangedCount,
        int failedCount,
        string message)
    {
        return new SheetNumberApplyResult(
            Succeeded: false,
            Message: message,
            ChangedCount: 0,
            UnchangedCount: unchangedCount,
            SkippedCount: 0,
            FailedCount: failedCount);
    }
}
