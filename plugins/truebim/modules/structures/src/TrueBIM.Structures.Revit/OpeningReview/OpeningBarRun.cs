#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Slabs.OpeningReview;
using Autodesk.Revit.DB;
using static TrueBIM.Structures.Revit.OpeningReview.SlabGeometry;

namespace TrueBIM.Structures.Revit.OpeningReview;

internal sealed record OpeningBarRun(XYZ Axis, XYZ Cross, OpeningRow Row, bool InsetStart = false,
    bool InsetEnd = false, int Side = 1);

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
            // A break in the concrete keeps collinear bars independent even when their anchorage overlaps.
            int index = hi <= lo ? -1 : result.FindIndex(r => r.Run.Axis.IsAlmostEqualTo(axis, 1e-8) &&
                r.Run.Row.Meets(row, anchor) && Math.Abs(lo - r.Lo) < .001 && Math.Abs(hi - r.Hi) < .001);
            if (index < 0) result.Add(new(run, lo, hi));
            else
            {
                var previous = result[index];
                result[index] = previous with { Run = previous.Run with { Row = previous.Run.Row.Union(row) } };
            }
        }
        return result;
    }
}
