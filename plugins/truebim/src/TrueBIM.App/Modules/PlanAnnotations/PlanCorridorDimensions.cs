using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    private sealed record Bay(Run Front, Run Start, Run End, Station Left, Station Right);
    private readonly HashSet<ElementId> corridorFronts = [];
    private readonly List<Action> corridorApproaches = [];
    private sealed record CorridorSection(Run Wall, List<Run> Cuts, List<double> Positions);
    private readonly List<CorridorSection> corridorEnds = [];
    private readonly HashSet<ElementId> corridorReturns = [];

    // On the corridor side a door can be flanked by two masonry boxes.
    // Follow the outside returns, including a further box behind a common
    // lining. A hole in the backing wall is not the end of that lining.
    private List<Bay> CorridorFronts(Run wall, int side)
    {
        var face = wall.Axis + side * wall.Wall.Width / 2;
        var ribs = runs.Where(r => r.Horizontal != wall.Horizontal && mainWalls.Contains(r.Wall.Id) &&
            sides.ContainsKey(r.Wall.Id) && r.Max - r.Min < FacadeDepth &&
            Math.Abs((side > 0 ? r.Min : r.Max) - face) <= Tolerance).ToList();
        if (ribs.Count < 6) return [];
        var bays = new List<Bay>();
        foreach (var front in runs.Where(r => r.Horizontal == wall.Horizontal &&
                     mainWalls.Contains(r.Wall.Id) && (r.Axis - face) * side > Tolerance &&
                     (r.Axis - face) * side < FacadeDepth && r.Max - r.Min > r.Wall.Width * 2))
        {
            Run? ReturnAt(double x) => ribs.FirstOrDefault(r => r.Wall.GetTypeId() == front.Wall.GetTypeId() &&
                Math.Abs((side > 0 ? r.Max : r.Min) - front.Axis) <= Tolerance &&
                Math.Abs(r.Axis - x) <= r.Wall.Width / 2 + Tolerance);
            var a = ReturnAt(front.Min);
            var b = ReturnAt(front.Max);
            if (a == null || b == null || a == b) continue;
            bays.Add(new(front, a, b, sides[a.Wall.Id].Left.Station, sides[b.Wall.Id].Right.Station));
        }
        return bays.OrderBy(b => b.Left.Value).ToList();
    }

    private static bool Aligned(Bay a, Bay b) => a.Front.Wall.GetTypeId() == b.Front.Wall.GetTypeId() &&
        Math.Abs(a.Front.Axis - b.Front.Axis) <= Tolerance;

    private bool CorridorBays(Run wall, int side, Station left, Station right)
    {
        var bays = CorridorFronts(wall, side);
        var low = bays.Where(b => b.Right.Value <= left.Value - Tolerance)
            .OrderByDescending(b => b.Right.Value).FirstOrDefault();
        var high = bays.Where(b => b.Left.Value >= right.Value + Tolerance)
            .OrderBy(b => b.Left.Value).FirstOrDefault();
        if (low == null || high == null || !Aligned(low, high) ||
            left.Value - low.Right.Value > wall.Wall.Width || high.Left.Value - right.Value > wall.Wall.Width)
            return false;
        var sheets = CorridorSheets();
        var next = bays.Where(b => Aligned(b, high) && b.Left.Value > high.Right.Value)
            .OrderBy(b => b.Left.Value).FirstOrDefault();
        var previous = bays.Where(b => Aligned(b, low) && b.Right.Value < low.Left.Value)
            .OrderByDescending(b => b.Right.Value).FirstOrDefault();
        var selected = new List<Bay> { low, high };
        if (next != null && Joined(high, next, sheets, side)) selected.Add(next);
        if (previous != null && Joined(previous, low, sheets, side)) selected.Insert(0, previous);
        if (selected.Count == 2) return false;
        return PlaceCorridor(wall, side, sheets, selected, [left, right]);
    }

    private List<Run> CorridorSheets() => runs.Where(r => sides.ContainsKey(r.Wall.Id) &&
        PlanLayout.IsSheetFacing(r.Wall.Name, r.Wall.Width * 304.8)).ToList();

    private static bool Joined(Bay a, Bay b, List<Run> sheets, int side)
    {
        var outer = a.Front.Axis + side * a.Front.Wall.Width / 2;
        return sheets.Any(s => s.Horizontal == a.Front.Horizontal &&
            Math.Abs(s.Axis - outer) <= a.Front.Wall.Width &&
            (PlanLayout.JoinsBays(a.Left.Value, a.Right.Value, b.Left.Value, b.Right.Value,
                s.Min, s.Max, s.Wall.Width) ||
             PlanLayout.FoldedCover(a.Left.Value, b.Right.Value, s.Min, s.Max, s.Wall.Width,
                sheets.Where(t => t.Horizontal != s.Horizontal &&
                    Math.Min(Math.Abs(t.Min - s.Axis), Math.Abs(t.Max - s.Axis)) <= Tolerance)
                    .Select(t => t.Axis))));
    }

    // A continuous enclosure has no doorway to start the row. Require
    // three consecutive, capped bays with a physical link on both spans.
    private void ContinuousCorridors()
    {
        if (settings.SelectionOnly) return;
        var sheets = CorridorSheets();
        if (sheets.Count < 2) return;
        foreach (var wall in runs.Where(w => mainWalls.Contains(w.Wall.Id) && w.Max - w.Min > 3 * FacadeDepth))
        foreach (var side in new[] { -1, 1 })
        {
            var bays = CorridorFronts(wall, side);
            for (int i = 0; i + 2 < bays.Count; i++)
            {
                var group = bays.GetRange(i, 3);
                if (group.Any(b => corridorFronts.Contains(b.Front.Wall.Id) || !Aligned(group[0], b)) ||
                    group[0].Left.Value < wall.Min - Tolerance || group[2].Right.Value > wall.Max + Tolerance ||
                    !Joined(group[0], group[1], sheets, side) || !Joined(group[1], group[2], sheets, side)) continue;
                if (PlaceCorridor(wall, side, sheets, group, [])) break;
            }
        }
    }

    private bool PlaceCorridor(Run wall, int side, List<Run> sheets, List<Bay> selected, List<Station> jambs)
    {
        var face = wall.Axis + side * wall.Wall.Width / 2;
        var outer = selected[0].Front.Axis + side * selected[0].Front.Wall.Width / 2;
        var row = selected.SelectMany(b => new[] { b.Left, b.Right }).Concat(jambs).ToList();
        var limits = new List<(int Direction, Station Limit)>();
        var first = selected.First().Left.Value;
        var last = selected.Last().Right.Value;
        foreach (var direction in new[] { -1, 1 })
        {
            if (jambs.Count != 0 && (direction < 0 ? selected[1].Left.Value > jambs[0].Value :
                selected[selected.Count - 2].Right.Value < jambs[1].Value)) continue;
            var end = direction < 0 ? first : last;
            var closing = sheets.Where(r => r.Horizontal != wall.Horizontal &&
                    Math.Abs((side > 0 ? r.Min : r.Max) - face) <= Tolerance &&
                    (side > 0 ? r.Max - outer : outer - r.Min) > Tolerance)
                .Where(s => (s.Axis - end) * direction > Tolerance)
                .OrderBy(s => Math.Abs(s.Axis - end)).FirstOrDefault();
            if (closing == null) continue;
            // A folded edge is part of the continuous lining. Stop at
            // the masonry rather than dimensioning the sheet thickness.
            if (sheets.Any(s => s.Horizontal == wall.Horizontal &&
                Math.Abs(s.Axis - outer) <= selected.First().Front.Wall.Width &&
                Math.Abs((direction < 0 ? s.Min : s.Max) - closing.Axis) <= Tolerance &&
                ((direction < 0 ? s.Max : s.Min) - end) * direction <= Tolerance)) continue;
            var edges = sides[closing.Wall.Id];
            var limit = (direction < 0 ? edges.Right : edges.Left).Station;
            var front = direction < 0 ? selected.First().Front : selected.Last().Front;
            if (Math.Abs(limit.Value - end) >= front.Max - front.Min) continue;
            row.Add(limit);
            limits.Add((direction, limit));
        }
        int before = plan.Issues.Count;
        if (!Create(row, wall.Horizontal, outer + side * 7 * plan.Paper,
            $"Коридор и стенки шахт · стена {wall.Wall.Id}", outer, keepSide: true))
        {
            plan.Issues.RemoveRange(before, plan.Issues.Count - before);
            return false;
        }
        if (!settings.SelectionOnly)
            foreach (var (direction, limit) in limits) CorridorEnd(wall, side, direction, limit, outer);
        foreach (var bay in selected)
        {
            corridorFronts.Add(bay.Front.Wall.Id);
            measuredWalls.Add(bay.Start.Wall.Id);
            measuredWalls.Add(bay.End.Wall.Id);
        }
        if (!settings.SelectionOnly && jambs.Count > 0)
            corridorApproaches.Add(() => CorridorApproach(wall, side, outer, first, last));
        return true;
    }

    // Continue past a folded lining only if a transverse wall and the two
    // sides of a single capped partition are visible in the same section.
    private void CorridorEnd(Run wall, int side, int direction, Station limit, double outer)
    {
        double end = limit.Value;
        double cross = outer + side * 7 * plan.Paper;
        var cuts = runs.Where(r => r.Horizontal != wall.Horizontal && mainWalls.Contains(r.Wall.Id) &&
                sides.ContainsKey(r.Wall.Id) && (r.Axis - end) * direction > Tolerance &&
                r.Min < cross && r.Max > cross &&
                OnFace(sides[r.Wall.Id].Left, cross) && OnFace(sides[r.Wall.Id].Right, cross))
            .OrderBy(r => direction * r.Axis).Take(3).ToList();
        if (cuts.Count != 3 || Math.Abs(cuts[0].Axis - end) > FacadeDepth ||
            cuts[0].Wall.Width <= cuts[1].Wall.Width || cuts[1].Wall.GetTypeId() != cuts[2].Wall.GetTypeId()) return;
        var a = direction > 0 ? cuts[1] : cuts[2];
        var b = direction > 0 ? cuts[2] : cuts[1];
        var span = b.Axis - a.Axis;
        if (Math.Abs(cuts[1].Axis - cuts[0].Axis) > span ||
            supports.Any(s => s.Horizontal == wall.Horizontal &&
                s.Low < cross && s.High > cross && (s.Station.Value - end) * direction > Tolerance &&
                (cuts[2].Axis - s.Station.Value) * direction > Tolerance)) return;
        if (!runs.Any(r => r.Horizontal == wall.Horizontal && r.Wall.GetTypeId() == a.Wall.GetTypeId() &&
                PlanLayout.CorridorCap(a.Axis, b.Axis, side > 0 ? a.Max : a.Min, side > 0 ? b.Max : b.Min,
                    r.Min, r.Max, r.Axis))) return;
        var positions = Enumerable.Range(-6, 8).Select(i => cross + side * i * plan.Paper)
            .Where(x => cuts.All(r => OnFace(sides[r.Wall.Id].Left, x) && OnFace(sides[r.Wall.Id].Right, x)))
            .ToList();
        if (positions.Count == 0) return;
        corridorEnds.Add(new(wall, cuts, positions));
        corridorReturns.Add(limit.Reference.ElementId);
    }

    // Reserve the depth of the folded screen and its opening first.
    // A leader from the end row can otherwise cover both witnesses.
    private void DrawCorridorEnds()
    {
        foreach (var (wall, cuts, positions) in corridorEnds)
        {
            if (cuts.Skip(1).Any(r => measuredWalls.Contains(r.Wall.Id))) continue;
            var row = cuts.SelectMany(r => new[] { sides[r.Wall.Id].Left.Station, sides[r.Wall.Id].Right.Station });
            double section = positions[positions.Count / 2];
            int before = plan.Issues.Count;
            if (Create(row, wall.Horizontal, section, $"Торец коридора · стена {wall.Wall.Id}", section,
                    sections: positions))
                foreach (var r in cuts) measuredWalls.Add(r.Wall.Id);
            else plan.Issues.RemoveRange(before, plan.Issues.Count - before);
        }
    }

    // Split at the shaft turn. This leaves room for the transverse row
    // across the corridor and avoids dimensioning the sheet thickness.
    private void CorridorApproach(Run wall, int side, double outer, double first, double last)
    {
        double axis = outer + side * 7 * plan.Paper;
        var cuts = runs.Where(r => r.Horizontal != wall.Horizontal && mainWalls.Contains(r.Wall.Id) &&
            sides.ContainsKey(r.Wall.Id) && r.Min < axis && r.Max > axis).ToList();
        foreach (int dir in new[] { -1, 1 })
        {
            var end = dir == -1 ? first : last;
            var group = cuts.Where(r => (r.Axis - end) * dir > Tolerance)
                .OrderBy(r => dir * r.Axis).Take(3).ToList();
            if (group.Count < 3 || group.Any(r => measuredWalls.Contains(r.Wall.Id)) ||
                group[0].Wall.Width <= group[1].Wall.Width ||
                Math.Abs(group[1].Wall.Width - group[2].Wall.Width) > Tolerance ||
                Math.Abs(group[0].Axis - end) > 3 * FacadeDepth ||
                group.Skip(1).Any(r => Math.Abs((side > 0 ? r.Min : r.Max) - outer) > Tolerance)) continue;
            var row = group.SelectMany(r => new[] { sides[r.Wall.Id].Left.Station,
                sides[r.Wall.Id].Right.Station }).ToList();
            var far = group[2];
            var backing = runs.Where(r => r.Horizontal == far.Horizontal && mainWalls.Contains(r.Wall.Id) &&
                    sides.ContainsKey(r.Wall.Id) && r.Wall.Width > far.Wall.Width &&
                    Math.Abs((side > 0 ? r.Max : r.Min) - outer) <= r.Wall.Width / 2 + Tolerance &&
                    Math.Abs(r.Axis - far.Axis) < (r.Wall.Width - far.Wall.Width) / 2 + Tolerance)
                .OrderBy(r => Math.Abs(r.Axis - far.Axis)).FirstOrDefault();
            if (backing != null)
                row.Add((dir < 0 ? sides[backing.Wall.Id].Left : sides[backing.Wall.Id].Right).Station);
            if (supports.Any(s => s.Horizontal == wall.Horizontal && s.Low < axis && s.High > axis &&
                s.Station.Value > row.Min(x => x.Value) && s.Station.Value < row.Max(x => x.Value))) continue;
            var positions = Enumerable.Range(-4, 13).Select(i => axis + side * i * plan.Paper)
                .Where(x => group.All(r => OnFace(sides[r.Wall.Id].Left, x) && OnFace(sides[r.Wall.Id].Right, x)))
                .ToList();
            if (positions.Count == 0) continue;
            var section = positions.OrderBy(x => Math.Abs(x - axis)).First();
            int before = plan.Issues.Count;
            if (Create(row, wall.Horizontal, section, $"Перегородки в коридоре · стена {wall.Wall.Id}", section,
                sections: positions))
                foreach (var r in group) measuredWalls.Add(r.Wall.Id);
            else plan.Issues.RemoveRange(before, plan.Issues.Count - before);
        }
    }
}
