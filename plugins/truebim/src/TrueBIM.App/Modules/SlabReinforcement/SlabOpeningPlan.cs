#if REVIT2024_OR_GREATER && NET48
using Autodesk.Revit.DB;
using static TrueBIM.App.Modules.SlabReinforcement.SlabGeometry;

namespace TrueBIM.App.Modules.SlabReinforcement;

internal sealed class SlabOpeningPlan
{
    internal List<OpeningBox> Groups { get; } = new();
    private readonly List<OpeningBox> boxGroups = new();
    private readonly List<List<XYZ>> shaped = new();
    internal List<(string Source, OpeningPier Pier)> Piers { get; } = new();

    internal SlabOpeningPlan(Floor floor, SlabGeometry g)
    {
        var holes = SlabOpeningContours.Read(floor, g);
        var boxes = holes.Select(h => {
            var x = g.Range(g.X, h.Outline);
            var y = g.Range(g.Y, h.Outline);
            return new OpeningBox(x.Min / Mm, x.Max / Mm, y.Min / Mm, y.Max / Mm);
        }).ToList();
        var distances = new Dictionary<(int, int), double>();
        for (int i = 0; i < holes.Count; i++)
        for (int j = i + 1; j < holes.Count; j++)
        {
            if (boxes[i].Gap(boxes[j]) >= 150 - .001) continue;
            var gap = OpeningPier.Closest(holes[i].Outline, holes[j].Outline);
            if (gap.Width <= Tolerance || gap.Width / Mm >= 150 - .001) continue;
            XYZ inset = (gap.Second - gap.First).Normalize() * Math.Min(Mm, gap.Width / 4);
            if (!g.SegmentInside(gap.First + inset, gap.Second - inset)) continue;
            distances.Add((i, j), gap.Width / Mm);
            string pair = string.Join("/", new[] { holes[i].Source, holes[j].Source }.OrderBy(s => s));
            Piers.Add((pair, gap));
        }
        double Gap(int i, int j) => distances.TryGetValue((Math.Min(i, j), Math.Max(i, j)), out double gap) ? gap : double.MaxValue;
        foreach (var group in OpeningLayout.ConnectedGroups(boxes, Gap).Where(s => s.RequiresBars))
        {
            Groups.Add(group.Box);
            var corners = holes[group.Members[0]].Corners;
            if (group.Members.Count == 1 && corners.Count > 4) shaped.Add(corners);
            else boxGroups.Add(group.Box);
        }
    }

    internal IEnumerable<OpeningBarRun> Runs(SlabGeometry g, int dir, OpeningSettings settings, double anchor)
    {
        XYZ axis = dir == 0 ? g.X : g.Y, cross = dir == 0 ? g.Y : g.X;
        foreach (var row in OpeningLayout.ExteriorRows(boxGroups, dir == 1, settings.A, settings.B, anchor))
            yield return new(axis, cross, row);
        foreach (var corners in shaped)
        for (int i = 0; i < corners.Count; i++)
        {
            int n = corners.Count;
            XYZ start = corners[i], end = corners[(i + 1) % n], edge = (end - start).Normalize();
            double x = edge.DotProduct(g.X), y = edge.DotProduct(g.Y);
            // At 45 degrees assign perpendicular sides to different physical layers.
            bool useX = Math.Abs(Math.Abs(x) - Math.Abs(y)) < 1e-7 ? x * y > 0 : Math.Abs(x) > Math.Abs(y);
            if (useX != (dir == 0)) continue;
            var along = edge.DotProduct(axis) >= 0 ? edge : -edge;
            var across = dir == 0 ? g.N.CrossProduct(along) : along.CrossProduct(g.N);
            // Inner loops run clockwise. Concrete is on the left of the oriented edge.
            double sign = Math.Sign(g.N.CrossProduct(edge).DotProduct(across));
            double station = g.Coord(start, across) / Mm;
            double p = g.Coord(start, along) / Mm, q = g.Coord(end, along) / Mm;
            bool insetAtStart = (start - corners[(i + n - 1) % n]).CrossProduct(edge).DotProduct(g.N) > 0;
            bool insetAtEnd = edge.CrossProduct(corners[(i + 2) % n] - end).DotProduct(g.N) > 0;
            foreach (double offset in new[] { settings.A, settings.A + settings.B })
                yield return new(along, across, new(station + sign * offset, Math.Min(p,q), Math.Max(p,q)),
                    p < q ? insetAtStart : insetAtEnd, p < q ? insetAtEnd : insetAtStart);
        }
    }
}
#endif
