#if REVIT2024_OR_GREATER && NET48
using Autodesk.Revit.DB;
using static TrueBIM.App.Modules.SlabReinforcement.SlabGeometry;

namespace TrueBIM.App.Modules.SlabReinforcement;

internal sealed class SlabOpeningPlan
{
    internal List<OpeningBox> Groups { get; } = new();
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
        Groups.AddRange(OpeningLayout.Groups(boxes, Gap));
    }
}
#endif
