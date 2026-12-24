#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace TrueBIM.Structures.Slabs.OpeningReview;

// Edge is the facing outline. LayoutStation also accounts for shared exterior rows.
public sealed record OpeningFace(int Group, OpeningRow Edge, int Sign, double LayoutStation,
    bool InsetStart = false, bool InsetEnd = false)
{
    public int Group { get; } = Group >= 0 ? Group : throw new ArgumentOutOfRangeException(nameof(Group));
    public OpeningRow Edge { get; } = Edge ?? throw new ArgumentNullException(nameof(Edge));
    public int Sign { get; } = Sign == -1 || Sign == 1 ? Sign : throw new ArgumentOutOfRangeException(nameof(Sign));
    public double LayoutStation { get; } = OpeningLayout.Coordinate(LayoutStation);

    public OpeningRow AtOffset(double offset)
    {
        OpeningLayout.CheckLength(offset, "Величина отступа");
        return new OpeningRow(LayoutStation + Sign * offset, Edge.Start, Edge.End);
    }
}

public static class OpeningPierSpacing
{
    private const double Minimum = 50;
    private const double Step = 5;

    public static double[] ForFaces(IReadOnlyList<OpeningFace> faces, double a, double b,
        Func<OpeningFace, OpeningFace, bool>? isPier = null)
    {
        OpeningLayout.CheckLength(a, "Привязка a");
        OpeningLayout.CheckLength(b, "Величина шага b");
        OpeningLayout.CheckLength(a + b, "Привязка второго ряда");
        if (faces == null) throw new ArgumentNullException(nameof(faces));
        if (faces.Count > SlabValidator.MaxBars / 4)
            throw new InvalidOperationException("Слишком много граней отверстий для расчёта обрамления.");
        if (faces.Any(f => f == null)) throw new InvalidOperationException("Не определена грань отверстия.");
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

        // Descending forbidden intervals let us jump directly to the nearest
        // lower 5 mm step. The work depends on the number of neighbours, not b.
        fixedAxes.Sort();
        double candidate = b;
        for (int i = fixedAxes.Count - 1; i >= 0; i--)
        {
            double axis = fixedAxes[i];
            if (Math.Abs(candidate - axis) >= limit) continue;
            double steps = Math.Max(1, Math.Ceiling((b - axis + limit) / Step));
            candidate = b - Step * steps;
            if (candidate < limit) return b;
        }
        // Recheck the actual floating-point separation at the interval boundaries.
        return fixedAxes.All(x => Math.Abs(candidate - x) >= limit) ? candidate : b;
    }
}
