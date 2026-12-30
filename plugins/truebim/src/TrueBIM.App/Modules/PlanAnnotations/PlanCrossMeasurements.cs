namespace TrueBIM.App.Modules.PlanAnnotations;

// Each pair represents one measured interval, independent of the direction
// in which the references were picked or the offset of the dimension line.
public sealed class PlanCrossMeasurements
{
    private const double Tolerance = 0.5 / 304.8;
    private readonly Dictionary<(bool Horizontal, string Pair), List<(double Low, double High)>> spans = [];

    // Each intervening wall contributes both side faces. A lone span
    // at either end still belongs to the chain when read in reverse.
    public static bool IsPierChain<T>(IReadOnlyList<T> owners)
    {
        if (owners.Count < 6 || owners.Count % 2 != 0) return false;
        var comparer = EqualityComparer<T>.Default;
        var seen = new HashSet<T> { owners[0], owners[owners.Count - 1] };
        if (seen.Count != 2) return false;
        for (int i = 1; i < owners.Count - 1; i += 2)
            if (!comparer.Equals(owners[i], owners[i + 1]) || !seen.Add(owners[i])) return false;
        return true;
    }

    public static bool IntermediateFace(double left, double right, double depth, double tie) =>
        depth > right
            ? tie > right + Tolerance && tie < depth - Tolerance
            : tie < left - Tolerance && tie > depth + Tolerance;

    public void Add(bool horizontal, string pair, double a, double b)
    {
        var key = (horizontal, pair);
        if (!spans.TryGetValue(key, out var values)) spans[key] = values = [];
        values.Add((Math.Min(a, b), Math.Max(a, b)));
    }

    public bool Contains(bool horizontal, string pair, double a, double b)
    {
        return spans.TryGetValue((horizontal, pair), out var values) &&
            values.Any(s => Math.Abs(s.Low - Math.Min(a, b)) <= Tolerance &&
                            Math.Abs(s.High - Math.Max(a, b)) <= Tolerance);
    }
}
