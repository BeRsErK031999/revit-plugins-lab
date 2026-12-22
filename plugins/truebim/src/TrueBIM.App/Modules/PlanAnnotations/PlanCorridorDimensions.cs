namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    private sealed record Bay(Run Front, Run Start, Run End, Station Left, Station Right);

    // On the corridor side a door can be flanked by two masonry boxes.
    // Follow the outside returns, including a further box behind a common
    // lining. A hole in the backing wall is not the end of that lining.
    private bool CorridorBays(Run wall, int side, Station left, Station right)
    {
        var face = wall.Axis + side * wall.Wall.Width / 2;
        var ribs = runs.Where(r => r.Horizontal != wall.Horizontal && mainWalls.Contains(r.Wall.Id) &&
            sides.ContainsKey(r.Wall.Id) && r.Max - r.Min < FacadeDepth &&
            Math.Abs((side > 0 ? r.Min : r.Max) - face) <= Tolerance).ToList();
        if (ribs.Count < 6) return false;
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
        bool Aligned(Bay a, Bay b) => a.Front.Wall.GetTypeId() == b.Front.Wall.GetTypeId() &&
            Math.Abs(a.Front.Axis - b.Front.Axis) <= Tolerance;
        var low = bays.Where(b => b.Right.Value <= left.Value - Tolerance)
            .OrderByDescending(b => b.Right.Value).FirstOrDefault();
        var high = bays.Where(b => b.Left.Value >= right.Value + Tolerance)
            .OrderBy(b => b.Left.Value).FirstOrDefault();
        if (low == null || high == null || !Aligned(low, high) ||
            left.Value - low.Right.Value > wall.Wall.Width || high.Left.Value - right.Value > wall.Wall.Width)
            return false;
        var outer = low.Front.Axis + side * low.Front.Wall.Width / 2;
        var sheets = runs.Where(r => sides.ContainsKey(r.Wall.Id) &&
            PlanLayout.IsSheetFacing(r.Wall.Name, r.Wall.Width * 304.8)).ToList();
        bool Joined(Bay a, Bay b) => sheets.Any(s => s.Horizontal == wall.Horizontal &&
            Math.Abs(s.Axis - outer) <= a.Front.Wall.Width &&
            PlanLayout.JoinsBays(a.Left.Value, a.Right.Value, b.Left.Value, b.Right.Value,
                s.Min, s.Max, s.Wall.Width));
        var next = bays.Where(b => Aligned(b, high) && b.Left.Value > high.Right.Value)
            .OrderBy(b => b.Left.Value).FirstOrDefault();
        var previous = bays.Where(b => Aligned(b, low) && b.Right.Value < low.Left.Value)
            .OrderByDescending(b => b.Right.Value).FirstOrDefault();
        var selected = new List<Bay> { low, high };
        if (next != null && Joined(high, next)) selected.Add(next);
        if (previous != null && Joined(previous, low)) selected.Insert(0, previous);
        if (selected.Count == 2) return false;

        var row = selected.SelectMany(b => new[] { b.Left, b.Right }).ToList();
        row.Add(left);
        row.Add(right);
        var first = selected.First().Left.Value;
        var last = selected.Last().Right.Value;
        foreach (var direction in new[] { -1, 1 })
        {
            if (direction < 0 ? selected.First() == low : selected.Last() == high) continue;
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
                Math.Abs(s.Axis - outer) <= s.Wall.Width &&
                Math.Abs((direction < 0 ? s.Min : s.Max) - closing.Axis) <= Tolerance &&
                Math.Abs((direction < 0 ? s.Max : s.Min) - end) <= Tolerance)) continue;
            var edges = sides[closing.Wall.Id];
            var limit = (direction < 0 ? edges.Right : edges.Left).Station;
            var front = direction < 0 ? selected.First().Front : selected.Last().Front;
            if (Math.Abs(limit.Value - end) < front.Max - front.Min) row.Add(limit);
        }
        int before = plan.Issues.Count;
        if (!Create(row, wall.Horizontal, outer + side * 7 * plan.Paper,
            $"Коридор и стенки шахт · стена {wall.Wall.Id}", outer, keepSide: true))
        {
            plan.Issues.RemoveRange(before, plan.Issues.Count - before);
            return false;
        }
        foreach (var bay in selected)
        {
            measuredWalls.Add(bay.Start.Wall.Id);
            measuredWalls.Add(bay.End.Wall.Id);
        }
        return true;
    }
}
