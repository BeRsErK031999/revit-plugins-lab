using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    private readonly List<(Run Run, double Min, double Max)> penetrations = [];

    private bool HasDoorInsert(Run run, double left, double right)
    {
        foreach (var id in run.Wall.FindInserts(false, false, false, false))
        {
            if (Doc.GetElement(id) is not FamilyInstance { Location: LocationPoint location } door ||
                PlanContext.CategoryOf(door) != BuiltInCategory.OST_Doors) continue;
            var centre = Along(plan.Project(location.Point), run.Horizontal);
            if (centre >= left - Tolerance && centre <= right + Tolerance) return true;
        }
        return false;
    }

    // Measure the projection of a shaft return from the partition to
    // the outer face of its lining. Never mistake the sheet thickness
    // for the depth or invent an endpoint at the wall centre line.
    private void ShaftReturns(bool shortFolds, bool atLining = false)
    {
        var frames = runs.Where(r => sides.ContainsKey(r.Wall.Id) &&
            PlanLayout.IsSheetFacing(r.Wall.Name, r.Wall.Width * 304.8)).ToList();
        foreach (var run in frames.Where(r => r.Max - r.Min < FacadeDepth))
        {
            foreach (bool low in new[] { true, false })
            {
                var start = low ? run.Min : run.Max;
                var end = low ? run.Max : run.Min;
                var contact = runs.Where(r => r.Horizontal != run.Horizontal &&
                        mainWalls.Contains(r.Wall.Id) && sides.ContainsKey(r.Wall.Id) &&
                        r.Min <= run.Axis + r.Wall.Width && r.Max >= run.Axis - r.Wall.Width)
                    .Select(r => low ? sides[r.Wall.Id].Right.Station : sides[r.Wall.Id].Left.Station)
                    .FirstOrDefault(s => Math.Abs(s.Value - start) < Tolerance);
                if (contact == null) continue;
                var fold = frames.FirstOrDefault(r => r.Horizontal != run.Horizontal &&
                    Math.Abs(r.Axis - end) < Tolerance &&
                    Math.Min(Math.Abs(r.Min - run.Axis), Math.Abs(r.Max - run.Axis)) < Tolerance);
                if (fold == null) continue;
                var tip = low ? sides[fold.Wall.Id].Right.Station : sides[fold.Wall.Id].Left.Station;
                // A short folded return can share the witness of the end
                // of a screen. A free shelf placed first can seal this gap.
                var enclosing = frames.Any(r => r.Horizontal == run.Horizontal && r != run &&
                    r.Max - r.Min > FacadeDepth &&
                    Math.Abs(r.Axis - (fold.Min + fold.Max - run.Axis)) <= Tolerance &&
                    Math.Min(Math.Abs(r.Min - fold.Axis), Math.Abs(r.Max - fold.Axis)) <= Tolerance);
                bool early = corridorReturns.Contains(run.Wall.Id) ||
                    enclosing && Math.Abs(tip.Value - contact.Value) <= 3 * plan.Paper;
                if (shortFolds != early) break;
                if (atLining)
                {
                    var bay = openingBays.FirstOrDefault(b => b.Lining == fold);
                    if (bay == null) break;
                    var side = bay.Direction;
                    var origin = RunEnd(bay.Side, -side);
                    var distance = (RunEnd(fold, -side) - origin) * side;
                    var axis = origin + side * PlanLayout.FoldSection(distance, plan.Paper);
                    var options = new[] { axis, axis + side * plan.Paper, axis + side * 2 * plan.Paper }
                        .Where(x => x > fold.Min && x < fold.Max).ToList();
                    plan.Layout.AboveShelves = true;
                    try
                    {
                        if (options.Count != 0)
                            TrySection([contact, tip], run.Horizontal, axis, $"Выступ зашивки · стена {run.Wall.Id}", options);
                    }
                    finally { plan.Layout.AboveShelves = false; }
                    break;
                }
                var sign = (fold.Min + fold.Max) / 2 < run.Axis ? 1 : -1;
                Create([contact, tip], run.Horizontal, run.Axis + sign * 4 * plan.Paper,
                    $"Выступ зашивки · стена {run.Wall.Id}", run.Axis);
                break;
            }
        }
    }

    // A partition and its acoustic lining terminate together at the door wall.
    // The jamb, the clear opening and both layers belong on one row.
    private bool LayeredReturn(Run run, Station left, Station right, double offset)
    {
        foreach (var lining in runs.Where(r => r.Horizontal != run.Horizontal && sides.ContainsKey(r.Wall.Id) &&
            PlanLayout.MatchesFilter(r.Wall.Name, "звукоизоляц|акустич|acoustic") &&
            PlanLayout.IsFinishLayer(r.Wall.Name) &&
            Math.Min(Math.Abs(r.Min - run.Axis), Math.Abs(r.Max - run.Axis)) <= run.Wall.Width + Tolerance))
        {
            var layers = sides[lining.Wall.Id];
            bool low = lining.Axis < left.Value;
            var outer = low ? layers.Left.Station : layers.Right.Station;
            var seam = low ? layers.Right.Station : layers.Left.Station;
            if (Math.Abs(outer.Value - (low ? run.Min : run.Max)) > Tolerance) continue;
            bool above = (lining.Min + lining.Max) / 2 > run.Axis;
            var wall = runs.FirstOrDefault(r => r.Horizontal == lining.Horizontal &&
                mainWalls.Contains(r.Wall.Id) && sides.ContainsKey(r.Wall.Id) &&
                Math.Abs((above ? r.Min : r.Max) - run.Axis) < run.Wall.Width + Tolerance &&
                Math.Abs((low ? sides[r.Wall.Id].Left : sides[r.Wall.Id].Right).Station.Value - seam.Value) < Tolerance);
            if (wall == null) continue;
            var pair = sides[wall.Wall.Id];
            if (low ? pair.Right.Station.Value >= left.Value : pair.Left.Station.Value <= right.Value) continue;
            // Do not jump across a second door on the same wall.
            if (byWall[run.Wall.Id].Any(f => f.Horizontal == run.Horizontal &&
                f.Station.Value > (low ? pair.Right.Station.Value : right.Value) + Tolerance &&
                f.Station.Value < (low ? left.Value : pair.Left.Station.Value) - Tolerance &&
                OnFace(f, run.Axis))) continue;
            int before = plan.Issues.Count;
            // A continuous partition can span several structural bays. On the
            // side with the lining, stop at the nearest intervening support.
            var jamb = low ? left.Value : right.Value;
            var near = low ? pair.Right.Station.Value : pair.Left.Station.Value;
            var column = supports.Where(s => s.Horizontal == run.Horizontal &&
                    PlanLayout.SeparatesJamb(jamb, near, s.Station.Value, s.Normal) &&
                    (above ? s.Low > run.Axis && s.Low <= run.Axis + 1.5 * run.Wall.Width + Tolerance :
                        s.High < run.Axis && s.High >= run.Axis - 1.5 * run.Wall.Width - Tolerance))
                .OrderBy(s => Math.Abs(s.Station.Value - jamb)).FirstOrDefault();
            if (column != null)
                return Create([left, right, column.Station], run.Horizontal, run.Axis + (above ? offset : -offset),
                    $"Проём от монолита · стена {run.Wall.Id}", run.Axis, keepSide: true);
            if (Create([left, right, pair.Left.Station, pair.Right.Station, outer], run.Horizontal,
                run.Axis + (above ? offset : -offset), $"Проём и слои перегородки · стена {run.Wall.Id}",
                run.Axis, keepSide: true))
            {
                measuredWalls.Add(wall.Wall.Id);
                return true;
            }
            plan.Issues.RemoveRange(before, plan.Issues.Count - before);
        }
        return false;
    }

    private readonly HashSet<ElementId> dimensionedSheets = [];
    private readonly List<Action> localTies = [];

    // At a flush junction use the intersecting wall, not the cut face
    // of the opening's own host. Never move the datum to a nearby layer.
    private Station? FlushReturn(Run run, Station terminal) => runs
        .Where(r => r.Horizontal != run.Horizontal && sides.ContainsKey(r.Wall.Id) &&
            Math.Min(Math.Abs(r.Min - run.Axis), Math.Abs(r.Max - run.Axis)) <= run.Wall.Width + r.Wall.Width / 2 &&
            (r.Max - r.Min > FacadeDepth || mainWalls.Contains(r.Wall.Id) &&
                PlanLayout.IsSheetFacing(run.Wall.Name, run.Wall.Width * 304.8) && r.Max - r.Min > r.Wall.Width))
        .OrderByDescending(r => mainWalls.Contains(r.Wall.Id))
        .SelectMany(r => new[] { sides[r.Wall.Id].Left.Station, sides[r.Wall.Id].Right.Station })
        .FirstOrDefault(s => Math.Abs(s.Value - terminal.Value) <= Tolerance);

    private void TiePenetrations(bool shaftRows)
    {
        foreach (var (run, min, max) in penetrations)
        {
            var id = run.Wall.Id;
            if (dimensionedSheets.Contains(id) ||
                shaftRows && !PlanLayout.IsSheetFacing(run.Wall.Name, run.Wall.Width * 304.8)) continue;
            if (!PlanLayout.MatchesFilter(run.Wall.Name, "перегород|partition")) continue;
            // Only use real return faces, including those outside the cut
            // plane. Never use a family bounding box as a dimension witness.
            var ends = byWall[id].Where(f => f.Horizontal == run.Horizontal).ToList();
            var a = ends.FirstOrDefault(f => Math.Abs(f.Station.Value - min) <= Tolerance);
            var b = ends.FirstOrDefault(f => Math.Abs(f.Station.Value - max) <= Tolerance);
            if (a == null || b == null) continue;
            if (shaftRows)
            {
                if (ShaftRibs(run, a.Station, b.Station)) dimensionedSheets.Add(id);
                continue;
            }
            // For an opening in a thin enclosure prefer the end seated
            // against masonry over a short free return or a sheet edge.
            bool low = min - run.Min <= run.Max - max;
            if (run.Wall.Width < 100 / 304.8)
            {
                var anchor = runs.Where(r => r.Horizontal != run.Horizontal && sides.ContainsKey(r.Wall.Id) &&
                        mainWalls.Contains(r.Wall.Id) && r.Wall.Width >= 100 / 304.8 &&
                        r.Min <= run.Axis + run.Wall.Width && r.Max >= run.Axis - run.Wall.Width)
                    .SelectMany(r => new[] { sides[r.Wall.Id].Left.Station, sides[r.Wall.Id].Right.Station })
                    .Where(s => Math.Abs(s.Value - run.Min) <= run.Wall.Width || Math.Abs(s.Value - run.Max) <= run.Wall.Width)
                    .Where(s => s.Value < min - Tolerance || s.Value > max + Tolerance)
                    .OrderBy(s => Math.Min(Math.Abs(s.Value - min), Math.Abs(s.Value - max))).FirstOrDefault();
                if (anchor != null && Math.Min(Math.Abs(anchor.Value - min), Math.Abs(anchor.Value - max)) <= 1500 / 304.8 &&
                    !penetrations.Any(p => p.Run == run && p.Min != min &&
                        (anchor.Value < min ? p.Max <= min && p.Max > anchor.Value : p.Min >= max && p.Min < anchor.Value)))
                {
                    var face = anchor.Value < min ? a.Station : b.Station;
                    Create([anchor, face], run.Horizontal, run.Axis + run.Wall.Width / 2 + 5 * plan.Paper,
                        $"Отверстие от примыкания · стена {id}", run.Axis);
                    continue;
                }
            }
            var jamb = low ? a.Station : b.Station;
            var limit = low ? run.Min : run.Max;
            if (Math.Abs(jamb.Value - limit) > 1500 / 304.8) continue;
            var adjacent = runs.Where(r => r.Horizontal != run.Horizontal && sides.ContainsKey(r.Wall.Id) &&
                    Math.Min(Math.Abs(r.Min - run.Axis), Math.Abs(r.Max - run.Axis)) <= run.Wall.Width + Tolerance &&
                    Math.Abs(r.Axis - limit) <= r.Wall.Width + run.Wall.Width)
                .SelectMany(r => new[] { sides[r.Wall.Id].Left.Station, sides[r.Wall.Id].Right.Station });
            var terminal = ends.Where(f => Math.Abs(f.Station.Value - limit) < run.Wall.Width + Tolerance)
                .Select(f => f.Station);
            var datum = adjacent.Concat(terminal)
                .Where(s => (jamb.Value - s.Value) * (low ? 1 : -1) > 30 / 304.8 &&
                    !penetrations.Any(p => p.Run == run && p.Min != min &&
                        (low ? p.Max <= min && p.Max > s.Value : p.Min >= max && p.Min < s.Value)))
                .OrderBy(s => Math.Abs(s.Value - jamb.Value)).FirstOrDefault();
            if (datum == null) continue;
            // A strip of acoustic lining next to a column is not the
            // clear face. Use the first return of the actual partition.
            var contact = runs.Where(r => r.Horizontal != run.Horizontal && sides.ContainsKey(r.Wall.Id) &&
                    mainWalls.Contains(r.Wall.Id) && r.Max - r.Min > FacadeDepth &&
                    Math.Min(Math.Abs(r.Min - run.Axis), Math.Abs(r.Max - run.Axis)) <= run.Wall.Width + Tolerance &&
                    Math.Abs(r.Axis - limit) <= r.Wall.Width + run.Wall.Width)
                .Select(r => low ? sides[r.Wall.Id].Right.Station : sides[r.Wall.Id].Left.Station)
                .Where(s => (jamb.Value - s.Value) * (low ? 1 : -1) > 30 / 304.8)
                .OrderBy(s => Math.Abs(s.Value - jamb.Value)).FirstOrDefault();
            if (contact != null) datum = contact;
            else if (Doc.GetElement(datum.Reference.ElementId) is Wall adjacentWall &&
                adjacentWall.Id != id && !PlanLayout.IsSheetFacing(run.Wall.Name, run.Wall.Width * 304.8))
            {
                var edge = terminal.OrderBy(s => Math.Abs(s.Value - limit)).FirstOrDefault();
                if (edge != null && Math.Abs(edge.Value - limit) < Tolerance &&
                    Math.Abs(edge.Value - jamb.Value) > 30 / 304.8) datum = edge;
            }
            var clear = Math.Abs(jamb.Value - datum.Value);
            if (clear > 1500 / 304.8 || clear < Tolerance) continue;
            var inset = run.Wall.Width / 2 + 5 * plan.Paper;
            bool sheet = PlanLayout.IsSheetFacing(run.Wall.Name, run.Wall.Width * 304.8);
            // A penetration in the facing needs a way out for its leader.
            // Put the tie to the return on the other side of the host.
            if (!sheet && sides.ContainsKey(id) && datum.Reference.ElementId != id &&
                !existing.Contains(Key([datum.Reference, jamb.Reference])) &&
                Doc.GetElement(datum.Reference.ElementId) is Wall partition &&
                runs.FirstOrDefault(r => r.Wall.Id == partition.Id && r.Horizontal != run.Horizontal) is { } turnWall)
            {
                var side = Math.Sign(turnWall.Min + turnWall.Max - 2 * run.Axis);
                var otherOpening = penetrations.Any(p => p.Run.Horizontal == run.Horizontal &&
                    (run.Axis - p.Run.Axis) * side > 0 && Math.Abs(p.Run.Axis - run.Axis) < FacadeDepth &&
                    PlanLayout.IsSheetFacing(p.Run.Wall.Name, p.Run.Wall.Width * 304.8) &&
                    p.Max > Math.Min(jamb.Value, datum.Value) + Tolerance &&
                    p.Min < Math.Max(jamb.Value, datum.Value) - Tolerance);
                if (otherOpening)
                {
                    var matching = wallOpenings[id].Where(o => !o.InLining &&
                        Coincident(o.Min, min) && Coincident(o.Max, max)).ToList();
                    var face = OuterFace(run, side).Station.Value;
                    var axis = face + side * 2 * plan.Paper;
                    if (matching.Count == 1 && OpeningPlane(matching[0].Instance, jamb.Value,
                        datum, run.Horizontal, axis) is { } plane)
                    {
                        var label = $"Отверстие у зашивки · стена {id}";
                        var row = new[] { datum, new Station(jamb.Value, plane) };
                        int before = plan.Issues.Count;
                        if (Create(row, run.Horizontal, axis, label, face, fixedSection: true)) continue;
                        plan.Issues.RemoveRange(before, plan.Issues.Count - before);
                        localTies.Add(() => Create(row, run.Horizontal, axis, label, run.Axis));
                        continue;
                    }
                }
            }
            // A short return at the end of a screen is measured from the
            // opening itself. Keep the host face only as a checked fallback.
            if (sheet && clear <= 2 * plan.Paper && wallOpenings.TryGetValue(id, out var holes) &&
                datum.Reference.ElementId != id &&
                Doc.GetElement(datum.Reference.ElementId) is Wall turn &&
                PlanLayout.IsSheetFacing(turn.Name, turn.Width * 304.8))
            {
                var matching = holes.Where(o => !o.InLining &&
                    Math.Abs((low ? o.Min : o.Max) - jamb.Value) <= Tolerance).ToList();
                if (matching.Count == 1)
                {
                    OpeningRow(run, matching[0], jamb.Value, [datum], run.Axis + inset,
                        $"Отверстие у поворота · стена {id}", jamb, keepSide: false);
                    continue;
                }
            }
            if (datum.Reference.ElementId == id && clear <= 3 * plan.Paper &&
                (!sheet || clear < max - min - Tolerance && run.Max - run.Min <= 2 * FacadeDepth))
            {
                var support = FlushReturn(run, datum);
                // Stacked openings with coincident edges have no unique
                // family witness in plan. Retain the ordinary cut-face tie.
                var matching = wallOpenings[id].Where(o => !o.InLining &&
                    Math.Abs(o.Min - min) <= Tolerance && Math.Abs(o.Max - max) <= Tolerance).ToList();
                // A narrow duct screen can end without a perpendicular wall.
                // Its terminal face still gives an unambiguous local datum.
                if (matching.Count == 1 && support == null && !sheet && run.Wall.Width < 100 / 304.8 &&
                    matching[0].Bottom > cutHeight && supports.Any(s => s.Horizontal == run.Horizontal &&
                        Math.Abs(s.Station.Value - datum.Value) <= Tolerance &&
                        (jamb.Value - datum.Value) * s.Normal > 0 && s.Low <= run.Axis && s.High >= run.Axis))
                {
                    if (OpeningPlane(matching[0].Instance, jamb.Value, datum, run.Horizontal, run.Axis) is { } plane)
                    {
                        var axis = run.Axis - inset;
                        var options = Enumerable.Range(0, 20).SelectMany(i => new[]
                            { axis - i * 0.5 * plan.Paper, run.Axis + inset + i * 0.5 * plan.Paper }).ToList();
                        int before = plan.Issues.Count;
                        if (Create([datum, new(jamb.Value, plane)], run.Horizontal, axis,
                            $"Верхнее отверстие от торца · стена {id}", run.Axis, sections: options, fixedSection: true))
                            continue;
                        plan.Issues.RemoveRange(before, plan.Issues.Count - before);
                    }
                }
                if (matching.Count == 1 && (support != null || run.Wall.Width < 100 / 304.8 &&
                    !sheet && run.Max - run.Min <= 2 * FacadeDepth))
                {
                    OpeningRow(run, matching[0], jamb.Value, [support ?? datum], run.Axis + inset,
                        $"Отверстие у торца · стена {id}", jamb, keepSide: false);
                    continue;
                }
            }
            // A tie back to the same wall can close the last route out of
            // a tight recess. Place it after the opening shelves.
            void Draw() => Create([datum, jamb], run.Horizontal, run.Axis + inset,
                $"Привязка отверстия · стена {id}", run.Axis);
            if (datum.Reference.ElementId == id && !(corridorCovers.Contains(id) && clear < 4 * plan.Paper))
                localTies.Add(Draw);
            else Draw();
        }
    }
}
