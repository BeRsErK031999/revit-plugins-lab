using TrueBIM.App.Modules.BimTools.ScheduleRegister.Models;

namespace TrueBIM.App.Modules.BimTools.ScheduleRegister.Services;

public sealed record ScheduleRegisterNotePlan(
    IReadOnlyList<ScheduleRegisterRow> Rows,
    int NoteCount,
    IReadOnlyList<string> Unmatched);

public static class ScheduleRegisterNoteService
{
    public static ScheduleRegisterNotePlan Match(
        IReadOnlyList<IReadOnlyList<string>> previous,
        IReadOnlyList<ScheduleRegisterRow> current)
    {
        // Count all rows, even those without notes. A duplicate with a blank note
        // still makes a match by title alone ambiguous.
        var oldTitles = previous.ToLookup(row => Key(row[1]));
        var newTitles = Enumerable.Range(0, current.Count).ToLookup(i => Key(current[i].ScheduleTitle));
        ScheduleRegisterRow[] result = current.ToArray();
        List<string> unmatched = [];
        int count = 0;
        foreach (var row in previous.Where(row => !string.IsNullOrWhiteSpace(row[2])))
        {
            count++;
            string title = Key(row[1]);
            var before = oldTitles[title];
            var after = newTitles[title];
            if (before.Count() != 1 || after.Count() != 1)
            {
                string sheets = Key(row[0]);
                before = before.Where(item => Key(item[0]) == sheets);
                after = after.Where(i => Key(current[i].SheetNumbers) == sheets);
            }

            if (title.Length == 0 || before.Count() != 1 || after.Count() != 1)
            {
                unmatched.Add($"Лист {row[0]} · {row[1]} — {row[2]}");
                continue;
            }

            int index = after.Single();
            result[index] = current[index] with { Note = row[2] };
        }

        return new ScheduleRegisterNotePlan(result, count, unmatched);
    }

    private static string Key(string value) =>
        string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}
