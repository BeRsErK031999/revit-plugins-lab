#if REVIT2024_OR_GREATER && NET48
using Autodesk.Revit.DB;
using static TrueBIM.App.Modules.SlabReinforcement.SlabGeometry;

namespace TrueBIM.App.Modules.SlabReinforcement;

internal sealed record OpeningBarRun(XYZ Axis, XYZ Cross, OpeningRow Row, bool InsetStart = false,
    bool InsetEnd = false, bool FromContour = false);

internal sealed record SupportedOpeningRun(OpeningBarRun Run, double Lo, double Hi)
{
    internal static List<SupportedOpeningRun> Read(IEnumerable<OpeningBarRun> planned, SlabGeometry g,
        CurveLoop outer, Solid concrete, double coverToAxis, double anchor)
    {
        var result = new List<SupportedOpeningRun>();
        foreach (var run in planned.OrderBy(r => r.Row.Start))
        {
            var row = run.Row;
            XYZ axis = run.Axis, origin = g.Origin + run.Cross * (row.Station * Mm) + g.N * .5;
            var range = g.Range(axis, outer);
            using var test = Line.CreateBound(origin + axis * (range.Min - 1), origin + axis * (range.Max + 1));
            using var settings = new SolidCurveIntersectionOptions();
            using var sections = concrete.IntersectWithCurve(test, settings);
            double lo = 0, hi = 0;
            // At a reentrant corner the adjacent reveal clips the row by cover + bar radius.
            double coreStart = row.Start + (run.InsetStart ? coverToAxis : 0);
            double coreEnd = row.End - (run.InsetEnd ? coverToAxis : 0);
            for (int i = 0; i < sections.SegmentCount && coreEnd > coreStart; i++)
            {
                using var segment = sections.GetCurveSegment(i);
                double p = g.Coord(segment.GetEndPoint(0), axis) / Mm, q = g.Coord(segment.GetEndPoint(1), axis) / Mm;
                if (Math.Min(p,q) <= coreStart + .05 && Math.Max(p,q) >= coreEnd - .05)
                { lo = Math.Min(p,q); hi = Math.Max(p,q); break; }
            }
            // Collinear shoulders may share bars only within the same continuous concrete section.
            int index = hi <= lo ? -1 : result.FindIndex(r => (run.FromContour || r.Run.FromContour) &&
                r.Run.Axis.IsAlmostEqualTo(axis, 1e-8) && Math.Abs(r.Run.Row.Station - row.Station) < .001 &&
                Math.Abs(lo - r.Lo) < .001 && Math.Abs(hi - r.Hi) < .001 && row.Start <= r.Run.Row.End + 2 * anchor);
            if (index < 0) result.Add(new(run, lo, hi));
            else
            {
                var previous = result[index].Run.Row;
                result[index] = new(run with { Row = previous with { End = Math.Max(previous.End, row.End) }, FromContour = true }, lo, hi);
            }
        }
        return result;
    }
}
#endif
