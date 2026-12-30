using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    private readonly HashSet<ElementId> withOpenings = [];
    private readonly HashSet<ElementId> mainWalls = [];
    private readonly HashSet<ElementId> concrete = [];
    private readonly Dictionary<ElementId, List<WallFace>> byWall = [];
    private readonly Dictionary<ElementId, (WallFace Left, WallFace Right)> sides = [];
    private sealed record WallOpening(FamilyInstance Instance, double Min, double Max, double Bottom, bool InLining);
    private readonly Dictionary<ElementId, List<WallOpening>> wallOpenings = [];

    private void IndexWalls()
    {
        ReadSupports();
        foreach (var group in faces.GroupBy(f => f.Wall)) byWall[group.Key] = group.ToList();
        foreach (var run in runs)
        {
            var wall = run.Wall;
            if (!byWall.TryGetValue(wall.Id, out var surfaces)) continue;
            var material = wall.WallType.get_Parameter(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM)?.AsElementId();
            var name = wall.Name + " " + (material == null ? "" : Doc.GetElement(material)?.Name);
            if (PlanLayout.IsMonolithic(name)) concrete.Add(wall.Id);
            else if (!PlanLayout.IsFinishLayer(wall.Name) &&
                !PlanLayout.IsSheetFacing(wall.Name, wall.Width * 304.8))
                mainWalls.Add(wall.Id);

            // The location curve may lie on the core boundary. Only accept two
            // real side faces whose distance agrees with the type's width.
            var edges = surfaces.Where(f => f.Horizontal != run.Horizontal &&
                Math.Abs(f.Station.Value - run.Axis) <= wall.Width + Tolerance)
                .OrderBy(f => f.Station.Value).ToList();
            var pair = (from l in edges
                        from r in edges
                        where Math.Abs(r.Station.Value - l.Station.Value - wall.Width) <= Tolerance
                        orderby l.Face.Area + r.Face.Area descending
                        select (Left: l, Right: r)).FirstOrDefault();
            if (pair.Left != null) sides[wall.Id] = pair;
        }

        // Include only actual openings visible on this view. A hole below the
        // cut plane still leaves two referenceable jambs on its host wall.
        foreach (var hole in plan.Visible.OfType<FamilyInstance>())
        {
            if (PlanContext.CategoryOf(hole) != BuiltInCategory.OST_GenericModel ||
                hole.Host is not Wall wall || !byWall.ContainsKey(wall.Id) ||
                Doc.GetElement(hole.LevelId) is Level floor &&
                    Math.Abs(floor.ProjectElevation - View.GenLevel.ProjectElevation) > Tolerance ||
                !PlanLayout.MatchesFilter(hole.Symbol.FamilyName, "отверст|проём|проем|opening")) continue;
            var run = runs.First(r => r.Wall.Id == wall.Id);
            bool inLining = !mainWalls.Contains(wall.Id) && !PlanLayout.IsSheetFacing(wall.Name, wall.Width * 304.8);
            if (inLining && (!PlanLayout.IsFinishLayer(wall.Name) || !sides.ContainsKey(wall.Id))) continue;
            var locations = new List<double>();
            var bottom = double.MaxValue;
            try
            {
                foreach (var item in hole.get_Geometry(new Options { IncludeNonVisibleObjects = true }))
                {
                    if (item is not GeometryInstance instance) continue;
                    foreach (var line in instance.GetSymbolGeometry().OfType<Line>().Where(l => l.IsBound))
                    {
                        var a = instance.Transform.OfPoint(line.GetEndPoint(0));
                        var b = instance.Transform.OfPoint(line.GetEndPoint(1));
                        if (Math.Min(a.Z, b.Z) < View.GenLevel.ProjectElevation - Tolerance) continue;
                        bottom = Math.Min(bottom, Math.Min(a.Z, b.Z));
                        locations.Add(Along(plan.Project(a), run.Horizontal));
                        locations.Add(Along(plan.Project(b), run.Horizontal));
                    }
                }
            }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Exception ex) when (hole.IsValidObject)
            {
                plan.Issues.Add($"Грани отверстия · ID {hole.Id} · {ex.Message}");
                continue;
            }
            if (locations.Count < 2 || locations.Max() - locations.Min() <= Tolerance) continue;
            var min = locations.Min();
            var max = locations.Max();
            if (!inLining && TryRoundCut(hole, run, min, max, out var sill)) bottom = sill;
            if (settings.BelowPartitionCut && PlanLayout.AboveBrickPartitionCut(wall.Name, bottom, cutHeight)) continue;
            if (inLining)
            {
                // A high vent can belong to the separate insulation layer. Keep its
                // family as the witness, but take the datum from the adjoining bay.
                var layer = sides[wall.Id];
                var backing = runs.Where(r => r.Horizontal == run.Horizontal && mainWalls.Contains(r.Wall.Id) &&
                    sides.TryGetValue(r.Wall.Id, out var faces) &&
                    PlanLayout.BacksOpening(layer.Left.Station.Value, layer.Right.Station.Value,
                        faces.Left.Station.Value, faces.Right.Station.Value, r.Min, r.Max, min, max)).Take(2).ToList();
                if (backing.Count != 1) continue;
                run = backing[0];
            }
            else penetrations.Add((run, min, max));
            if (plan.Bounds(hole) is { } bounds) plan.Layout.Opening(bounds);
            if (!wallOpenings.TryGetValue(run.Wall.Id, out var list)) wallOpenings[run.Wall.Id] = list = [];
            list.Add(new(hole, min, max, bottom, inLining));
        }
    }

    private void ExtendFacade(List<Station> row, Run sample, bool horizontal)
    {
        // Return walls perpendicular to this row are not members of its axis group.
        var ends = runs.Where(r => r.Horizontal != horizontal && Included(r.Wall) &&
            r.Wall.GetTypeId() == sample.Wall.GetTypeId() && sides.ContainsKey(r.Wall.Id) &&
            r.Min <= sample.Axis + sample.Wall.Width && r.Max >= sample.Axis - sample.Wall.Width)
            .SelectMany(r => new[] { sides[r.Wall.Id].Left, sides[r.Wall.Id].Right })
            .OrderBy(f => f.Station.Value).ToList();
        if (ends.Count == 0) return;
        var first = ends.First().Station;
        var last = ends.Last().Station;
        if (first.Value < row[0].Value - Tolerance) row.Insert(0, first);
        if (last.Value > row.Last().Value + Tolerance) row.Add(last);
    }

    private void ExtendFacadeCorner(List<Station> row, bool horizontal, double boundary)
    {
        // A blind insulated end can continue past the last cladding
        // return. Include its outside corner only where two actual
        // perpendicular layers meet at the same termination.
        var layers = runs.Where(r => Included(r.Wall) && PlanLayout.IsFinishLayer(r.Wall.Name) &&
            sides.ContainsKey(r.Wall.Id)).ToList();
        foreach (var sign in new[] { -1, 1 })
        {
            double outer = sign < 0 ? row.First().Value : row.Last().Value;
            var corner = layers.Where(r => r.Horizontal != horizontal &&
                    (r.Axis - outer) * sign > Tolerance &&
                    Math.Min(Math.Abs(r.Min - boundary), Math.Abs(r.Max - boundary)) < FacadeDepth)
                .Select(r => (Run: r, Pair: sides[r.Wall.Id]))
                .OrderByDescending(x => x.Run.Axis * sign)
                .FirstOrDefault(x => layers.Any(other => other.Horizontal == horizontal &&
                    Math.Abs((sign < 0 ? other.Min : other.Max) -
                        (sign < 0 ? x.Pair.Right : x.Pair.Left).Station.Value) < Tolerance &&
                    Math.Abs(other.Axis - boundary) < FacadeDepth &&
                    other.Axis >= x.Run.Min - Tolerance && other.Axis <= x.Run.Max + Tolerance));
            if (corner.Run == null)
            {
                // At a projecting end panel the return abuts its inner face.
                // Follow the same two finishing layers in either orientation.
                var cap = layers.Where(r => r.Horizontal != horizontal &&
                        Math.Min(Math.Abs(r.Min - boundary), Math.Abs(r.Max - boundary)) < FacadeDepth)
                    .Select(r => (Run: r, Pair: sides[r.Wall.Id]))
                    .Where(x => x.Pair.Left.Station.Value < outer && x.Pair.Right.Station.Value > outer &&
                        layers.Any(other => other.Horizontal == horizontal &&
                            Math.Min(Math.Abs(sides[other.Wall.Id].Left.Station.Value - x.Run.Max),
                                Math.Abs(sides[other.Wall.Id].Right.Station.Value - x.Run.Min)) < Tolerance &&
                            Math.Abs(other.Axis - boundary) < FacadeDepth &&
                            Math.Abs((sign < 0 ? other.Min : other.Max) - outer) < FacadeDepth))
                    .Select(x => sign < 0 ? x.Pair.Left.Station : x.Pair.Right.Station)
                    .OrderBy(x => Math.Abs(x.Value - outer)).FirstOrDefault();
                if (cap != null && (cap.Value - outer) * sign > Tolerance)
                    row.Insert(sign < 0 ? 0 : row.Count, cap);
                continue;
            }
            var a = corner.Pair.Left.Station;
            var b = corner.Pair.Right.Station;
            if (sign < 0 && outer > b.Value + Tolerance) row.InsertRange(0, [a, b]);
            if (sign > 0 && outer < a.Value - Tolerance) row.AddRange([a, b]);
            // The final facing can overlap the return. In that case the
            // inside face is behind the last reveal, only the tip extends it.
            if (sign < 0 && a.Value < outer - Tolerance && outer <= b.Value + Tolerance) row.Insert(0, a);
            if (sign > 0 && b.Value > outer + Tolerance && outer >= a.Value - Tolerance) row.Add(b);
        }
    }

    private void Openings(Run run, bool perimeter, int sign)
    {
        var id = run.Wall.Id;
        var ends = byWall[id].Where(f => f.Horizontal == run.Horizontal).ToList();
        var cut = PlanLayout.DistinctStations(ends.Where(f => OnFace(f, run.Axis)), f => f.Station.Value);
        // Keep the doorway close enough to leave the adjacent corridor row clear.
        bool atEnd = corridorEnds.Any(e => e.Cuts[0].Wall.Id == id) || corridorEndWalls.Contains(id);
        var inset = atEnd || corridorCuts.Contains(id) ? 5 : steppedPartitions.Contains(id) ? 7 : 10;
        double offset = Math.Min(Offset, inset * plan.Paper) + run.Wall.Width / 2;
        var returns = new List<(double Limit, int Side, Station From, Station To)>();
        if (wallOpenings.TryGetValue(id, out var openings))
        {
            foreach (var opening in openings)
            {
                if (opening.InLining && !perimeter) continue;
                if (!PlanLayout.DimensionOpening(perimeter, opening.Bottom, cutHeight)) continue;
                if (perimeter)
                {
                    FacadeOpening(run, sign, opening, ends);
                    continue;
                }
                var a = ends.FirstOrDefault(e => Math.Abs(e.Station.Value - opening.Min) <= Tolerance);
                var b = ends.FirstOrDefault(e => Math.Abs(e.Station.Value - opening.Max) <= Tolerance);
                if (a == null || b == null)
                {
                    if (roundCuts.Contains(opening.Instance.Id)) RoundWidth(run, opening, sign, offset);
                    continue;
                }
                bool left = opening.Min - run.Min <= run.Max - opening.Max;
                var start = left ? a.Station : b.Station;
                // Follow the recess up to a perpendicular partition on the same
                // pier. The next cut opening is the limit, never jump across it.
                var limit = left
                    ? cut.Where(f => f.Station.Value > opening.Max + Tolerance).Select(f => f.Station.Value).DefaultIfEmpty(run.Max).Min()
                    : cut.Where(f => f.Station.Value < opening.Min - Tolerance).Select(f => f.Station.Value).DefaultIfEmpty(run.Min).Max();
                var neighbours = runs.Where(r => r.Horizontal != run.Horizontal && mainWalls.Contains(r.Wall.Id) &&
                        sides.ContainsKey(r.Wall.Id) &&
                        Math.Min(Math.Abs(r.Min - run.Axis), Math.Abs(r.Max - run.Axis)) <= run.Wall.Width + Tolerance)
                    .Where(r => left ? sides[r.Wall.Id].Left.Station.Value >= opening.Max - Tolerance && sides[r.Wall.Id].Right.Station.Value < limit :
                        sides[r.Wall.Id].Right.Station.Value <= opening.Min + Tolerance && sides[r.Wall.Id].Left.Station.Value > limit)
                    .GroupBy(r => (r.Min + r.Max) / 2 < run.Axis ? -1 : 1);
                foreach (var group in neighbours)
                {
                    var neighbour = group.OrderBy(r => Math.Abs(r.Axis - limit)).First();
                    var pair = sides[neighbour.Wall.Id];
                    var side = group.Key;
                    // A short return closes a shaft on the corridor side. Its
                    // outside face belongs to the opening row on that side only.
                    if (neighbour.Max - neighbour.Min <= 4 * neighbour.Wall.Width)
                    {
                        var from = left ? b.Station : a.Station;
                        var to = left ? pair.Right.Station : pair.Left.Station;
                        // The other end of the parallel wall can lie between the
                        // hole and the door. Do not span across the shaft end.
                        var end = side < 0 ? neighbour.Min : neighbour.Max;
                        var parallel = runs.FirstOrDefault(r => r.Horizontal == run.Horizontal &&
                            r.Wall.GetTypeId() == neighbour.Wall.GetTypeId() && Math.Abs(r.Axis - end) < Tolerance &&
                            Math.Abs((left ? r.Max : r.Min) - neighbour.Axis) < Tolerance);
                        if (parallel != null)
                        {
                            var other = runs.FirstOrDefault(r => r.Horizontal != run.Horizontal &&
                                r.Wall.GetTypeId() == neighbour.Wall.GetTypeId() && sides.ContainsKey(r.Wall.Id) &&
                                Math.Abs(r.Axis - (left ? parallel.Min : parallel.Max)) < Tolerance &&
                                Math.Abs((side < 0 ? r.Min : r.Max) - end) < Tolerance);
                            if (other != null)
                            {
                                var far = left ? sides[other.Wall.Id].Left.Station : sides[other.Wall.Id].Right.Station;
                                if ((far.Value - from.Value) * (to.Value - far.Value) > Tolerance * Tolerance)
                                    returns.Add((limit, side, far, to));
                            }
                        }
                        returns.Add((limit, side, from, to));
                        continue;
                    }
                    var near = Math.Min(offset, run.Wall.Width / 2 + 5 * plan.Paper);
                    var datum = supports.Where(s => s.Horizontal == run.Horizontal &&
                            Math.Abs(s.Station.Value - start.Value) < Tolerance &&
                            s.Low <= neighbour.Max + Tolerance && s.High >= neighbour.Min - Tolerance &&
                            (neighbour.Axis - start.Value) * s.Normal > 0)
                        .OrderBy(s => Math.Max(0, Math.Max(s.Low - run.Axis, run.Axis - s.High)))
                        .Select(s => s.Station).FirstOrDefault() ?? start;
                    datum = RecessDatum(run, neighbour, opening, start, datum,
                        left ? pair.Left.Station : pair.Right.Station, run.Axis + side * near);
                    if (Create([datum, pair.Left.Station, pair.Right.Station], run.Horizontal, run.Axis + side * near,
                        $"Отверстие и примыкание · стены {id}, {neighbour.Wall.Id}", run.Axis, keepSide: true,
                        corner: (run, neighbour)))
                        measuredWalls.Add(neighbour.Wall.Id);
                }
            }
        }
        if (perimeter || cut.Count < 3) return;
        var axis = run.Horizontal ? View.RightDirection : View.UpDirection;
        for (int i = 1; i < cut.Count; i++)
        {
            var l = cut[i - 1];
            var r = cut[i];
            if (l.Face.FaceNormal.DotProduct(axis) < 0.99999 || r.Face.FaceNormal.DotProduct(axis) > -0.99999) continue;
            withOpenings.Add(id);
            // This jamb shares its short return with a shaft. Reserve the
            // clear width on the room side before drawing the long section.
            if (sillDoorSides.TryGetValue(id, out var roomSide) &&
                Create([l.Station, r.Station], run.Horizontal, run.Axis + roomSide * offset,
                    $"Ширина проёма у подоконника · стена {id}", run.Axis, keepSide: true)) continue;
            var ties = returns.Where(t => Math.Abs(t.Limit - l.Station.Value) <= Tolerance ||
                    Math.Abs(t.Limit - r.Station.Value) <= Tolerance)
                .Where(t => !supports.Any(s => s.Horizontal == run.Horizontal &&
                    s.Low <= run.Axis + run.Wall.Width && s.High >= run.Axis - run.Wall.Width &&
                    s.Station.Value > Math.Min(t.To.Value, t.Limit) + Tolerance &&
                    s.Station.Value < Math.Max(t.To.Value, t.Limit) - Tolerance))
                .GroupBy(t => t.Side).OrderByDescending(g => g.Count()).FirstOrDefault();
            var stations = new List<Station> { l.Station, r.Station };
            if (ties != null && CorridorBays(run, ties.Key, l.Station, r.Station)) continue;
            if (LayeredReturn(run, l.Station, r.Station, offset)) continue;
            if (ties != null) stations.AddRange(ties.SelectMany(t => new[] { t.From, t.To }));
            else
            {
                // Dimension the clear opening and the pier in one chain.
                // The inside face of the return is the end of the pier.
                var returnFace = JambDatum(run, l.Station.Value, r.Station.Value) ??
                    runs.Where(a => a.Horizontal != run.Horizontal &&
                        mainWalls.Contains(a.Wall.Id) && sides.ContainsKey(a.Wall.Id) &&
                        Math.Min(Math.Abs(a.Min - run.Axis), Math.Abs(a.Max - run.Axis)) <= run.Wall.Width + Tolerance)
                    .Select(a => sides[a.Wall.Id])
                    .SelectMany(p => new[] { p.Left.Station, p.Right.Station })
                    .Where(s => s.Value >= run.Min - Tolerance && s.Value <= run.Max + Tolerance &&
                        (s.Value < l.Station.Value - Tolerance || s.Value > r.Station.Value + Tolerance))
                    .OrderBy(s => Math.Min(Math.Abs(s.Value - l.Station.Value), Math.Abs(s.Value - r.Station.Value)))
                    .FirstOrDefault();
                var endFace = new[] { cut.First(), cut.Last() }
                    .Where(f => f != l && f != r)
                    .OrderBy(f => Math.Min(Math.Abs(f.Station.Value - l.Station.Value),
                        Math.Abs(f.Station.Value - r.Station.Value))).FirstOrDefault();
                if (endFace != null && returnFace != null &&
                    Math.Min(Math.Abs(endFace.Station.Value - l.Station.Value), Math.Abs(endFace.Station.Value - r.Station.Value))
                        < Math.Min(Math.Abs(returnFace.Value - l.Station.Value), Math.Abs(returnFace.Value - r.Station.Value)) - Tolerance &&
                    returnFace.Reference.ElementId is { } host && Doc.GetElement(host) is not RevitLinkInstance)
                {
                    var near = endFace.Station;
                    var contact = runs.Where(a => a.Horizontal != run.Horizontal && sides.ContainsKey(a.Wall.Id) &&
                            run.Axis >= a.Min - Tolerance && run.Axis <= a.Max + Tolerance)
                        .SelectMany(a => new[] { sides[a.Wall.Id].Left.Station, sides[a.Wall.Id].Right.Station })
                        .FirstOrDefault(s => Math.Abs(s.Value - near.Value) < Tolerance);
                    if (contact != null) returnFace = contact;
                    else if (corridorCuts.Contains(id) && Math.Min(Math.Abs(near.Value - run.Min),
                        Math.Abs(near.Value - run.Max)) <= Tolerance)
                        returnFace = near;
                }
                if (returnFace != null) stations.Add(returnFace);
                else if (cut.Count >= 3)
                {
                    if (endFace != null) stations.Add(endFace.Station);
                }
            }
            if (ties == null && stations.Count == 3 && Doc.GetElement(stations[2].Reference.ElementId) is RevitLinkInstance &&
                HasDoorInsert(run, l.Station.Value, r.Station.Value))
            {
                // Include the second short pier on an installed door. Keep
                // a simple opening tied to one structural datum.
                bool low = stations[2].Value > r.Station.Value;
                var end = low ? run.Min : run.Max;
                var jamb = low ? l.Station.Value : r.Station.Value;
                var turn = runs.Where(a => a.Horizontal != run.Horizontal && mainWalls.Contains(a.Wall.Id) &&
                        sides.ContainsKey(a.Wall.Id) && Math.Abs(a.Axis - end) <= a.Wall.Width / 2 + Tolerance &&
                        Math.Min(Math.Abs(a.Min - run.Axis), Math.Abs(a.Max - run.Axis)) <= run.Wall.Width + Tolerance)
                    .Select(a => (a.Max - a.Min > 5 * a.Wall.Width) == low ?
                        sides[a.Wall.Id].Left : sides[a.Wall.Id].Right)
                    .Where(a => (jamb - a.Station.Value) * (low ? 1 : -1) > Tolerance &&
                        Math.Abs(jamb - a.Station.Value) <=
                            2 * Math.Min(Math.Abs(stations[2].Value - l.Station.Value), Math.Abs(stations[2].Value - r.Station.Value)) + Tolerance &&
                        Math.Abs(jamb - a.Station.Value) <= 1.25 * (r.Station.Value - l.Station.Value) &&
                        Math.Abs(jamb - a.Station.Value) >= 2 * plan.Paper - Tolerance)
                    .OrderBy(a => Math.Abs(a.Station.Value - (low ? cut.First() : cut.Last()).Station.Value))
                    .ThenBy(a => Math.Abs(a.Station.Value - jamb))
                    .FirstOrDefault();
                if (turn != null)
                {
                    var full = stations.Concat(new[] { turn.Station });
                    int before = plan.Issues.Count;
                    if (Create(full, run.Horizontal, run.Axis + sign * offset, $"Проём с простенками · стена {id}", run.Axis))
                        continue;
                    plan.Issues.RemoveRange(before, plan.Issues.Count - before);
                }
            }
            var bay = openingBays.FirstOrDefault(b => b.Jamb == run);
            if (bay != null && stations.Count == 3)
            {
                var before = plan.Issues.Count;
                if (Create(stations, run.Horizontal, run.Axis + bay.Direction * Step,
                    $"Проём · стена {id}", run.Axis, keepSide: true)) continue;
                plan.Issues.RemoveRange(before, plan.Issues.Count - before);
            }
            if (!Create(stations, run.Horizontal, run.Axis + (ties?.Key ?? sign) * offset, $"Проём · стена {id}", run.Axis,
                keepSide: ties != null, jamb: run) &&
                stations.Count > 2)
                Create([l.Station, r.Station], run.Horizontal, run.Axis + sign * offset, $"Ширина проёма · стена {id}", run.Axis);

            // A narrow pier at the corner of a shaft needs its own dimension
            // from the jamb to the inside face of the return.
            if (stations.Count > 2) continue;
            foreach (var jamb in new[] { l.Station, r.Station })
            {
                bool left = jamb == l.Station;
                double end = left ? run.Min : run.Max;
                if (Math.Abs(jamb.Value - end) > 2 * plan.Paper) continue;
                var adjacent = runs.Where(a => a.Horizontal != run.Horizontal &&
                    mainWalls.Contains(a.Wall.Id) && sides.ContainsKey(a.Wall.Id) &&
                    Math.Abs(a.Axis - end) < Tolerance &&
                    Math.Min(Math.Abs(a.Min - run.Axis), Math.Abs(a.Max - run.Axis)) <= run.Wall.Width + Tolerance)
                    .Select(a => left ? sides[a.Wall.Id].Right.Station : sides[a.Wall.Id].Left.Station)
                    .Where(s => (jamb.Value - s.Value) * (left ? 1 : -1) > Tolerance).Take(2).ToList();
                if (adjacent.Count == 1)
                    Create([jamb, adjacent[0]], run.Horizontal, run.Axis - sign * offset, $"Простенок · стена {id}", run.Axis);
            }
        }
    }

    // At a door return the two inside faces also give the clear room depth.
    // Prefer a real partition face at the far end of the opening wall. Do
    // not use a remote wall beyond a shaft just because it is parallel.
    private Station? OppositeReturn(Run run, double cross, Run? jamb = null)
    {
        var joins = runs.Where(other => (jamb == null || other == jamb) &&
            other.Horizontal != run.Horizontal && withOpenings.Contains(other.Wall.Id) &&
            Math.Min(Math.Abs(other.Min - run.Axis), Math.Abs(other.Max - run.Axis)) <= run.Wall.Width + Tolerance &&
            other.Axis >= run.Min - Tolerance && other.Axis <= run.Max + Tolerance);
        foreach (var join in joins)
        {
            bool above = (join.Min + join.Max) / 2 > run.Axis;
            var end = above ? join.Max : join.Min;
            var far = runs.Where(other => other.Horizontal == run.Horizontal && other.Wall.Id != run.Wall.Id &&
                    sides.ContainsKey(other.Wall.Id) && mainWalls.Contains(other.Wall.Id) &&
                    Math.Abs(other.Axis - end) <= other.Wall.Width + join.Wall.Width / 2 + Tolerance &&
                    other.Min <= join.Axis + 400 / 304.8 && other.Max >= join.Axis - 400 / 304.8)
                .OrderBy(other => Math.Abs((above ? sides[other.Wall.Id].Left : sides[other.Wall.Id].Right).Station.Value - end))
                .ThenBy(other => Math.Max(0, Math.Max(other.Min - cross, cross - other.Max))).FirstOrDefault();
            if (far == null) continue;
            var pair = sides[far.Wall.Id];
            return above ? pair.Left.Station : pair.Right.Station;
        }
        return null;
    }

    private readonly HashSet<ElementId> measuredWalls = [];

    private void CrossWalls(bool firstPass, bool early = false, bool atLining = false)
    {
        foreach (bool horizontal in new[] { true, false })
        {
            var walls = runs.Where(r => r.Horizontal != horizontal && sides.ContainsKey(r.Wall.Id)).ToList();
            var pending = walls.Where(r => mainWalls.Contains(r.Wall.Id) && !perimeterWalls.Contains(r.Wall.Id))
                .OrderByDescending(r => withOpenings.Contains(r.Wall.Id))
                .ThenByDescending(r => r.Max - r.Min).ToList();
            var done = measuredWalls;
            var missing = new List<ElementId>();
            var untied = new List<ElementId>();
            foreach (var run in pending)
            {
                if (done.Contains(run.Wall.Id)) continue;
                if (atLining && !openingBays.Any(b => b.Jamb == run)) continue;
                bool atOpening = withOpenings.Contains(run.Wall.Id) ||
                    OppositeReturn(run, (run.Min + run.Max) / 2) != null;
                if (firstPass != atOpening) continue;
                // Reserve the two ends of a crowded recess before the
                // opening shelves. Other walls keep the usual drawing order.
                bool shortPier = run.Max - run.Min <= 3 * plan.Paper;
                if (early && (run.Wall.Width > plan.Paper || !shortPier && !wallOpenings.ContainsKey(run.Wall.Id) ||
                    !plan.Layout.NearCorridor(plan.Project(At(run.Axis, (run.Min + run.Max) / 2, horizontal))))) continue;
                bool SolidAt(Run r, double position)
                {
                    if (position <= r.Min + Tolerance || position >= r.Max - Tolerance) return false;
                    var pair = sides[r.Wall.Id];
                    return OnFace(pair.Left, position) && OnFace(pair.Right, position);
                }
                (List<Station> Points, double Position, bool Tied) Candidate(Run subject)
                {
                    List<Station> best = [];
                    double cross = 0;
                    bool tied = false;
                    foreach (double fraction in new[] { 0.5, 0.25, 0.75, 0.1, 0.9 })
                    {
                        var position = subject.Min + fraction * (subject.Max - subject.Min);
                        if (!SolidAt(subject, position)) continue;
                        var section = pending.Where(r => !done.Contains(r.Wall.Id) && SolidAt(r, position)).ToList();
                        var pair = sides[subject.Wall.Id];
                        var centre = (pair.Left.Station.Value + pair.Right.Station.Value) / 2;
                        var bases = walls.Where(r => concrete.Contains(r.Wall.Id) && SolidAt(r, position))
                            .Select(r => sides[r.Wall.Id])
                            .Select(p => centre < p.Left.Station.Value ? p.Left.Station : p.Right.Station)
                            .OrderBy(x => Math.Abs(x.Value - centre));
                        var anchor = StructuralAnchor(subject, horizontal, centre, position) ??
                            bases.FirstOrDefault(b => b.Value <= pair.Left.Station.Value + Tolerance ||
                            b.Value >= pair.Right.Station.Value - Tolerance);
                        // Without a structural face use the adjacent partition:
                        // the dimension then shows clear room width plus thickness.
                        anchor ??= walls.Where(r => r.Wall.Id != subject.Wall.Id && SolidAt(r, position) &&
                                mainWalls.Contains(r.Wall.Id))
                            .Select(r => sides[r.Wall.Id])
                            .Select(p => centre < p.Left.Station.Value ? p.Left.Station : p.Right.Station)
                            .Where(b => Math.Abs(b.Value - centre) > subject.Wall.Width / 2 + Tolerance)
                            .OrderBy(b => Math.Abs(b.Value - centre)).FirstOrDefault();
                        var stations = new List<Station> { pair.Left.Station, pair.Right.Station };
                        if (anchor != null)
                        {
                            stations.Add(anchor);
                            var low = Math.Min(centre, anchor.Value);
                            var high = Math.Max(centre, anchor.Value);
                            foreach (var r in section)
                            {
                                var other = sides[r.Wall.Id];
                                if (other.Left.Station.Value < low || other.Right.Station.Value > high) continue;
                                stations.Add(other.Left.Station);
                                stations.Add(other.Right.Station);
                            }
                        }
                        if (stations.Count <= best.Count) continue;
                        best = stations;
                        tied = anchor != null;
                        cross = position;
                    }
                    return (best, cross, tied);
                }
                var (best, cross, tied) = Candidate(run);
                if (early && (best.Count != 3 || !best.Any(s => Doc.GetElement(s.Reference.ElementId) is RevitLinkInstance) ||
                    best.Max(s => s.Value) - best.Min(s => s.Value) < 4 * plan.Paper)) continue;
                if (early && shortPier)
                {
                    var target = plan.Layout.OpenSide(plan.Project(At(run.Axis, cross, horizontal)), horizontal);
                    if (target == 0) continue;
                    int before = plan.Issues.Count;
                    if (Create(best, horizontal, cross + target * 5 * plan.Paper,
                        $"Привязка простенка к КР · стена {run.Wall.Id}", cross, fixedSection: true))
                        done.Add(run.Wall.Id);
                    else plan.Issues.RemoveRange(before, plan.Issues.Count - before);
                    continue;
                }
                if (best.Count < 2)
                {
                    missing.Add(run.Wall.Id);
                    continue;
                }
                var sections = new[] { 0.5, 0.25, 0.75, 0.125, 0.875, 0.375, 0.625, 0.06, 0.94, 0.2, 0.8, 0.3, 0.7 }
                    .Select(t => run.Min + (run.Max - run.Min) * t)
                    .Concat(Enumerable.Range(1, Math.Min(120, (int)((run.Max - run.Min) / plan.Paper)))
                        .Select(i => run.Min + i * plan.Paper))
                    .Where(x => SolidAt(run, x)).Distinct().ToList();
                string Pair(Station a, Station b) => Key([a.Reference, b.Reference]);
                bool Covered(Station a, Station b) =>
                    measuredSpans.Contains(horizontal, Pair(a, b), a.Value, b.Value);
                // A long return may cross another partition. Once the depth
                // has been measured from the far side, keep the closer tie.
                bool IntermediateFace(Run wall, Station depth, List<Station> tie)
                {
                    if (tie.Count != 3) return false;
                    var edge = sides[wall.Wall.Id];
                    return PlanCrossMeasurements.IntermediateFace(edge.Left.Station.Value,
                        edge.Right.Station.Value, depth.Value, tie[2].Value);
                }
                var opposite = OppositeReturn(run, cross);
                // The complete depth row is also visible on a second run.
                // Only a depth supplied by another row needs the closer tie.
                if (opposite != null && IntermediateFace(run, opposite, best) &&
                    walls.Any(w => w.Wall.Id == opposite.Reference.ElementId && SolidAt(w, cross)) &&
                    Covered(opposite, opposite.Value > best[1].Value ? best[1] : best[0]) &&
                    !existing.Contains(Key([best[0].Reference, best[1].Reference, opposite.Reference])) &&
                    !pierDepths.Contains(Key([best[0].Reference, best[1].Reference, opposite.Reference])))
                    opposite = null;
                void ReserveSplitPier(Run wall)
                {
                    if (wall.Max - wall.Min > 5 * plan.Paper) return;
                    // A separate short pier in line with this face can lose
                    // its only outside label when the clear span gets a leader.
                    foreach (var piece in pending.Where(r => r != wall && !done.Contains(r.Wall.Id) &&
                        r.Max - r.Min < 4 * plan.Paper && Math.Abs(r.Axis - wall.Axis) <= Tolerance &&
                        Math.Abs(r.Wall.Width - wall.Wall.Width) <= Tolerance &&
                        Math.Min(Math.Abs(r.Min - wall.Max), Math.Abs(wall.Min - r.Max)) <= plan.Paper))
                    {
                        var single = Candidate(piece);
                        if (single.Points.Count != 2 || OppositeReturn(piece, single.Position) != null) continue;
                        var outwards = Math.Sign(piece.Min - wall.Min);
                        int before = plan.Issues.Count;
                        if (Create(single.Points, horizontal, single.Position + outwards * 5 * plan.Paper,
                            $"Толщина простенка · стена {piece.Wall.Id}", single.Position, fixedSection: true))
                        {
                            done.Add(piece.Wall.Id);
                            untied.Add(piece.Wall.Id);
                        }
                        else plan.Issues.RemoveRange(before, plan.Issues.Count - before);
                    }
                }
                bool DrawTie(IReadOnlyList<Station> points, string label, List<double> positions)
                {
                    if (points.Count != 3 || early)
                        return Create(points, horizontal, cross, label, cross, sections: positions);

                    var own = sides[run.Wall.Id];
                    var left = own.Left.Station;
                    var right = own.Right.Station;
                    var datum = points[2];
                    bool before = datum.Value < left.Value - Tolerance;
                    if (!before && datum.Value <= right.Value + Tolerance)
                        return Create(points, horizontal, cross, label, cross, sections: positions);

                    // A shared thickness can belong to two independent sections.
                    // Only shorten a row when the *clear span* already exists.
                    var inside = before ? left : right;
                    if (Covered(inside, datum))
                    {
                        if (Covered(left, right))
                        {
                            // Rebuild both sides of the work list on repeat.
                            // A complete existing four-face row has already
                            // supplied the opposite width in this section.
                            if (sides.TryGetValue(datum.Reference.ElementId, out var end) &&
                                Covered(end.Left.Station, end.Right.Station) &&
                                existing.Contains(Key([left.Reference, right.Reference,
                                    end.Left.Station.Reference, end.Right.Station.Reference])))
                                done.Add(datum.Reference.ElementId);
                            plan.Existing++;
                            return true;
                        }
                        return Create([left, right], horizontal, cross, label, cross, sections: positions);
                    }

                    // Ask the other partition for its own tie before consuming
                    // it. An independent structural datum takes precedence.
                    var other = pending.FirstOrDefault(r => r.Wall.Id == datum.Reference.ElementId &&
                        r != run && !done.Contains(r.Wall.Id));
                    if (other != null && !Covered(left, right))
                    {
                        var far = sides[other.Wall.Id];
                        var contact = before ? far.Right.Station : far.Left.Station;
                        var outside = before ? far.Left.Station : far.Right.Station;
                        var reverse = Candidate(other);
                        var anchor = OppositeReturn(other, reverse.Position) ??
                            (reverse.Points.Count == 3 ? reverse.Points[2] : null);
                        if (anchor != null && (!SolidAt(other, cross) || !IntermediateFace(other, anchor, reverse.Points)) &&
                            Math.Abs(contact.Value - datum.Value) <= Tolerance &&
                            Math.Abs(anchor.Value - inside.Value) <= Tolerance &&
                            Pair(contact, anchor) == Pair(inside, datum) && !Covered(contact, outside))
                        {
                            var common = new[] { cross, reverse.Position }.Concat(positions).Distinct()
                                .Where(x => SolidAt(run, x) && SolidAt(other, x)).ToList();
                            if (common.Count > 0)
                            {
                                ReserveSplitPier(run);
                                ReserveSplitPier(other);
                                int start = plan.Issues.Count;
                                var joined = new[] { left, right, contact, outside }.OrderBy(s => s.Value).ToList();
                                // Keep the intended line of a return even
                                // when Revit extends the far witnesses to it.
                                if (WriteDimension(joined, horizontal, cross, label, cross,
                                    sections: common, joinedTie: true))
                                {
                                    done.Add(other.Wall.Id);
                                    return true;
                                }
                                // Keep the first tie and dimension only the
                                // missing width when the opposite wall is visited.
                                plan.Issues.RemoveRange(start, plan.Issues.Count - start);
                            }
                        }
                    }
                    return Create(points, horizontal, cross, label, cross, sections: positions);
                }
                if (opposite != null)
                {
                    var sidesHere = sides[run.Wall.Id];
                    var label = $"Глубина у проёма · стена {run.Wall.Id}";
                    var issueCount = plan.Issues.Count;
                    var depth = new[] { sidesHere.Left.Station, sidesHere.Right.Station, opposite };
                    if (DrawTie(depth, label, sections))
                    {
                        done.Add(run.Wall.Id);
                        continue;
                    }
                    // This was an alternative to the regular tie, not another requested dimension.
                    plan.Issues.RemoveRange(issueCount, plan.Issues.Count - issueCount);
                }
                if (!tied) untied.Add(run.Wall.Id);
                // The dimension is drawn in the section through the chosen walls.
                // Keep its text clear of the wall hatching and the other direction.
                int issueStart = plan.Issues.Count;
                if (DrawTie(best, $"Толщина и привязка · стена {run.Wall.Id}", sections.Where(SectionFits).ToList()))
                {
                    // The single face used as a datum does not give the
                    // thickness of that wall. Only retire complete pairs.
                    foreach (var pair in best.GroupBy(s => s.Reference.ElementId).Where(g => g.Count() >= 2))
                        done.Add(pair.Key);
                    continue;
                }
                if (early)
                {
                    plan.Issues.RemoveRange(issueStart, plan.Issues.Count - issueStart);
                    continue;
                }
                bool SectionFits(double x) => walls.Where(w => best.Any(s => s.Reference.ElementId == w.Wall.Id))
                    .All(w => SolidAt(w, x));
                // A failed long tie must not hide the thickness of a door
                // pier. Keep the missing tie in the report for the designer.
                if (tied && !withOpenings.Contains(run.Wall.Id) && wallOpenings.ContainsKey(run.Wall.Id) &&
                    run.Wall.Width <= plan.Paper && plan.Layout.NearCorridor(plan.Project(At(run.Axis, cross, horizontal))))
                {
                    // Even when a shelf blocks the long tie to the frame,
                    // the solid end of the partition can still give its width.
                    var edges = sides[run.Wall.Id];
                    if (sections.Count > 0 && Create([edges.Left.Station, edges.Right.Station], horizontal, cross,
                        $"Толщина у отверстия · стена {run.Wall.Id}", cross, sections: sections, fixedSection: true))
                        done.Add(run.Wall.Id);
                }
                else if (tied && withOpenings.Contains(run.Wall.Id))
                {
                    var pair = sides[run.Wall.Id];
                    var pier = new[] { 0.94, 0.06, 0.8, 0.2, 0.5 }
                        .Select(t => run.Min + t * (run.Max - run.Min)).Where(p => SolidAt(run, p))
                        .DefaultIfEmpty(cross).First();
                    // A nearby return can leave less than a paper millimetre
                    // between its label and the door witness. Sample both
                    // half steps, but never move into the opening.
                    var near = new[] { pier - 0.5 * plan.Paper, pier + 0.5 * plan.Paper }
                        .Where(x => SolidAt(run, x)).ToList();
                    // A shelf can block the entire near pier. Include
                    // solid sections on the other side of a narrow door.
                    if (run.Wall.Width <= plan.Paper && plan.Layout.NearCorridor(plan.Project(At(run.Axis, pier, horizontal))))
                        near.AddRange(sections);
                    if (Create([pair.Left.Station, pair.Right.Station], horizontal, pier,
                        $"Толщина у проёма · стена {run.Wall.Id}", pier, sections: near)) done.Add(run.Wall.Id);
                }
            }
            if (missing.Count > 0)
                plan.Issues.Add("Нет общего сечения двух граней на уровне среза · ID " + string.Join(", ", missing));
            if (untied.Count > 0)
                plan.Issues.Add("Нет грани монолита или соседней стены для привязки толщины · ID " + string.Join(", ", untied));
        }
    }
}
