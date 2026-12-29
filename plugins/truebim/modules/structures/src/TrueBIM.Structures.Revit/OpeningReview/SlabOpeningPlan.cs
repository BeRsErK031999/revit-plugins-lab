#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Slabs.OpeningReview;
using Autodesk.Revit.DB;
using static TrueBIM.Structures.Revit.OpeningReview.SlabGeometry;

namespace TrueBIM.Structures.Revit.OpeningReview;

internal sealed class SlabOpeningPlan
{
    internal int HoleCount { get; }
    internal List<OpeningBox> Groups { get; } = new();
    private readonly List<OpeningBox> boxGroups = new();
    private readonly Dictionary<int, CurveLoop[]> envelopeOutlines = new();
    private readonly List<List<XYZ>> shaped = new();
    internal List<(string Source, OpeningPier Pier)> Piers { get; } = new();

    internal SlabOpeningPlan(Floor floor, SlabGeometry g, double groupGap = OpeningLayout.GroupGap)
    {
        if (!(groupGap > .001 && groupGap <= 10000000))
            throw new InvalidOperationException("Проверьте порог группировки в миллиметрах.");
        var holes = SlabOpeningContours.Read(floor, g);
        HoleCount = holes.Count;
        if (HoleCount > TrueBIM.Structures.Core.SlabSnapshot.MaxOpenings)
            throw new InvalidOperationException("Слишком много отверстий для проверки за одну операцию.");
        var boxes = holes.Select(h => {
            var x = g.Range(g.X, h.Outline);
            var y = g.Range(g.Y, h.Outline);
            return new OpeningBox(x.Min / Mm, x.Max / Mm, y.Min / Mm, y.Max / Mm);
        }).ToList();
        var distances = new Dictionary<(int, int), double>();
        for (int i = 0; i < holes.Count; i++)
        for (int j = i + 1; j < holes.Count; j++)
        {
            if (boxes[i].Gap(boxes[j]) >= groupGap - .001) continue;
            var gap = OpeningPier.Closest(holes[i].Outline, holes[j].Outline);
            if (gap.Width <= Tolerance || gap.Width / Mm >= groupGap - .001) continue;
            XYZ inset = (gap.Second - gap.First).Normalize() * Math.Min(Mm, gap.Width / 4);
            if (!g.SegmentInside(gap.First + inset, gap.Second - inset)) continue;
            distances.Add((i, j), gap.Width / Mm);
            string pair = string.Join("/", new[] { holes[i].Source, holes[j].Source }.OrderBy(s => s));
            Piers.Add((pair, gap));
        }
        double Gap(int i, int j) => distances.TryGetValue((Math.Min(i, j), Math.Max(i, j)), out double gap) ? gap : double.MaxValue;
        foreach (var group in OpeningLayout.ConnectedGroups(boxes, Gap, groupGap).Where(s => s.RequiresBars))
        {
            Groups.Add(group.Box);
            var corners = holes[group.Members[0]].Corners;
            if (group.Members.Count == 1 && corners.Count > 4) shaped.Add(corners);
            else
            {
                if (group.Members.Count > 1 || corners.Count == 0 || !corners.Zip(corners.Skip(1), (p, q) => (q - p).Normalize())
                    .All(edge => Math.Max(Math.Abs(edge.DotProduct(g.X)), Math.Abs(edge.DotProduct(g.Y))) > 1 - 1e-10))
                    envelopeOutlines.Add(boxGroups.Count, group.Members.Select(i => holes[i].Outline).ToArray());
                boxGroups.Add(group.Box);
            }
        }
    }

    internal IEnumerable<OpeningBarRun> Runs(SlabGeometry g, int dir, OpeningSettings settings, double anchor)
    {
        XYZ axis = dir == 0 ? g.X : g.Y, cross = dir == 0 ? g.Y : g.X;
        var directions = new List<(XYZ Axis, XYZ Cross, List<OpeningFace> Faces)>
        {
            (axis, cross, OpeningLayout.BoxFaces(boxGroups, dir == 1, anchor).ToList())
        };
        foreach (var (corners, group) in shaped.Select((loop, i) => (loop, boxGroups.Count + i)))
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
            int index = directions.FindIndex(d => d.Axis.IsAlmostEqualTo(along, 1e-8));
            if (index < 0)
            {
                index = directions.Count;
                directions.Add((along, across, new()));
            }
            (along, across, var faces) = directions[index];
            // Inner loops run clockwise. Concrete is on the left of the oriented edge.
            int sign = Math.Sign(g.N.CrossProduct(edge).DotProduct(across));
            double station = g.Coord(start, across) / Mm;
            double p = g.Coord(start, along) / Mm, q = g.Coord(end, along) / Mm;
            bool insetAtStart = (start - corners[(i + n - 1) % n]).CrossProduct(edge).DotProduct(g.N) > 0;
            bool insetAtEnd = edge.CrossProduct(corners[(i + 2) % n] - end).DotProduct(g.N) > 0;
            faces.Add(new(group, new(station, Math.Min(p,q), Math.Max(p,q)), sign, station,
                p < q ? insetAtStart : insetAtEnd, p < q ? insetAtEnd : insetAtStart));
        }
        foreach (var direction in directions)
        {
            var spacing = OpeningPierSpacing.ForFaces(direction.Faces, settings.A, settings.B,
                (low, high) => IsPier(g, direction.Axis, direction.Cross, low, high, settings));
            for (int i = 0; i < direction.Faces.Count; i++)
            {
                var face = direction.Faces[i];
                foreach (double offset in new[] { settings.A, settings.A + spacing[i] })
                    yield return new(direction.Axis, direction.Cross, face.AtOffset(offset), face.InsetStart, face.InsetEnd, face.Sign);
            }
        }
    }

    private bool IsPier(SlabGeometry g, XYZ axis, XYZ cross, OpeningFace first, OpeningFace second, OpeningSettings settings)
    {
        var low = first.Edge;
        var high = second.Edge;
        double minimum = 2 * settings.A + settings.B - OpeningLayout.Noise;
        double maximum = 3 * settings.A + 2 * settings.B + OpeningLayout.Noise;
        envelopeOutlines.TryGetValue(first.Group, out var firstOutlines);
        envelopeOutlines.TryGetValue(second.Group, out var secondOutlines);
        if (firstOutlines != null || secondOutlines != null)
        {
            // A bounding rectangle can be closer than the circles or grouped contours it frames.
            CurveLoop Side(OpeningRow row)
            {
                XYZ origin = g.Origin + cross * (row.Station * Mm);
                return CurveLoop.Create(new[] { Line.CreateBound(origin + axis * (row.Start * Mm), origin + axis * (row.End * Mm)) });
            }
            using var firstSide = firstOutlines == null ? Side(low) : null;
            using var secondSide = secondOutlines == null ? Side(high) : null;
            var actualGaps = from l in firstOutlines ?? new[] { firstSide! }
                             from h in secondOutlines ?? new[] { secondSide! }
                             select OpeningPier.Closest(l, h);
            if (!actualGaps.Any(p => p.Width / Mm >= minimum && p.Width / Mm <= maximum &&
                g.SegmentInside(p.First + (p.Second - p.First).Normalize() * Mm, p.Second - (p.Second - p.First).Normalize() * Mm)))
                return false;
        }
        else if (high.Station - low.Station < minimum) return false;
        double start = Math.Max(low.Start, high.Start), end = Math.Min(low.End, high.End);
        bool IsConcrete(double along)
        {
            XYZ origin = g.Origin + axis * (along * Mm);
            return g.SegmentInside(origin + cross * ((low.Station + .05) * Mm),
                origin + cross * ((high.Station - .05) * Mm));
        }
        if (IsConcrete((start + end) / 2)) return true;
        // A third cut can interrupt only part of the strip. Check the remaining intervals.
        var breaks = g.Loops.SelectMany(loop => loop).SelectMany(curve => curve.Tessellate())
            .Select(point => g.Coord(point, axis) / Mm).Where(x => x > start && x < end)
            .Concat(new[] { start, end }).Distinct().OrderBy(x => x).ToList();
        return breaks.Zip(breaks.Skip(1), (left, right) => (left + right) / 2).Any(IsConcrete);
    }
}
