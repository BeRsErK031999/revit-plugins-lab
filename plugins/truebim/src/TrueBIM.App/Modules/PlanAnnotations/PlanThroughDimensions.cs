using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    // One section through several rooms replaces short, disconnected ties.
    // The end faces must belong to the perimeter, never to a grid.
    private void ThroughRooms(bool horizontal)
    {
        if (settings.SelectionOnly || supports.Count == 0) return;
        var walls = runs.Where(r => r.Horizontal != horizontal && mainWalls.Contains(r.Wall.Id) &&
            sides.ContainsKey(r.Wall.Id)).ToList();
        if (walls.Count < 2) return;
        var start = walls.Min(r => r.Min);
        var end = walls.Max(r => r.Max);
        var min = walls.Min(r => sides[r.Wall.Id].Left.Station.Value);
        var max = walls.Max(r => sides[r.Wall.Id].Right.Station.Value);
        if (max - min < 6 * FacadeDepth) return;
        var inside = walls.Where(r => r.Axis > min + FacadeDepth && r.Axis < max - FacadeDepth &&
            r.Max - r.Min > FacadeDepth / 2 && r.Wall.Width >= 40 / 304.8).ToList();
        if (inside.Count < 2) return;
        var external = walls.Except(inside).Where(r => r.Axis <= min + FacadeDepth || r.Axis >= max - FacadeDepth).ToList();
        bool Intersects(Run run, double x)
        {
            if (x <= run.Min + Tolerance || x >= run.Max - Tolerance) return false;
            var pair = sides[run.Wall.Id];
            return OnFace(pair.Left, x) && OnFace(pair.Right, x);
        }

        Station? Limit(bool low, double x)
        {
            var edge = low ? min : max;
            var support = supports.Where(s => s.Horizontal == horizontal && (low ? s.Normal > 0 : s.Normal < 0) &&
                    Math.Abs(s.Station.Value - edge) < FacadeDepth && s.Low <= x + FacadeDepth / 2 && s.High >= x - FacadeDepth / 2)
                .OrderBy(s => Math.Abs(s.Station.Value - edge))
                .ThenBy(s => Math.Max(0, Math.Max(s.Low - x, x - s.High))).FirstOrDefault();
            return support?.Station ?? external.Where(r => Math.Abs(r.Axis - edge) < FacadeDepth && Intersects(r, x))
                .Select(r => low ? sides[r.Wall.Id].Right.Station : sides[r.Wall.Id].Left.Station).FirstOrDefault();
        }

        var cuts = new List<(double Cross, List<Run> Runs, List<Station> Stations)>();
        var candidates = new[] { start + Offset, end - Offset, start + Offset + Step, end - Offset - Step }
            .Concat(inside.SelectMany(r => new[] { 0.5, 0.25, 0.75 }.Select(f => r.Min + (r.Max - r.Min) * f)));
        foreach (var x in candidates.Distinct())
        {
            var section = inside.Where(r => Intersects(r, x)).OrderBy(r => r.Axis).ToList();
            if (section.Count < 2 || section.Count > 6) continue;
            // A structural core in the middle breaks the clear run. Do
            // not dimension across stair or lift walls as if they were void.
            if (supports.Any(s => s.Horizontal == horizontal && s.Low < x && s.High > x &&
                s.Station.Value > min + FacadeDepth && s.Station.Value < max - FacadeDepth)) continue;
            var first = Limit(true, x);
            var last = Limit(false, x);
            if (first == null || last == null) continue;
            var row = new List<Station> { first };
            foreach (var r in section)
            {
                var pair = sides[r.Wall.Id];
                if (pair.Left.Station.Value - row.Last().Value < 5 * plan.Paper) break;
                row.Add(pair.Left.Station);
                row.Add(pair.Right.Station);
            }
            if (row.Count != 1 + section.Count * 2 || last.Value - row.Last().Value < 5 * plan.Paper) continue;
            row.Add(last);
            cuts.Add((x, section, row));
        }
        var groups = cuts.GroupBy(c => Key(c.Stations.Select(s => s.Reference)))
            .OrderByDescending(g => g.First().Runs.Sum(r => r.Max - r.Min));
        foreach (var group in groups)
        {
            var cut = group.First();
            if (cut.Runs.Count(r => !measuredWalls.Contains(r.Wall.Id)) < 2) continue;
            int before = plan.Issues.Count;
            if (Create(cut.Stations, horizontal, cut.Cross, "Сквозная цепочка", cut.Cross,
                sections: group.Select(c => c.Cross).ToList()))
            {
                foreach (var run in cut.Runs) measuredWalls.Add(run.Wall.Id);
            }
            else
            {
                // A failed alternative leaves the individual ties enabled.
                plan.Issues.RemoveRange(before, plan.Issues.Count - before);
            }
        }
    }
}
