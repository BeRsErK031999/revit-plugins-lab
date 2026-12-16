using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    // Inside a stair enclosure the insulation is on the room side of
    // the concrete. Dimension the thickness of each long strip once.
    private void InteriorInsulation()
    {
        if (supports.Count == 0) return;
        var core = runs.Where(r => sides.ContainsKey(r.Wall.Id) && mainWalls.Contains(r.Wall.Id)).ToList();
        if (core.Count == 0) return;
        foreach (var run in runs.Where(r => Included(r.Wall) && sides.ContainsKey(r.Wall.Id) &&
            r.Max - r.Min > FacadeDepth && PlanLayout.IsFinishLayer(r.Wall.Name) &&
            PlanLayout.MatchesFilter(r.Wall.Name, "утеплитель|thermal insulation")))
        {
            var pair = sides[run.Wall.Id];
            var parallel = core.Where(r => r.Horizontal == run.Horizontal).ToList();
            if (!parallel.Any(r => r.Axis < run.Axis) || !parallel.Any(r => r.Axis > run.Axis)) continue;
            bool Lined(Support s) => s.Horizontal != run.Horizontal &&
                Math.Abs(s.Station.Value - (s.Normal > 0 ? pair.Left : pair.Right).Station.Value) < Tolerance &&
                Math.Min(run.Max, s.High) - Math.Max(run.Min, s.Low) > FacadeDepth;
            if (!supports.Any(Lined)) continue;
            var middle = (run.Min + run.Max) / 2;
            var sections = new[] { 0.25, 0.75, 0.125, 0.875, 0.375, 0.625 }
                .Select(t => run.Min + (run.Max - run.Min) * t)
                .Where(x => OnFace(pair.Left, x) && OnFace(pair.Right, x)).ToList();
            Create([pair.Left.Station, pair.Right.Station], !run.Horizontal, middle,
                $"Внутреннее утепление · стена {run.Wall.Id}", middle, sections: sections);
        }
    }

    private void ReturnDepths()
    {
        foreach (var run in runs.Where(r => mainWalls.Contains(r.Wall.Id) && sides.ContainsKey(r.Wall.Id) &&
            !perimeterWalls.Contains(r.Wall.Id) && !measuredWalls.Contains(r.Wall.Id) &&
            !withOpenings.Contains(r.Wall.Id) && !penetrations.Any(p => p.Run == r) &&
            r.Max - r.Min > FacadeDepth && r.Wall.Width < 100 / 304.8))
        {
            var mid = (run.Max + run.Min) / 2;
            var opposite = OppositeReturn(run, mid);
            if (opposite == null || Math.Abs(opposite.Value - run.Axis) < FacadeDepth ||
                measuredWalls.Contains(opposite.Reference.ElementId)) continue;
            var pair = sides[run.Wall.Id];
            var positions = Enumerable.Range(1, 19).Select(t => run.Min + (run.Max - run.Min) * t / 20)
                .Where(x => OnFace(pair.Left, x) && OnFace(pair.Right, x)).ToList();
            int before = plan.Issues.Count;
            if (Create([pair.Left.Station, pair.Right.Station, opposite], !run.Horizontal, mid,
                $"Глубина у проёма · стена {run.Wall.Id}", mid, sections: positions))
                measuredWalls.Add(run.Wall.Id);
            else plan.Issues.RemoveRange(before, plan.Issues.Count - before);
        }
    }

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
        var linings = runs.Where(r => r.Horizontal != horizontal && sides.ContainsKey(r.Wall.Id) &&
            PlanLayout.IsSheetFacing(r.Wall.Name, r.Wall.Width * 304.8)).ToList();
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
        // Door and duct openings often cover all three quarter points.
        // Also sample the solid portions between the actual jambs.
        var candidates = new[] { start + Offset, end - Offset, start + Offset + Step, end - Offset - Step }
            .Concat(inside.SelectMany(r => new[] { 0.5, 0.25, 0.75 }.Select(f => r.Min + (r.Max - r.Min) * f)))
            .Concat(inside.SelectMany(r => byWall[r.Wall.Id].Where(f => f.Horizontal != horizontal)
                .SelectMany(f => new[] { f.Station.Value - 4 * plan.Paper, f.Station.Value + 4 * plan.Paper })));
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
            .OrderByDescending(g => g.Any(c => Math.Abs(c.Cross - start - Offset) < Tolerance ||
                Math.Abs(c.Cross - end + Offset) < Tolerance))
            .ThenByDescending(g => g.First().Runs.Sum(r => r.Max - r.Min));
        foreach (var group in groups)
        {
            var cut = group.First();
            if (cut.Runs.All(r => measuredWalls.Contains(r.Wall.Id))) continue;
            int before = plan.Issues.Count;
            bool placed = false;
            // A shaft enclosure narrows the clear corridor. Include the
            // finished faces, not a pair of 12.5 mm sheet thicknesses.
            foreach (var section in group)
            {
                var hits = linings.Where(r => Intersects(r, section.Cross)).OrderBy(r => r.Axis).ToList();
                if (hits.Count < 2) continue;
                var row = section.Stations.ToList();
                for (int i = section.Runs.Count - 1; i > 0; i--)
                {
                    var near = row[i * 2];
                    var far = row[i * 2 + 1];
                    var between = hits.Where(r => r.Axis > near.Value && r.Axis < far.Value).ToList();
                    if (between.Count != 2) continue;
                    var a = sides[between[0].Wall.Id].Right.Station;
                    var b = sides[between[1].Wall.Id].Left.Station;
                    if (a.Value - near.Value > FacadeDepth || far.Value - b.Value > FacadeDepth ||
                        b.Value - a.Value < FacadeDepth || a.Value < near.Value + Tolerance ||
                        b.Value > far.Value - Tolerance) continue;
                    row.InsertRange(i * 2 + 1, [a, b]);
                }
                if (row.Count == section.Stations.Count) continue;
                placed = Create(row, horizontal, section.Cross, "Сквозная цепочка по зашивкам", section.Cross);
                if (placed) break;
                plan.Issues.RemoveRange(before, plan.Issues.Count - before);
            }
            if (placed || Create(cut.Stations, horizontal, cut.Cross, "Сквозная цепочка", cut.Cross,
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
