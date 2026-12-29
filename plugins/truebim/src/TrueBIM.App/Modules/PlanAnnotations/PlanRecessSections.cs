namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    // Project the three wall returns onto the dimension direction.
    // The short wall stops at the connector and the other runs away from it.
    public static bool SteppedPartition(double step, double width, double start, double end,
        double leg, double reach)
    {
        const double tolerance = 0.5 / 304.8;
        return width > tolerance && step > width + tolerance && start < -tolerance &&
            end > tolerance && leg > step + tolerance && reach > leg + tolerance;
    }
}

internal sealed partial class PlanDimensions
{
    private void RecessSections()
    {
        if (settings.SelectionOnly || supports.Count == 0) return;
        var walls = runs.Where(r => sides.ContainsKey(r.Wall.Id) && mainWalls.Contains(r.Wall.Id) &&
            !perimeterWalls.Contains(r.Wall.Id)).ToList();
        var sheets = runs.Where(r => sides.ContainsKey(r.Wall.Id) &&
            PlanLayout.IsSheetFacing(r.Wall.Name, r.Wall.Width * 304.8)).ToList();
        OffsetPartitions(walls);
        RecessWidths(walls, sheets);
    }

    // Follow a stepped wall from a short return across the recess to
    // the opposite support. Keep the two faces on the common straight leg.
    private void OffsetPartitions(List<Run> walls)
    {
        foreach (var join in walls.Where(r => r.Max - r.Min < FacadeDepth &&
            !withOpenings.Contains(r.Wall.Id)))
        {
            var same = walls.Where(r => r.Wall.GetTypeId() == join.Wall.GetTypeId()).ToList();
            var across = same.Where(r => r.Horizontal != join.Horizontal).ToList();
            foreach (int dir in new[] { -1, 1 })
            foreach (int sign in new[] { -1, 1 })
            {
                var start = across.FirstOrDefault(r => Coincident(r.Axis, RunEnd(join, -dir)) &&
                    Coincident(RunEnd(r, sign), join.Axis));
                var leg = across.FirstOrDefault(r => Coincident(r.Axis, RunEnd(join, dir)) &&
                    Coincident(RunEnd(r, -sign), join.Axis));
                if (start == null || leg == null || measuredWalls.Contains(leg.Wall.Id)) continue;
                var stop = same.FirstOrDefault(r => r.Horizontal == join.Horizontal &&
                    Coincident(r.Axis, RunEnd(leg, sign)) && Coincident(RunEnd(r, -dir), leg.Axis));
                if (stop == null || !PlanLayout.SteppedPartition((leg.Axis - start.Axis) * dir,
                    join.Wall.Width, (RunEnd(start, -sign) - join.Axis) * sign,
                    (stop.Axis - join.Axis) * sign, leg.Max - leg.Min, stop.Max - stop.Min)) continue;
                var near = OuterFace(leg, -dir);
                var far = OuterFace(leg, dir);
                var finish = RunEnd(stop, dir);
                var concreteEnd = supports.Where(s => s.Horizontal == join.Horizontal && s.Normal * dir < 0 &&
                    Coincident(s.Station.Value, finish) && s.Low <= stop.Axis + Tolerance &&
                    s.High >= stop.Axis - Tolerance).ToList();
                var end = concreteEnd.Count == 1 ? concreteEnd[0].Station :
                    byWall[stop.Wall.Id].FirstOrDefault(f => f.Horizontal == stop.Horizontal &&
                        Coincident(f.Station.Value, finish) && OnFace(f, stop.Axis))?.Station;
                if (end == null) continue;
                var low = OuterFace(join, sign).Station.Value;
                var span = OuterFace(stop, -sign).Station.Value - low;
                if (sign * span <= Tolerance) continue;
                var sections = Enumerable.Range(1, 49).Select(i => low + span * i / 50)
                    .Where(x => OnFace(near, x) && OnFace(far, x)).ToList();
                if (sections.Count == 0) continue;
                // Bias the section towards the step. The far side often
                // has a thin partition with its own outside thickness label.
                if (TrySection([OuterFace(start, -dir).Station, near.Station, far.Station, end],
                    join.Horizontal, low + span * 0.30, $"Уступ перегородки · стена {leg.Wall.Id}", sections))
                    measuredWalls.Add(leg.Wall.Id);
            }
        }
    }

    // A lining starts on a transverse return. Measure both the width
    // of the box and the remaining length to the free edge of the sheet.
    private void RecessWidths(List<Run> walls, List<Run> sheets)
    {
        foreach (var sheet in sheets.Where(r => r.Max - r.Min < FacadeDepth))
        foreach (int dir in new[] { 1, -1 })
        {
            var edge = RunEnd(sheet, -dir);
            var ends = walls.Where(r => r.Horizontal != sheet.Horizontal &&
                Coincident(OuterFace(r, dir).Station.Value, edge) && r.Min < sheet.Axis && r.Max > sheet.Axis &&
                r.Max - r.Min < FacadeDepth).ToList();
            if (ends.Count != 1) continue;
            var end = ends[0];
            var back = walls.FirstOrDefault(r => r.Horizontal == sheet.Horizontal &&
                r.Wall.GetTypeId() == end.Wall.GetTypeId() && Coincident(RunEnd(r, dir), end.Axis) &&
                (Coincident(r.Axis, end.Min) || Coincident(r.Axis, end.Max)));
            if (back == null) continue;
            var bases = walls.Where(r => r.Horizontal == end.Horizontal && r.Wall.Width > end.Wall.Width &&
                Coincident(OuterFace(r, dir).Station.Value, RunEnd(back, -dir)) &&
                r.Min < sheet.Axis && r.Max > sheet.Axis).ToList();
            if (bases.Count != 1) continue;
            var sign = Math.Sign((bases[0].Min + bases[0].Max) / 2 - sheet.Axis);
            if (sign == 0) continue;
            var outer = OuterFace(bases[0], dir);
            var stop = byWall[sheet.Wall.Id].FirstOrDefault(f => f.Horizontal == sheet.Horizontal &&
                Coincident(f.Station.Value, RunEnd(sheet, dir)) && OnFace(f, sheet.Axis));
            if (stop == null) continue;
            var side = RunEnd(end, sign);
            var sections = Enumerable.Range(0, 40).Select(i => side + sign * i * plan.Paper / 4)
                .Where(x => OnFace(outer, x)).ToList();
            if (sections.Count == 0) continue;
            TrySection([outer.Station, OuterFace(end, dir).Station, stop.Station],
                sheet.Horizontal, side + sign * 4 * plan.Paper,
                $"Зашивка у торца · стена {sheet.Wall.Id}", sections);
        }
    }
}
