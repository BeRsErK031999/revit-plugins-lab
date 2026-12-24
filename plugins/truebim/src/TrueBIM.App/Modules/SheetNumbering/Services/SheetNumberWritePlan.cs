using TrueBIM.App.Modules.SheetNumbering.Models;

namespace TrueBIM.App.Modules.SheetNumbering.Services;

internal static class SheetNumberWritePlan
{
    // Revit checks uniqueness on each assignment, even inside a single transaction.
    internal static IReadOnlyList<SheetNumberChange>? Create(
        IReadOnlyList<SheetNumberChange> changes,
        IReadOnlyDictionary<long, string> currentNumbers)
    {
        StringComparer comparer = StringComparer.OrdinalIgnoreCase;
        HashSet<long> moving = new();
        Dictionary<string, SheetNumberChange> pending = new(comparer);
        foreach (SheetNumberChange change in changes)
        {
            if (string.IsNullOrWhiteSpace(change.NewNumber)
                || !currentNumbers.TryGetValue(change.ElementId, out string? current)
                || current != change.CurrentNumber
                || !moving.Add(change.ElementId)
                || pending.ContainsKey(change.NewNumber))
            {
                return null;
            }

            pending.Add(change.NewNumber, change);
        }

        HashSet<string> occupied = new(comparer);
        foreach (KeyValuePair<long, string> sheet in currentNumbers)
        {
            if (!moving.Contains(sheet.Key) && pending.ContainsKey(sheet.Value))
            {
                return null;
            }

            occupied.Add(sheet.Value);
        }

        List<SheetNumberChange> writes = new();
        void FillVacancy(string number)
        {
            while (pending.TryGetValue(number, out SheetNumberChange? next))
            {
                pending.Remove(number);
                writes.Add(next);
                number = next.CurrentNumber;
            }
        }

        // A shift starts at its free end and needs just one write per sheet.
        foreach (SheetNumberChange change in changes)
        {
            if (!occupied.Contains(change.NewNumber) || comparer.Equals(change.CurrentNumber, change.NewNumber))
            {
                FillVacancy(change.NewNumber);
            }
        }

        // A swap or a longer cycle needs one private temporary number until the loop closes.
        foreach (SheetNumberChange change in changes)
        {
            if (!pending.ContainsKey(change.NewNumber))
            {
                continue;
            }

            string temporary;
            do
            {
                temporary = $"TB-{Guid.NewGuid():N}";
            }
            while (occupied.Contains(temporary) || changes.Any(item => comparer.Equals(item.NewNumber, temporary)));

            writes.Add(change with { NewNumber = temporary });
            pending[change.NewNumber] = change with { CurrentNumber = temporary };
            FillVacancy(change.CurrentNumber);
        }

        return writes;
    }
}
