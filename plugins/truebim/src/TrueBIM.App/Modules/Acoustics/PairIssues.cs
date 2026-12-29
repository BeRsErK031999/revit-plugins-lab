using System.Text.RegularExpressions;

namespace TrueBIM.App.Modules.Acoustics;

// ModelReader stores messages as text in existing JSON files. Use the complete
// instance path: M/12:34 is a different element from M:34 or M/123:34.
internal sealed class PairIssues
{
    private static readonly Regex Element = new(@"(?<![\w/])M(?:/[0-9]+)*:[0-9]+(?![\w/])");
    private readonly ILookup<string, string> byId;
    private readonly int count;

    public PairIssues(IEnumerable<string> log)
    {
        var messages = log.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
        count = messages.Length;
        byId = messages.ToLookup(IssueKey);
    }

    private static string IssueKey(string message)
    {
        const string cycle = "Цикл связей · ";
        if (message.StartsWith(cycle, StringComparison.Ordinal))
            return message.Substring(cycle.Length).Trim();
        // Room labels and unloaded links end with the ID in brackets.
        // A caught exception may mention other IDs after the failed element.
        if (message.StartsWith("Пропуск ", StringComparison.Ordinal))
            return Element.Match(message).Value;
        var ids = Element.Matches(message);
        return ids.Count == 0 ? "" : ids[ids.Count - 1].Value;
    }

    public void Apply(Assessment result, IEnumerable<Part> openings, IEnumerable<Emitter> active)
    {
        if (count == 0) return;
        var pair = result.Pair;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        void Include(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || !keys.Add(id)) return;
            // Include the owning link and its ancestors, never sibling placements.
            int colon = id.IndexOf(':');
            if (colon < 0) return;
            var path = id.Substring(0, colon);
            for (int split = path.LastIndexOf('/'); split > 0; split = path.LastIndexOf('/'))
            {
                keys.Add(path);
                keys.Add(path.Substring(0, split) + ":" + path.Substring(split + 1));
                path = path.Substring(0, split);
            }
        }
        Include(pair.From);
        Include(pair.To);
        int at = pair.Key.LastIndexOf('@');
        if (at >= 0) Include(pair.Key.Substring(at + 1));
        else Include(Element.Match(pair.Element).Value);
        foreach (var opening in openings) Include(opening.Id);
        foreach (var source in active) Include(source.Id);

        var relevant = keys.SelectMany(key => byId[key]).ToArray();
        foreach (var issue in relevant) result.Gaps.Add("Проверить в модели · " + issue);
        if (count > relevant.Length)
            result.JournalNote = $"Другие замечания модели ({count - relevant.Length}) см. в «Журнале». Проверьте полноту исходных данных.";
    }
}
