namespace TrueBIM.App.Modules.Iszh;

// All distances here are millimetres on paper, measured OUT from the
// nearest perpendicular grid. The grid ends limit the space, not its origin.
internal readonly record struct GridRows(double Steps, double Total)
{
    internal const double Clearance = 3;
    private const double Gap = 5;

    public bool Fits(double minimum, double limit, bool single) =>
        Steps >= minimum && Steps <= limit &&
        (single || Total - Steps >= 3.5 && Total <= limit);

    // Multiple services can use the same level. A duplicated plan normally
    // retains its original name with a suffix. Prefer the most specific match.
    internal static int Rank(bool sameLevel, string source, string target)
    {
        if (!sameLevel) return 0;
        return target.StartsWith(source + " ", StringComparison.OrdinalIgnoreCase) ? source.Length + 1 : 1;
    }

    public static GridRows? Choose(IEnumerable<(GridRows Rows, int Rank)> samples,
        double limit, double wall, bool single)
    {
        double minimum = Math.Max(5, wall + Clearance);
        var valid = samples.Where(x => x.Rows.Fits(minimum, limit, single)).ToList();
        if (valid.Count > 0)
        {
            // Use an actual pair. Two independent medians can mix plans.
            var rank = valid.Max(x => x.Rank);
            valid.RemoveAll(x => x.Rank != rank);
            return valid.OrderBy(x => x.Rows.Steps).ThenBy(x => x.Rows.Total)
                .ElementAt((valid.Count - 1) / 2).Rows;
        }
        var near = Math.Min(Math.Max(12.5, minimum), limit - (single ? 0 : Gap));
        if (near < minimum) return null;
        return new GridRows(near, near + Gap);
    }

    // Only the exact pair produced beyond the 3D grid ends by the previous
    // command is eligible for correction. Keep individual manual rows intact.
    public bool Legacy(double modelEnd, double limit) =>
        Steps > limit && Math.Abs(Steps - modelEnd - 10) < 0.01 && Math.Abs(Total - Steps - 6) < 0.01;
}
