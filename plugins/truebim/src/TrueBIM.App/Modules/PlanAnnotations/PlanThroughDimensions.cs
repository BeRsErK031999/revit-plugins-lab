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
        var insulation = runs.Where(r => Included(r.Wall) && sides.ContainsKey(r.Wall.Id) &&
            PlanLayout.IsFinishLayer(r.Wall.Name) &&
            PlanLayout.MatchesFilter(r.Wall.Name, "утеплитель|thermal insulation")).ToList();
        // A thin insulated sill between two deeper insulated reveals
        // can be outside the core and have no concrete face behind it.
        foreach (var sill in insulation.Where(r => r.Max - r.Min > FacadeDepth))
        {
            var sidesHere = sides[sill.Wall.Id];
            var turns = insulation.Where(r => r.Horizontal != sill.Horizontal &&
                r.Wall.Width > sill.Wall.Width && r.Max - r.Min < FacadeDepth).ToList();
            if (!new[] { -1, 1 }.Any(sign => new[] { -1, 1 }.All(end => turns.Any(r =>
                Coincident(RunEnd(r, -sign), OuterFace(sill, sign).Station.Value) &&
                Coincident(OuterFace(r, end).Station.Value, RunEnd(sill, end)))))) continue;
            var middle = (sill.Min + sill.Max) / 2;
            var options = Enumerable.Range(1, 39).Select(i => sill.Min + (sill.Max - sill.Min) * i / 40)
                .Where(x => OnFace(sidesHere.Left, x) && OnFace(sidesHere.Right, x)).ToList();
            if (options.Count > 0)
                Create([sidesHere.Left.Station, sidesHere.Right.Station], !sill.Horizontal, middle,
                    $"Утепление между откосами · стена {sill.Wall.Id}", middle, sections: options, fixedSection: true);
        }
        foreach (var run in insulation.Where(r => r.Max - r.Min > FacadeDepth))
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

    private void ReturnDepths(bool atCorridorEnd)
    {
        foreach (var run in runs.Where(r => mainWalls.Contains(r.Wall.Id) && sides.ContainsKey(r.Wall.Id) &&
            !perimeterWalls.Contains(r.Wall.Id) && !measuredWalls.Contains(r.Wall.Id) &&
            !withOpenings.Contains(r.Wall.Id) && !penetrations.Any(p => p.Run == r) &&
            r.Max - r.Min > FacadeDepth && r.Wall.Width < 100 / 304.8 &&
            corridorEnds.Any(e => e.Cuts.Contains(r)) == atCorridorEnd))
        {
            var mid = (run.Max + run.Min) / 2;
            var opposite = OppositeReturn(run, mid);
            if (opposite == null || Math.Abs(opposite.Value - run.Axis) < FacadeDepth ||
                measuredWalls.Contains(opposite.Reference.ElementId)) continue;
            var pair = sides[run.Wall.Id];
            var positions = Enumerable.Range(1, 19).Select(t => run.Min + (run.Max - run.Min) * t / 20)
                .Where(x => OnFace(pair.Left, x) && OnFace(pair.Right, x)).ToList();
            int before = plan.Issues.Count;
            var row = new[] { pair.Left.Station, pair.Right.Station, opposite };
            var label = $"Глубина у проёма · стена {run.Wall.Id}";
            var bay = openingBays.FirstOrDefault(b => b.Side == run);
            if (bay != null)
            {
                var section = bay.Jamb.Axis - bay.Direction * 3.5 * plan.Paper;
                if (OnFace(pair.Left, section) && OnFace(pair.Right, section) &&
                    TrySection(row, !run.Horizontal, section, label, [section]))
                {
                    measuredWalls.Add(run.Wall.Id);
                    continue;
                }
            }
            // Inside an L-shaped bay the second row has to cross the
            // first clear of the tick at the column. Leave that clearance
            // before falling back to the full range of solid sections.
            var inset = supports.Where(s => s.Horizontal == run.Horizontal && run.Max - run.Min <= 2 * FacadeDepth &&
                    s.Low < run.Axis && s.High > run.Axis &&
                    runs.Any(r => r.Horizontal != run.Horizontal && r.Wall.GetTypeId() == run.Wall.GetTypeId() &&
                        withOpenings.Contains(r.Wall.Id) && Coincident(s.Normal > 0 ? run.Max : run.Min, r.Axis) &&
                        (Coincident(r.Min, run.Axis) || Coincident(r.Max, run.Axis))) &&
                    Coincident(s.Station.Value, s.Normal > 0 ? run.Min : run.Max))
                .Select(s => s.Station.Value + Math.Sign(s.Normal) * 1.3 * plan.Paper)
                .Where(x => OnFace(pair.Left, x) && OnFace(pair.Right, x)).ToList();
            if (inset.Count > 0 && TrySection(row, !run.Horizontal, inset[0], label, inset) ||
                Create(row, !run.Horizontal, mid, label, mid, sections: positions))
                measuredWalls.Add(run.Wall.Id);
            else plan.Issues.RemoveRange(before, plan.Issues.Count - before);
        }
    }

    // Two lightweight partitions next to a pier share one transverse row.
    // The pier ends at the shorter partition, so its remote side is not the
    // datum in this section. Prefer a return ending flush with the support.
    private void PairedPartitions()
    {
        if (settings.SelectionOnly || supports.Count == 0) return;
        var light = runs.Where(r => mainWalls.Contains(r.Wall.Id) && sides.ContainsKey(r.Wall.Id) &&
            !perimeterWalls.Contains(r.Wall.Id) && !withOpenings.Contains(r.Wall.Id) &&
            r.Max - r.Min > FacadeDepth && r.Wall.Width < 100 / 304.8).ToList();
        foreach (var run in light)
        {
            if (measuredWalls.Contains(run.Wall.Id)) continue;
            var pair = sides[run.Wall.Id];
            var horizontal = !run.Horizontal;
            var middle = (run.Min + run.Max) / 2;
            bool Cuts(Run r) => OnFace(sides[r.Wall.Id].Left, middle) && OnFace(sides[r.Wall.Id].Right, middle);
            if (!Cuts(run)) continue;
            var across = supports.Where(s => s.Horizontal == horizontal).ToList();
            var pier = across.FirstOrDefault(s =>
                (Math.Abs(s.High - run.Min) <= Tolerance || Math.Abs(s.Low - run.Max) <= Tolerance) &&
                Math.Abs(s.Station.Value - (s.Normal < 0 ? pair.Left : pair.Right).Station.Value) <= Tolerance);
            if (pier == null) continue;
            int sign = Math.Sign(pier.Normal);
            var other = light.Where(r => r.Horizontal == run.Horizontal &&
                    !measuredWalls.Contains(r.Wall.Id) && Math.Abs(r.Wall.Width - run.Wall.Width) <= Tolerance &&
                    (run.Axis - r.Axis) * sign > Tolerance && r.Min < run.Min && r.Max > run.Max && Cuts(r))
                .OrderBy(r => Math.Abs(r.Axis - run.Axis)).FirstOrDefault();
            if (other == null) continue;
            var support = across.Where(s => s.Low < middle && s.High > middle &&
                (s.Station.Value - run.Axis) * sign > Tolerance).OrderBy(s => Math.Abs(s.Station.Value - run.Axis))
                .FirstOrDefault();
            if (support == null || support.Normal * sign >= 0 ||
                across.Any(s => s.Low < middle && s.High > middle && (s.Station.Value - run.Axis) * sign < 0 &&
                    (s.Station.Value - other.Axis) * sign > 0)) continue;
            var join = runs.FirstOrDefault(r => r.Horizontal == horizontal && mainWalls.Contains(r.Wall.Id) &&
                byWall.ContainsKey(r.Wall.Id) && Math.Abs(r.Axis - (pier.High <= run.Min + Tolerance ?
                    run.Max : run.Min)) <= r.Wall.Width / 2 + Tolerance &&
                r.Min < run.Axis && r.Max > run.Axis &&
                Math.Abs((sign < 0 ? r.Min : r.Max) - support.Station.Value) <= Tolerance);
            if (join == null) continue;
            var datum = byWall[join.Wall.Id].FirstOrDefault(f => f.Horizontal == horizontal &&
                Math.Abs(f.Station.Value - support.Station.Value) <= Tolerance && OnFace(f, join.Axis));
            if (datum == null) continue;
            var far = sides[other.Wall.Id];
            var positions = Enumerable.Range(1, 19).Select(t => run.Min + (run.Max - run.Min) * t / 20)
                .Where(x => OnFace(pair.Left, x) && OnFace(pair.Right, x) &&
                    OnFace(far.Left, x) && OnFace(far.Right, x) && x > support.Low && x < support.High).ToList();
            var before = plan.Issues.Count;
            if (Create([datum.Station, pair.Left.Station, pair.Right.Station, far.Left.Station, far.Right.Station],
                horizontal, middle, $"Пара перегородок · стена {run.Wall.Id}", middle, sections: positions))
            {
                measuredWalls.Add(run.Wall.Id);
                measuredWalls.Add(other.Wall.Id);
            }
            else plan.Issues.RemoveRange(before, plan.Issues.Count - before);
        }
    }

    // At a short end partition against a boxed shaft, pick up its projecting
    // face. The section stops at the back of the partition instead of spanning
    // the empty area all the way to the opposite facade.
    private bool ShaftEnd(Run end, List<Station> section, bool high, double cross)
    {
        if (end.Max - end.Min > FacadeDepth || end.Wall.Width >= 100 / 304.8) return false;
        var pair = sides[end.Wall.Id];
        var back = high ? pair.Right.Station.Value : pair.Left.Station.Value;
        var edge = high ? pair.Left.Station.Value : pair.Right.Station.Value;
        var sign = high ? 1 : -1;
        var caps = runs.Where(r => r.Horizontal != end.Horizontal && mainWalls.Contains(r.Wall.Id) &&
            sides.ContainsKey(r.Wall.Id) && r.Max - r.Min < FacadeDepth &&
            (Math.Abs(sides[r.Wall.Id].Left.Station.Value - end.Max) <= Tolerance ||
             Math.Abs(sides[r.Wall.Id].Right.Station.Value - end.Min) <= Tolerance));
        foreach (var cap in caps)
        {
            double outer = (high ? cap.Max : cap.Min) + sign * cap.Wall.Width / 2;
            if (Math.Abs(outer - back) > Tolerance) continue;
            var other = runs.FirstOrDefault(r => r.Horizontal == end.Horizontal &&
                r.Wall.GetTypeId() == cap.Wall.GetTypeId() && sides.ContainsKey(r.Wall.Id) &&
                Math.Abs(r.Axis - (high ? cap.Min : cap.Max)) <= Tolerance &&
                Math.Min(Math.Abs(r.Min - cap.Axis), Math.Abs(r.Max - cap.Axis)) <= Tolerance);
            if (other == null) continue;
            var front = (high ? sides[other.Wall.Id].Left : sides[other.Wall.Id].Right).Station;
            var row = section.OrderBy(s => sign * s.Value).ToList();
            if (!PlanLayout.ShaftEndFits(sign * row[row.Count - 4].Value, sign * front.Value,
                sign * edge, sign * back, sign * row.Last().Value)) continue;
            row.RemoveAt(row.Count - 1);
            row.Insert(row.Count - 2, front);
            int before = plan.Issues.Count;
            if (Create(row, !end.Horizontal, cross, $"Зашивка у шахты · стена {end.Wall.Id}", cross)) return true;
            plan.Issues.RemoveRange(before, plan.Issues.Count - before);
        }
        return false;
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
            bool placed = ShaftEnd(cut.Runs.Last(), cut.Stations, true, cut.Cross) ||
                ShaftEnd(cut.Runs.First(), cut.Stations, false, cut.Cross);
            // A shaft enclosure narrows the clear corridor. Include the
            // finished faces, not a pair of 12.5 mm sheet thicknesses.
            foreach (var section in group)
            {
                if (placed) break;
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
