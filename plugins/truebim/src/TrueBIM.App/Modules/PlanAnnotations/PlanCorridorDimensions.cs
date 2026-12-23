using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    private sealed record Bay(Run Front, Run Start, Run End, Station Left, Station Right);
    private readonly HashSet<ElementId> corridorFronts = [];
    private readonly List<Action> corridorApproaches = [];
    private readonly List<Action> corridorRows = [];
    private readonly List<Action> corridorPiers = [];
    private readonly List<Action> corridorOpenings = [];
    private readonly HashSet<ElementId> corridorCuts = [];
    private readonly HashSet<ElementId> corridorEndWalls = [];
    private readonly HashSet<ElementId> steppedPartitions = [];
    private sealed record CorridorSection(Run Wall, Station Limit, List<Run> Cuts, List<double> Positions);
    private readonly List<CorridorSection> corridorEnds = [];
    private readonly HashSet<ElementId> corridorReturns = [];
    private readonly HashSet<ElementId> corridorCovers = [];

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
    private void ContinuousCorridors(bool horizontal)
    {
        if (settings.SelectionOnly) return;
        var sheets = CorridorSheets();
        if (sheets.Count < 2) return;
        foreach (var wall in runs.Where(w => w.Horizontal == horizontal && mainWalls.Contains(w.Wall.Id) &&
            w.Max - w.Min > 3 * FacadeDepth))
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
        var ends = new List<CorridorSection>();
        if (!settings.SelectionOnly)
            foreach (var (direction, limit) in limits)
                if (CorridorEnd(wall, side, direction, limit, outer) is { } section) ends.Add(section);
        bool DrawBays()
        {
            int before = plan.Issues.Count;
            if (Create(row, wall.Horizontal, outer + side * 7 * plan.Paper,
                $"Коридор и стенки шахт · стена {wall.Wall.Id}", outer, keepSide: true))
            {
                corridorEnds.AddRange(ends);
                foreach (var end in ends) corridorReturns.Add(end.Limit.Reference.ElementId);
                if (!settings.SelectionOnly && jambs.Count > 0)
                    corridorApproaches.Add(() => CorridorApproach(wall, side, outer, first, last));
                return true;
            }
            plan.Issues.RemoveRange(before, plan.Issues.Count - before);
            return false;
        }
        // Let the transverse dimension reserve the clear width before
        // attempting a combined longitudinal row across its centre.
        if (ends.Count == 1 && limits.Count == 1 &&
            FullCorridor(ends[0], side, outer, sheets, selected, row, jambs.Count != 0) is { } draw)
        {
            corridorRows.Add(() =>
            {
                if (!draw() && !DrawBays())
                    plan.Issues.Add($"Коридор · стена {wall.Wall.Id} · нет места для цепочки.");
            });
        }
        else if (!DrawBays()) return false;
        foreach (var bay in selected)
        {
            corridorFronts.Add(bay.Front.Wall.Id);
            measuredWalls.Add(bay.Start.Wall.Id);
            measuredWalls.Add(bay.End.Wall.Id);
        }
        return true;
    }

    // Work in the direction from the open end towards the capped end.
    // The pair of piers at the facade must agree, even when the inset
    // wall between them is thinner than the monolithic frame.
    private Station? CorridorStart(bool horizontal, int direction, double cross, double start)
    {
        var candidates = supports.Where(s => s.Horizontal == horizontal && s.Normal * direction > 0 &&
            (start - s.Station.Value) * direction > Tolerance).ToList();
        var below = candidates.Where(s => s.High < cross && cross - s.High < 2 * FacadeDepth)
            .OrderByDescending(s => s.High).FirstOrDefault();
        var above = candidates.Where(s => s.Low > cross && s.Low - cross < 2 * FacadeDepth)
            .OrderBy(s => s.Low).FirstOrDefault();
        if (below == null || above == null ||
            Math.Abs(below.Station.Value - above.Station.Value) > Tolerance ||
            Math.Abs(start - below.Station.Value) > 6 * FacadeDepth) return null;
        var face = below.Station.Value;
        if (candidates.Any(s => s.Low < cross && s.High > cross &&
            (s.Station.Value - face) * direction > Tolerance)) return null;
        // A flush wall is a closer witness than an offset corner.
        return runs.Where(r => r.Horizontal != horizontal && mainWalls.Contains(r.Wall.Id) &&
                r.Min < cross && r.Max > cross && sides.ContainsKey(r.Wall.Id))
            .Select(r => direction > 0 ? sides[r.Wall.Id].Right : sides[r.Wall.Id].Left)
            .FirstOrDefault(f => Math.Abs(f.Station.Value - face) <= Tolerance && OnFace(f, cross))?.Station ??
            (cross - below.High < above.Low - cross ? below : above).Station;
    }

    private IEnumerable<Station> CutFaces(IEnumerable<Run> cuts) =>
        cuts.SelectMany(r => new[] { sides[r.Wall.Id].Left.Station, sides[r.Wall.Id].Right.Station });

    private Func<bool>? FullCorridor(CorridorSection end, int side, double outer, List<Run> sheets,
        List<Bay> bays, List<Station> core, bool doorway)
    {
        var wall = end.Wall;
        int dir = end.Cuts[0].Axis > end.Limit.Value ? 1 : -1;
        double cross = outer + side * 7 * plan.Paper;
        var first = dir > 0 ? bays.First().Left : bays.Last().Right;
        var approach = runs.Where(r => r.Horizontal != wall.Horizontal && mainWalls.Contains(r.Wall.Id) &&
                sides.ContainsKey(r.Wall.Id) && r.Min < cross && r.Max > cross &&
                (first.Value - r.Axis) * dir > Tolerance)
            .OrderByDescending(r => r.Axis * dir).Take(5).ToList();
        int count = doorway ? 3 : 4;
        if (approach.Count < count) return null;
        var cuts = approach.Take(count).ToList();
        var start = CorridorStart(wall.Horizontal, dir, outer, cuts.Last().Axis);
        if (start == null || approach.Skip(count).Any(r => (r.Axis - start.Value) * dir > Tolerance) ||
            supports.Any(s => s.Horizontal == wall.Horizontal && s.Low < cross &&
            s.High > cross && (s.Station.Value - start.Value) * dir > Tolerance &&
            (end.Limit.Value - s.Station.Value) * dir > Tolerance)) return null;
        var row = core.Concat(CutFaces(end.Cuts)).Concat(CutFaces(cuts)).ToList();
        row.Add(start);
        Func<bool> Schedule(Func<bool> draw)
        {
            // The one or two local opening dimensions have much more room
            // to move than the section crossing every partition in the row.
            corridorEndWalls.Add(end.Cuts[0].Wall.Id);
            if (!doorway)
            {
                corridorCuts.Add(cuts[0].Wall.Id);
                corridorCuts.Add(end.Cuts[1].Wall.Id);
                steppedPartitions.Add(cuts[1].Wall.Id);
            }
            foreach (var facade in runs.Where(r => r.Horizontal != wall.Horizontal &&
                r.Min < outer && r.Max > outer && Math.Abs(r.Axis - start.Value) < FacadeDepth))
                corridorCuts.Add(facade.Wall.Id);
            return draw;
        }
        if (!doorway)
        {
            var stepped = SteppedCorridor(end, side, outer, dir, sheets, bays, cuts, row);
            return stepped == null ? null : Schedule(stepped);
        }

        var partition = cuts[0];
        if (partition.Wall.Width <= cuts[1].Wall.Width ||
            Math.Abs(cuts[1].Wall.Width - cuts[2].Wall.Width) > Tolerance ||
            cuts.Skip(1).Any(r => Math.Abs((side > 0 ? r.Min : r.Max) - outer) > Tolerance) ||
            Math.Abs(first.Value - partition.Axis) > 3 * FacadeDepth) return null;
        var backing = ApproachBacking(cuts.Last(), side, outer);
        if (backing != null) row.Add((dir > 0 ? sides[backing.Wall.Id].Left : sides[backing.Wall.Id].Right).Station);
        var near = (dir > 0 ? sides[partition.Wall.Id].Right : sides[partition.Wall.Id].Left).Station;
        var turns = sheets.Where(r => r.Horizontal != wall.Horizontal && r.Max - r.Min > bays[0].Front.Wall.Width &&
                (r.Axis - near.Value) * dir > Tolerance && (first.Value - r.Axis) * dir > Tolerance &&
                Math.Min(Math.Abs(r.Min - outer), Math.Abs(r.Max - outer)) < r.Wall.Width + Tolerance)
            .OrderBy(r => r.Axis * dir).ToList();
        if (turns.Count != 2) return null;
        var fold = turns[0];
        var edge = turns[1];
        var returnWall = runs.FirstOrDefault(r => r.Horizontal == fold.Horizontal &&
            mainWalls.Contains(r.Wall.Id) && sides.ContainsKey(r.Wall.Id) &&
            Math.Abs((side > 0 ? r.Max : r.Min) - outer) <= r.Wall.Width / 2 + Tolerance &&
            r.Wall.Width > fold.Wall.Width && Math.Abs(r.Axis - fold.Axis) <= r.Wall.Width / 2 + Tolerance);
        if (returnWall == null || Math.Abs((side > 0 ? fold.Min : fold.Max) - outer) > Tolerance ||
            (side > 0 ? edge.Min >= outer : edge.Max <= outer)) return null;
        row.Add((dir > 0 ? sides[fold.Wall.Id].Right : sides[fold.Wall.Id].Left).Station);
        row.Add((dir > 0 ? sides[returnWall.Wall.Id].Right : sides[returnWall.Wall.Id].Left).Station);
        row.Add((dir > 0 ? sides[edge.Wall.Id].Left : sides[edge.Wall.Id].Right).Station);
        // A continuous offset lining covers the first boxes. Its last
        // opening before the first rib is a separate datum on this row.
        var cover = sheets.FirstOrDefault(s => s.Horizontal == wall.Horizontal &&
            Math.Abs(s.Axis - outer) < bays[0].Front.Wall.Width &&
            Math.Abs((dir > 0 ? s.Min : s.Max) - edge.Axis) <= Tolerance &&
            ((dir > 0 ? s.Max : s.Min) - first.Value) * dir > Tolerance);
        if (cover != null && wallOpenings.TryGetValue(cover.Wall.Id, out var holes))
        {
            var adjacent = holes.Where(h => h.Min > Math.Min(edge.Axis, first.Value) &&
                h.Max < Math.Max(edge.Axis, first.Value)).ToList();
            if (adjacent.Count == 1 && OpeningEdge(cover, adjacent[0], dir) is { } jamb) row.Add(jamb);
        }
        // Keep the fold and the two reveals next to it on the main row.
        // An offset backing adds a second short span at the far partition.
        var offsetFacing = backing != null && Math.Abs((dir > 0 ? sides[backing.Wall.Id].Left :
            sides[backing.Wall.Id].Right).Station.Value - (dir > 0 ? sides[cuts.Last().Wall.Id].Left :
            sides[cuts.Last().Wall.Id].Right).Station.Value) > Tolerance;
        return Schedule(() =>
        {
            if (!SplitCorridor(end, side, outer, dir, row, cuts, near.Value, 7, offsetFacing ? 14 : 13)
                && !DrawSpan(end, side, outer, row, cuts)) return false;
            corridorPiers.Add(() => DoorPier(partition, cuts[1], dir));
            return true;
        });
    }

    // At a door between the approach partitions a shelf can use either
    // side, but the thickness must stay on the solid pier by the return.
    private void DoorPier(Run partition, Run next, int dir)
    {
        var start = (dir > 0 ? sides[next.Wall.Id].Right : sides[next.Wall.Id].Left).Station.Value;
        var end = (dir > 0 ? sides[partition.Wall.Id].Left : sides[partition.Wall.Id].Right).Station.Value;
        foreach (var run in runs.Where(r => r.Horizontal != partition.Horizontal &&
                     withOpenings.Contains(r.Wall.Id) && !measuredWalls.Contains(r.Wall.Id) &&
                     mainWalls.Contains(r.Wall.Id) && r.Wall.Width <= next.Wall.Width + Tolerance &&
                     Math.Abs(r.Min - Math.Min(start, end)) <= Tolerance &&
                     Math.Abs(r.Max - Math.Max(start, end)) <= Tolerance))
        {
            if (!sides.TryGetValue(run.Wall.Id, out var pair)) continue;
            var section = end - dir * Math.Min(0.35 * plan.Paper, run.Wall.Width / 2);
            if (!OnFace(pair.Left, section) || !OnFace(pair.Right, section)) continue;
            var before = plan.Issues.Count;
            if (Create([pair.Left.Station, pair.Right.Station], !run.Horizontal, section,
                    $"Толщина у проёма · стена {run.Wall.Id}", section, fixedSection: true))
            {
                measuredWalls.Add(run.Wall.Id);
                plan.Layout.DoorPier(plan.Project(At(run.Axis, section, !run.Horizontal)), !run.Horizontal);
            }
            else plan.Issues.RemoveRange(before, plan.Issues.Count - before);
        }
    }

    private Station? OpeningEdge(Run cover, WallOpening opening, int dir) =>
        byWall[cover.Wall.Id].FirstOrDefault(f => f.Horizontal == cover.Horizontal &&
            Math.Abs(f.Station.Value - (dir > 0 ? opening.Max : opening.Min)) <= Tolerance)?.Station;

    // On a staggered bank there is no single backing wall. Match a cap
    // to both perpendicular returns and use their outside faces. Ignore
    // internal ribs that do not terminate at an end of this cap.
    private IEnumerable<Bay> SteppedBays(Run sample, double outer, int side)
    {
        var type = sample.Wall.GetTypeId();
        var depth = sample.Wall.Width;
        var ribs = runs.Where(r => r.Horizontal != sample.Horizontal && r.Wall.GetTypeId() == type &&
            sides.ContainsKey(r.Wall.Id) && r.Max - r.Min < FacadeDepth).ToList();
        foreach (var cap in runs.Where(r => r.Horizontal == sample.Horizontal && r.Wall.GetTypeId() == type &&
            Math.Abs(r.Axis + side * depth / 2 - outer) <= 2 * depth + Tolerance && r.Max - r.Min > 2 * depth))
        {
            Run? Rib(double x) => ribs.FirstOrDefault(r => Math.Abs(r.Axis - x) <= Tolerance &&
                Math.Abs((side > 0 ? r.Max : r.Min) - cap.Axis) <= Tolerance);
            var left = Rib(cap.Min);
            var right = Rib(cap.Max);
            if (left != null && right != null)
                yield return new(cap, left, right, sides[left.Wall.Id].Left.Station, sides[right.Wall.Id].Right.Station);
        }
    }

    private Func<bool>? SteppedCorridor(CorridorSection end, int side, double outer, int dir, List<Run> sheets,
        List<Bay> bays, List<Run> cuts, List<Station> row)
    {
        Station Low(Bay b) => dir > 0 ? b.Left : b.Right;
        Station High(Bay b) => dir > 0 ? b.Right : b.Left;
        var first = dir > 0 ? bays.First() : bays.Last();
        var split = cuts[0];
        var boundary = (dir > 0 ? sides[split.Wall.Id].Right : sides[split.Wall.Id].Left).Station;
        if (split.Wall.Width <= first.Front.Wall.Width || cuts.Skip(1).Any(r =>
            r.Wall.Width >= first.Front.Wall.Width || Math.Abs(r.Wall.Width - cuts[1].Wall.Width) > Tolerance))
            return null;
        var cover = sheets.FirstOrDefault(s => s.Horizontal == first.Front.Horizontal &&
            Math.Abs(s.Axis - outer) <= first.Front.Wall.Width &&
            Math.Abs((dir > 0 ? s.Min : s.Max) - boundary.Value) <= Tolerance &&
            Math.Abs((dir > 0 ? s.Max : s.Min) - Low(first).Value) <= Tolerance);
        if (cover == null || !wallOpenings.TryGetValue(cover.Wall.Id, out var holes) || holes.Count != 1 ||
            OpeningEdge(cover, holes[0], dir) is not { } edge) return null;
        var boxes = SteppedBays(first.Front, outer, side)
            .Where(b => (split.Axis - High(b).Value) * dir > Tolerance)
            .OrderByDescending(b => dir * High(b).Value).Take(4).ToList();
        if (boxes.Count != 4 || !Aligned(first, boxes[0]) || !Aligned(first, boxes[2]) ||
            !Aligned(boxes[1], boxes[3]) || (boxes[2].Front.Axis - boxes[1].Front.Axis) * side <= Tolerance ||
            (Low(boxes[0]).Value - High(boxes[1]).Value) * dir <= Tolerance ||
            Math.Abs(Low(boxes[0]).Value - High(boxes[1]).Value) > 3 * FacadeDepth) return null;
        // A strip on the back of the shaft can have identical endpoints.
        // Require the exposed sheet face to be flush with the recessed cap.
        var recessed = boxes[1].Front.Axis + side * boxes[1].Front.Wall.Width / 2;
        for (int i = 1; i < 3; i++)
        {
            var a = Low(boxes[i]).Value;
            var b = High(boxes[i + 1]).Value;
            if (!sheets.Any(s => s.Horizontal == first.Front.Horizontal &&
                    PlanLayout.ClosesBayGap(b * dir, a * dir, first.Front.Wall.Width,
                        dir > 0 ? s.Min : -s.Max, dir > 0 ? s.Max : -s.Min, recessed,
                        (side > 0 ? sides[s.Wall.Id].Right : sides[s.Wall.Id].Left).Station.Value))) return null;
        }
        for (int i = 1; i <= 3; i++)
        {
            var bay = boxes[i];
            var partition = cuts[i];
            if (partition.Axis * dir < Low(bay).Value * dir || partition.Axis * dir > High(bay).Value * dir ||
                Math.Abs((side > 0 ? partition.Min : partition.Max) - bay.Front.Axis -
                    side * bay.Front.Wall.Width / 2) > Tolerance) return null;
        }
        row.Remove(Low(first));
        row.Add(edge);
        row.AddRange(boxes.SelectMany(b => new[] { b.Left, b.Right }));
        return () =>
        {
            if (!SplitCorridor(end, side, outer, dir, row, cuts, Low(boxes[1]).Value, 9, 10)) return false;
            // A sheet between adjacent ribs has no spare return once the
            // shelves are drawn. Reserve its short terminal tie first.
            foreach (var sheet in sheets.Where(s => s.Horizontal == first.Front.Horizontal &&
                Math.Abs(s.Axis - outer) <= s.Wall.Width + Tolerance &&
                bays.Any(b => Math.Abs(b.Right.Value - s.Min) <= Tolerance) &&
                bays.Any(b => Math.Abs(b.Left.Value - s.Max) <= Tolerance)))
                corridorCovers.Add(sheet.Wall.Id);
            return true;
        };
    }

    // Split only at a physical face. Both rows keep the very same reference
    // at the joint. Local ties remain available on a side that could not fit.
    private bool SplitCorridor(CorridorSection end, int side, double outer, int dir, List<Station> row,
        List<Run> cuts, double joint, int mainOffset, int approachOffset)
    {
        row = CorridorWitnesses(row, end.Wall.Horizontal, outer, side, mainOffset, approachOffset, dir);
        var main = row.Where(s => (s.Value - joint) * dir >= -Tolerance).ToList();
        var other = row.Where(s => (s.Value - joint) * dir <= Tolerance).ToList();
        var near = cuts.Where(r => (r.Axis - joint) * dir > 0).ToList();
        var axis = outer + side * approachOffset * plan.Paper;
        // Protect the junction at the inner edge of the approach. A short
        // outer label from the main row must not cover the adjacent opening.
        var inner = outer + side * 10 * plan.Paper;
        var lane = new DimensionLane(end.Wall.Horizontal, inner, plan.Paper);
        var continuation = PlanBox.Span(lane.Point(other.Min(s => s.Value), inner),
            lane.Point(other.Max(s => s.Value), inner)).Expand(0.18 * plan.Paper);
        if (!plan.Layout.WithClearance(continuation,
            () => DrawSpan(end, side, outer, main, near, mainOffset))) return false;
        var positions = Enumerable.Range(4, 11).Select(i => outer + side * i * plan.Paper).ToList();
        if (Create(other, end.Wall.Horizontal, axis, $"Перегородки у шахт · стена {end.Wall.Wall.Id}",
            axis, sections: positions, corridor: true))
            foreach (var cut in cuts.Except(near)) measuredWalls.Add(cut.Wall.Id);
        return true;
    }

    private Run? ApproachBacking(Run far, int side, double outer) => runs.Where(r =>
            r.Horizontal == far.Horizontal && mainWalls.Contains(r.Wall.Id) &&
            sides.ContainsKey(r.Wall.Id) && r.Wall.Width > far.Wall.Width &&
            Math.Abs((side > 0 ? r.Max : r.Min) - outer) <= r.Wall.Width / 2 + Tolerance &&
            Math.Abs(r.Axis - far.Axis) < (r.Wall.Width - far.Wall.Width) / 2 + Tolerance)
        .OrderBy(r => Math.Abs(r.Axis - far.Axis)).FirstOrDefault();

    private bool DrawSpan(CorridorSection end, int side, double outer, List<Station> row, List<Run> cuts,
        int offset = 7)
    {
        var cross = outer + side * offset * plan.Paper;
        var before = plan.Issues.Count;
        var label = $"Коридор и перегородки · стена {end.Wall.Wall.Id}";
        var positions = Enumerable.Range(3, 12).Select(i => outer + side * i * plan.Paper).ToList();
        if (!Create(row, end.Wall.Horizontal, cross, label, cross, sections: positions, corridor: true))
        {
            plan.Issues.RemoveRange(before, plan.Issues.Count - before);
            return false;
        }
        foreach (var cut in cuts.Concat(end.Cuts)) measuredWalls.Add(cut.Wall.Id);
        corridorReturns.Add(end.Limit.Reference.ElementId);
        return true;
    }

    // Continue past a folded lining only if a transverse wall and the two
    // sides of a single capped partition are visible in the same section.
    private CorridorSection? CorridorEnd(Run wall, int side, int direction, Station limit, double outer)
    {
        double end = limit.Value;
        double cross = outer + side * 7 * plan.Paper;
        var cuts = runs.Where(r => r.Horizontal != wall.Horizontal && mainWalls.Contains(r.Wall.Id) &&
                sides.ContainsKey(r.Wall.Id) && (r.Axis - end) * direction > Tolerance &&
                r.Min < cross && r.Max > cross)
            .OrderBy(r => direction * r.Axis).Take(3).ToList();
        if (cuts.Count != 3 || Math.Abs(cuts[0].Axis - end) > FacadeDepth ||
            cuts[0].Wall.Width <= cuts[1].Wall.Width || cuts[1].Wall.GetTypeId() != cuts[2].Wall.GetTypeId()) return null;
        var a = direction > 0 ? cuts[1] : cuts[2];
        var b = direction > 0 ? cuts[2] : cuts[1];
        var span = b.Axis - a.Axis;
        if (Math.Abs(cuts[1].Axis - cuts[0].Axis) > span ||
            supports.Any(s => s.Horizontal == wall.Horizontal &&
                s.Low < cross && s.High > cross && (s.Station.Value - end) * direction > Tolerance &&
                (cuts[2].Axis - s.Station.Value) * direction > Tolerance)) return null;
        if (!runs.Any(r => r.Horizontal == wall.Horizontal && r.Wall.GetTypeId() == a.Wall.GetTypeId() &&
                PlanLayout.CorridorCap(a.Axis, b.Axis, side > 0 ? a.Max : a.Min, side > 0 ? b.Max : b.Min,
                    r.Min, r.Max, r.Axis))) return null;
        var positions = Enumerable.Range(-6, 8).Select(i => cross + side * i * plan.Paper)
            .Where(x => cuts.All(r => OnFace(sides[r.Wall.Id].Left, x) && OnFace(sides[r.Wall.Id].Right, x)))
            .ToList();
        return positions.Count == 0 ? null : new(wall, limit, cuts, positions);
    }

    // Reserve the depth of the folded screen and its opening first.
    // A leader from the end row can otherwise cover both witnesses.
    private void DrawCorridorEnds()
    {
        foreach (var (wall, limit, cuts, positions) in corridorEnds)
        {
            if (cuts.Skip(1).Any(r => measuredWalls.Contains(r.Wall.Id))) continue;
            var row = CutFaces(cuts);
            double section = positions[positions.Count / 2];
            int before = plan.Issues.Count;
            var label = $"Торец коридора · стена {wall.Wall.Id}";
            if (Create(row.Concat([limit]), wall.Horizontal, section, label, section, sections: positions) ||
                Create(row, wall.Horizontal, section, label, section,
                    sections: positions))
                foreach (var r in cuts) measuredWalls.Add(r.Wall.Id);
            plan.Issues.RemoveRange(before, plan.Issues.Count - before);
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
            var row = CutFaces(group).ToList();
            var far = group[2];
            var backing = ApproachBacking(far, side, outer);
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
