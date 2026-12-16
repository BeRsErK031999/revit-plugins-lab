namespace TrueBIM.App.Modules.SlabReinforcement;

// Edge is the facing outline. LayoutStation also accounts for shared exterior rows.
internal sealed record OpeningFace(int Group, OpeningRow Edge, int Sign, double LayoutStation,
    bool InsetStart = false, bool InsetEnd = false)
{
    internal OpeningRow AtOffset(double offset) => Edge with { Station = LayoutStation + Sign * offset };
}

internal static class OpeningPierSpacing
{
    private const double Minimum = 50;
    private const double Step = 5;

    internal static double[] ForFaces(IReadOnlyList<OpeningFace> faces, double a, double b,
        Func<OpeningFace, OpeningFace, bool>? isPier = null)
    {
        var spacing = Enumerable.Repeat(b, faces.Count).ToArray();
        if (b < Minimum + Step - OpeningLayout.Noise) return spacing;

        var neighbours = Enumerable.Range(0, faces.Count).Select(_ => new List<int>()).ToArray();
        for (int i = 0; i < faces.Count; i++)
        {
            var low = faces[i];
            if (low.Sign != 1) continue;
            for (int j = 0; j < faces.Count; j++)
            {
                var high = faces[j];
                if (high.Sign != -1 || high.Group == low.Group) continue;
                double width = high.Edge.Station - low.Edge.Station;
                if (width <= 0 || width > 3 * a + 2 * b + OpeningLayout.Noise ||
                    Math.Min(low.Edge.End, high.Edge.End) - Math.Max(low.Edge.Start, high.Edge.Start) <= OpeningLayout.Noise)
                    continue;
                if (!(isPier?.Invoke(low, high) ?? (width >= 2 * a + b - OpeningLayout.Noise))) continue;
                neighbours[i].Add(j);
                neighbours[j].Add(i);
            }
        }

        // Prefer the same geometric side irrespective of selection or Revit enumeration order.
        // A face bordering several openings must satisfy every affected pier with the same b.
        foreach (int i in Enumerable.Range(0, faces.Count).OrderBy(i => faces[i].Sign)
                     .ThenBy(i => faces[i].Edge.Station).ThenBy(i => faces[i].Edge.Start))
        {
            var adjacent = neighbours[i];
            if (adjacent.Count == 0 || adjacent.Any(j => spacing[j] != b)) continue;
            var face = faces[i];
            double first = face.LayoutStation + face.Sign * a;
            var fixedAxes = new List<double>(2 * adjacent.Count);
            foreach (int j in adjacent)
            {
                var other = faces[j];
                double near = (other.LayoutStation + other.Sign * a - first) * face.Sign;
                fixedAxes.Add(near);
                fixedAxes.Add(near - b);
            }
            spacing[i] = ReducedSpacing(b, fixedAxes);
        }
        return spacing;
    }

    private static double ReducedSpacing(double b, List<double> fixedAxes)
    {
        const double limit = Minimum - OpeningLayout.Noise;
        // Coordinates are measured from the first (immovable) axis toward the second.
        if (fixedAxes.Any(x => Math.Abs(x) < limit) || fixedAxes.All(x => Math.Abs(b - x) >= limit)) return b;

        // Below b, the largest valid step must be at or just below a forbidden interval's lower end.
        double best = 0;
        foreach (double x in fixedAxes)
        {
            double steps = Math.Max(1, Math.Ceiling((b - x + limit) / Step));
            double candidate = b - Step * steps;
            if (candidate >= limit && candidate > best && fixedAxes.All(axis => Math.Abs(candidate - axis) >= limit))
                best = candidate;
        }
        return best > 0 ? best : b;
    }
}
