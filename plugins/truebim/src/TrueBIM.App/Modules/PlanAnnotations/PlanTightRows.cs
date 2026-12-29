using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    private readonly List<(string Label, string Issue)> missed = [];
    private readonly List<string> placedOnRetry = [];
    private HashSet<string>? retryLabels;

    // Committing resolves the geometry of the annotations. Use the same
    // positions, supports and obstructions that the next invocation would
    // see. Only failed sections are eligible, never replacements or tags.
    public void CheckTightRows()
    {
        if (settings.Sample != null || !settings.WallChains || settings.RepeatDimensions ||
            plan.Chains == 0 || missed.Count == 0) return;
        var pending = missed.Where(m => plan.Issues.Any(i => ReferenceEquals(i, m.Issue))).ToList();
        if (pending.Count == 0) return;

        plan.Progress?.Invoke("Проверка свободного места для пропущенных размеров");
        var snapshot = new PlanContext(View, plan.Selection) { Progress = plan.Progress };
        // Revit exposes the line of an existing chain but not the full
        // facade witnesses. Retain the checked positions from this run.
        snapshot.Layout.GridClearance = plan.Layout.GridClearance;
        var final = new PlanDimensions(snapshot, settings)
        {
            retryLabels = new(pending.Select(m => m.Label)),
            checkShelves = checkShelves
        };
        using var tx = new Transaction(Doc, "Проверка пропущенных размеров");
        if (tx.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Не удалось проверить размещение размеров.");
        final.Place(null);
        if (tx.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit откатил проверку пропущенных размеров.");
        plan.Chains += snapshot.Chains;
        foreach (var label in final.placedOnRetry)
        {
            var index = plan.Issues.IndexOf($"{label} · {PlanDimensionLayout.NoLane}");
            if (index >= 0) plan.Issues.RemoveAt(index);
        }
    }
}
