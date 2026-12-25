namespace TrueBIM.App.Modules.Iszh;

// Coordinates are millimetres on paper. Keep separate stacks separate and
// dimension a shared station only once, even for stacked pipe segments.
internal static class PipeRowRules
{
    internal readonly record struct Anchor(int Index, double Station, double Along, double Length);

    internal static IEnumerable<List<Anchor>> Clusters(IEnumerable<Anchor> candidates)
    {
        var ordered = candidates.OrderBy(a => a.Along).ThenBy(a => a.Station).ToList();
        while (ordered.Count != 0)
        {
            var first = ordered[0];
            var nearby = ordered.Where(a => a.Along - first.Along <= 9 && Math.Abs(a.Station - first.Station) <= 16).ToList();
            var row = new List<Anchor>();
            foreach (var a in nearby.OrderByDescending(a => a.Length).ThenBy(a => a.Index))
            {
                ordered.Remove(a);
                if (Math.Abs(a.Station) < 0.1 || row.Any(p => Math.Abs(a.Station - p.Station) < 0.1)) continue;
                row.Add(a);
            }
            if (row.Count > 0) yield return row.OrderBy(a => a.Station).ToList();
        }
    }

    internal static int Nearest(IReadOnlyList<double> axes, double station) =>
        Enumerable.Range(0, axes.Count).OrderBy(i => Math.Abs(axes[i] - station)).ThenBy(i => axes[i])
            .DefaultIfEmpty(-1).First();
}
