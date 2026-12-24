#if REVIT2022_OR_GREATER
namespace TrueBIM.App.Modules.LinkedOpenings;

// Coordinates in the local plane of a single wall or floor, all dimensions in mm.
// The pipe envelope includes insulation, but not the gap or the rounding of an individual cut.
internal sealed record PipeOutline(double X, double Y, double Width, double Height, double CutDiameter);

internal sealed record PipeCut(double X, double Y, double Width, double Height, int[] Members)
{
    internal double Left => X - Width / 2;
    internal double Right => X + Width / 2;
    private double Radius => Members.Length == 1 ? Width / 2 : 0;

    // Distance between two circles, two rectangles or a circle and a rectangle.
    // Subtract the rectangular half-extents first, then compare the remaining distance with the radii.
    internal bool Touches(PipeCut other)
    {
        double radii = Radius + other.Radius;
        double dx = Math.Max(0, Math.Abs(X - other.X) - (Width + other.Width) / 2 + radii);
        double dy = Math.Max(0, Math.Abs(Y - other.Y) - (Height + other.Height) / 2 + radii);
        double distance = Math.Sqrt(dx * dx + dy * dy) - radii;
        return distance <= 1e-6;
    }
}

internal static class PipeGrouping
{
    internal static double ProjectedSpan(double outside, double depth, double cosine, double component)
    {
        double slope = Math.Abs(component / cosine);
        return outside * Math.Sqrt(1 + slope * slope) + depth * slope;
    }

    internal static List<PipeCut> Plan(IReadOnlyList<PipeOutline> pipes, OpeningSizes sizes)
    {
        var cuts = pipes.Select((p, i) => new PipeCut(p.X, p.Y, p.CutDiameter, p.CutDiameter, new[] { i })).ToList();

        // A new rectangle can reach a neighbour that neither individual circle touched.
        // Each pass either reduces the number of cuts or finishes.
        while (cuts.Count > 1)
        {
            cuts.Sort((a, b) => a.Left.CompareTo(b.Left));
            var parent = Enumerable.Range(0, cuts.Count).ToArray();
            int Root(int i)
            {
                while (i != parent[i]) i = parent[i] = parent[parent[i]];
                return i;
            }

            bool merged = false;
            for (int i = 0; i < cuts.Count; i++)
            for (int j = i + 1; j < cuts.Count && cuts[j].Left <= cuts[i].Right + 1e-6; j++)
            {
                if (!cuts[i].Touches(cuts[j])) continue;
                int a = Root(i), b = Root(j);
                if (a == b) continue;
                parent[b] = a;
                merged = true;
            }
            if (!merged) break;
            cuts = Enumerable.Range(0, cuts.Count).GroupBy(Root).Select(group =>
            {
                var indices = group.SelectMany(i => cuts[i].Members).OrderBy(i => i).ToArray();
                if (indices.Length == 1) return cuts[group.First()];
                double left = indices.Min(i => pipes[i].X - pipes[i].Width / 2);
                double right = indices.Max(i => pipes[i].X + pipes[i].Width / 2);
                double bottom = indices.Min(i => pipes[i].Y - pipes[i].Height / 2);
                double top = indices.Max(i => pipes[i].Y + pipes[i].Height / 2);
                return new PipeCut((left + right) / 2, (bottom + top) / 2,
                    sizes.Size(right - left), sizes.Size(top - bottom), indices);
            }).ToList();
        }
        return cuts;
    }
}
#endif
