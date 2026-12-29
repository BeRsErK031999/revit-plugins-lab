namespace TrueBIM.App.Modules.PlanAnnotations;

// Each pair represents one measured interval, independent of the direction
// in which the references were picked or the offset of the dimension line.
public sealed class PlanCrossMeasurements
{
    private const double Tolerance = 0.5 / 304.8;
    private readonly Dictionary<(bool Horizontal, string Pair), List<(double Low, double High)>> spans = [];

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
