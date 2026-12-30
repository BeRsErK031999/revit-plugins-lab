#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    // A longer chain may have freed space for a single opening number,
    // yet its end witness can still pass through the new tick.
    private bool ClearsChainEnd(Dimension dim, bool horizontal, Station a, Station b)
    {
        var direction = horizontal ? View.RightDirection : View.UpDirection;
        var start = Key([a.Reference]);
        var end = Key([b.Reference]);
        bool Shared(Reference r) => r.ElementId == a.Reference.ElementId &&
            (Key([r]) == start || Key([r]) == end);
        var neighbours = plan.Dimensions.Where(d => d.IsValidObject && d is not SpotDimension &&
            d.NumberOfSegments >= 3 && d.Curve is Line line && Math.Abs(line.Direction.DotProduct(direction)) > 0.999999 &&
            (Shared(d.References.get_Item(0)) || Shared(d.References.get_Item(d.NumberOfSegments)))).ToList();
        if (neighbours.Count == 0) return true;
        var scene = Printed(measureShelves: true);
        return scene.TryGetValue(dim.Id, out var ink) && neighbours.All(d =>
            scene.TryGetValue(d.Id, out var chain) && ink.ClearOf(chain, 0.06));
    }

    private bool refittedReturns;
    private sealed record ReturnChain(bool Horizontal, double Axis, List<Station> Points,
        DimensionType Type, params PlanPoint[] Labels)
    {
        public int WitnessGapMm { get; init; }
    }

    private sealed record Shelf(IndependentTag Tag, Reference Host, XYZ Head, XYZ Bend, XYZ Tip)
    {
        public void Set()
        {
            Tag.SetLeaderEnd(Host, Tip);
            Tag.SetLeaderElbow(Host, Bend);
            Tag.TagHeadPosition = Head;
        }

        public bool InPlace() => Tag.IsValidObject && Tag.HasLeaderElbow(Host) &&
            Tag.TagHeadPosition.DistanceTo(Head) < Tolerance && Tag.GetLeaderEnd(Host).DistanceTo(Tip) < Tolerance &&
            Tag.GetLeaderElbow(Host).DistanceTo(Bend) < Tolerance;
    }

    // Only the opening symbols created in this run may lend their shelves.
    // Keep the leader on its own host and preserve all three elevations.
    private Shelf? OpeningShelf(PlanPoint near, double dx, double dy, double length,
        double? tipX = null, double? tipY = null, bool vertical = false, double radius = 1)
    {
        var p = plan.Paper;
        var area = PlanBox.Around(near, radius * p, radius * p);
        var matches = plan.NewOpeningShelves.Where(t => t.Value.Intersects(area)).Take(2).ToList();
        if (matches.Count != 1 || Doc.GetElement(matches[0].Key) is not IndependentTag
            { Pinned: false, HasLeader: true, LeaderEndCondition: LeaderEndCondition.Free } tag ||
            tag.TagOrientation != (vertical ? TagOrientation.Vertical : TagOrientation.Horizontal) ||
            tag.GetTaggedReferences().Count != 1) return null;
        var hole = matches[0].Value;
        var host = tag.GetTaggedReferences().Single();
        if (!tag.HasLeaderElbow(host)) return null;
        var end = tag.GetLeaderEnd(host);
        var center = new PlanPoint((hole.Left + hole.Right) / 2, (hole.Bottom + hole.Top) / 2);
        var head = center.Shift(dx * p, dy * p);
        var bend = vertical ? head.Shift(0, length * p) : head.Shift(length * p, 0);
        var tip = tipX.HasValue && tipY.HasValue
            ? center.Shift(tipX.Value * (hole.Right - hole.Left), tipY.Value * (hole.Top - hole.Bottom))
            : plan.Project(end);
        if (tip.X <= hole.Left || tip.X >= hole.Right || tip.Y <= hole.Bottom || tip.Y >= hole.Top) return null;
        return new(tag, host, plan.Point(head, tag.TagHeadPosition.Z),
            plan.Point(bend, tag.GetLeaderElbow(host).Z), plan.Point(tip, end.Z));
    }

    private void FitOpeningReturns(MissedRow opening, double wall, Drawn across, List<MissedRow> pending,
        PlanDimensions final)
    {
        var p = plan.Paper;
        var jamb = opening.Points[0];
        var host = jamb.Reference.ElementId;
        var rows = openingRows.Concat(drawn).Where(r => r.Dim.IsValidObject && !r.Dim.Pinned &&
            r.Dim.Curve is Line && Verified(r.Dim, r.Horizontal, r.Stations)).Select(r => r with
            { Axis = Across(plan.Project(((Line)r.Dim.Curve).Origin), r.Horizontal) }).ToList();
        var ties = pending.Where(t => !t.Fixed && !t.Protected && t.Points.Count == 3 &&
            t.Points[0].Reference.ElementId == host).ToList();

        // Opposite sides of the host can take ties to two different reveals
        // sharing the same partition. The first tie must already be measured.
        foreach (var t in ties.Where(t => t.Horizontal && t.KeepSide && t.Wall == wall &&
            t.Points[2].Value < jamb.Value && final.Missing(t).Contains(1)))
        {
            var a = t.Points[0];
            var b = t.Points[1];
            if (!ties.Any(u => u.Horizontal && u.Wall == wall && u.Points[0].Value > a.Value &&
                Key([u.Points[1].Reference]) == Key([b.Reference]) && !final.Missing(u).Contains(1))) continue;
            var flank = rows.FirstOrDefault(r => !r.Horizontal && r.Stations.Count == 3 &&
                r.Axis < a.Value && r.Axis > a.Value - 15 * p && r.Stations[0].Value > wall &&
                r.Stations[0].Value < wall + 4 * p && r.Stations[1].Reference.ElementId == r.Stations[2].Reference.ElementId);
            if (flank == null) continue;
            var mark = OpeningShelf(new(a.Value + 2 * p, wall + 4 * p), -7.6, 5, 2.35, -0.3, 0.225);
            if (mark == null) continue;
            var line = wall + 2.17 * p;
            var chain = new ReturnChain(true, line, [a, b], flank.Dim.DimensionType,
                new PlanPoint(a.Value + 6.625 * p, line + 1.7 * p));
            if (TryReturns(final, [chain], [new(flank, flank.Axis - p, CurrentLabels(flank))], [mark])) break;
        }

        // Extend the row that starts on the very same face. A second,
        // parallel tie may fit beside it with its number above the last tick.
        foreach (var t in ties.Where(t => !t.Horizontal && t.Wall == t.Axis && t.Points[1].Reference.ElementId == host &&
            Math.Abs((t.Points[0].Value + t.Points[1].Value) / 2 - wall) < Tolerance && final.Missing(t).Contains(2)))
        {
            var start = t.Points[1];
            var joint = t.Points[2];
            var tail = rows.FirstOrDefault(r => !r.Horizontal && r.Stations.Count == 3 &&
                r.Axis > jamb.Value && r.Axis < opening.Points[1].Value &&
                Key([r.Stations[0].Reference]) == Key([joint.Reference]) &&
                r.Stations[1].Reference.ElementId == joint.Reference.ElementId);
            var side = rows.FirstOrDefault(r => !r.Horizontal && r.Stations.Count == 2 &&
                r.Stations[0].Reference.ElementId == r.Stations[1].Reference.ElementId &&
                r.Axis < jamb.Value && r.Axis > jamb.Value - 10 * p &&
                r.Stations[0].Value > start.Value && r.Stations[1].Value < joint.Value);
            if (tail == null || side == null) continue;
            var top = rows.FirstOrDefault(r => r.Horizontal && r.Stations.Count == 3 &&
                r.Stations[0].Reference.ElementId == side.Stations[0].Reference.ElementId &&
                r.Stations[2].Reference.ElementId == tail.Stations[2].Reference.ElementId);
            var cross = rows.FirstOrDefault(r => r.Dim.Id == across.Dim.Id);
            if (top == null || cross == null) continue;
            var parallel = ties.FirstOrDefault(u => !u.Horizontal && u.Wall == u.Axis && final.Missing(u).Contains(1) &&
                Key([u.Points[0].Reference]) == Key([start.Reference]) && u.Points[1].Value > joint.Value &&
                u.Points[1].Value < tail.Stations[2].Value && u.Axis > top.Stations[0].Value && u.Axis < top.Stations[1].Value);
            var cap = parallel == null ? null : rows.FirstOrDefault(r => !r.Horizontal && r.Stations.Count == 2 &&
                Key([r.Stations[1].Reference]) == Key([parallel.Points[1].Reference]) &&
                r.Axis > jamb.Value && r.Axis < tail.Axis && r.Stations[0].Value > joint.Value);
            var tailId = tail.Dim.Id;
            if (parallel != null && cap != null && FitReturnPair(final, start, jamb.Value, tail, side, top, cross, parallel, cap))
            {
                FitOuterReturns(final, ties, start, top, cross);
                break;
            }
            // A rolled-back deletion invalidates the old managed wrapper.
            if (Doc.GetElement(tailId) is Dimension original &&
                FitReturnPair(final, start, jamb.Value, tail with { Dim = original }, side, top, cross, null, null)) break;
        }
    }

    private PlanPoint[] CurrentLabels(Drawn row) => row.Dim.Segments.Cast<DimensionSegment>()
        .OrderBy(t => Along(plan.Project(t.Origin), row.Horizontal)).Select(t => plan.Project(t.TextPosition)).ToArray();

    private bool FitReturnPair(PlanDimensions final, Station start, double jamb, Drawn tail, Drawn side,
        Drawn top, Drawn cross, MissedRow? parallel, Drawn? cap)
    {
        var p = plan.Paper;
        var both = cap != null && parallel != null;
        var joint = tail.Stations[0].Value;
        var left = top.Stations[1].Value;
        var marks = new[]
        {
            OpeningShelf(new(side.Axis + 1.5 * p, start.Value + 4 * p), -5.25, 6.54, 9.5, 0.35, -0.325),
            OpeningShelf(new(left + 3.5 * p, joint - 4 * p), 6.8, 1.3, -2.3),
            OpeningShelf(new(left + 0.75 * p, joint + 12 * p), both ? 7 : 8.58, both ? -8.5 : -10.25, both ? -6.17 : -7),
            OpeningShelf(new(left + 7.5 * p, joint + 13 * p), both ? -3.83 : -3.33, 4, -3.5, vertical: true),
            OpeningShelf(new(left + 3.5 * p, joint + 5.5 * p), both ? 7.83 : 9.71, 6, both ? -2.54 : -2.5)
        };
        if (marks.Any(m => m == null)) return false;
        var axis = jamb + (both ? 4.33 : 3.25) * p;
        var outer = CurrentLabels(top);
        var lower = CurrentLabels(cross);
        var end = CurrentLabels(tail);
        var moves = new List<Refit>
        {
            new(side, side.Axis - 1.5 * p, new PlanPoint(side.Axis + 3.17 * p,
                (side.Stations[0].Value + side.Stations[1].Value) / 2)),
            new(top, top.Axis, outer[0], new(jamb - 1.83 * p, outer[1].Y)),
            new(cross, cross.Axis, new(axis + (both ? 2.71 : 2.92) * p,
                cross.Axis + (both ? 1.77 : 0) * p), lower[1])
        };
        var chains = new List<ReturnChain>
        {
            new(false, axis, [start, .. tail.Stations], tail.Dim.DimensionType,
                new(axis, (start.Value + joint) / 2), new(axis, end[0].Y), new(axis, end[1].Y))
        };
        if (cap != null && parallel != null)
        {
            var inner = jamb + 0.75 * p;
            var high = parallel.Points[1];
            moves.Add(new(cap, cap.Axis - 6 * p, new PlanPoint(cap.Axis - 6.58 * p,
                (cap.Stations[0].Value + cap.Stations[1].Value) / 2)));
            chains.Add(new(false, inner, [start, high], cap.Dim.DimensionType,
                new PlanPoint(inner, high.Value + 8.58 * p)));
        }
        return TryReturns(final, chains, moves, marks.Select(m => m!).ToList(), tail);
    }

    private bool TryReturns(PlanDimensions final, List<ReturnChain> chains, List<Refit> moves,
        List<Shelf> marks, params Drawn[] replaced)
    {
        if (marks.Select(m => m.Tag.Id).Distinct().Count() != marks.Count ||
            moves.Select(m => m.Row).Concat(replaced).Select(r => r.Dim.Id).Distinct().Count() != moves.Count + replaced.Length)
            return false;
        // An extended chain may redistribute sections across parallel
        // rows. Every previously measured pair must survive on its axis.
        var retained = chains.SelectMany(c => c.Points.Zip(c.Points.Skip(1),
            (a, b) => (c.Horizontal, Key([a.Reference, b.Reference])))).ToHashSet();
        foreach (var old in replaced)
            for (int i = 1; i < old.Stations.Count; i++)
                if (!retained.Contains((old.Horizontal,
                    Key([old.Stations[i - 1].Reference, old.Stations[i].Reference])))) return false;
        using var group = new TransactionGroup(Doc, "Привязки у торцов проёмов");
        if (group.Start() != TransactionStatus.Started) return false;
        using var tx = new Transaction(Doc, "Согласование размерных рядов и полок");
        if (tx.Start() != TransactionStatus.Started) return false;
        try
        {
            foreach (var prior in replaced)
                if (Doc.Delete(prior.Dim.Id).Count != 1) return false;
            var edits = moves.ToList();
            foreach (var chain in chains)
            {
                var pts = chain.Points;
                var refs = new ReferenceArray();
                foreach (var point in pts) refs.Append(point.Reference);
                XYZ OnLine(Station t) => At(t.Value, chain.Axis, chain.Horizontal);
                var type = chain.WitnessGapMm > 0 ? OffsetWitnessType(chain.Type, chain.WitnessGapMm) : chain.Type;
                if (type == null) return false;
                var dim = Doc.Create.NewDimension(View, Line.CreateBound(OnLine(pts[0]), OnLine(pts.Last())), refs, type);
                Doc.Regenerate();
                if (dim == null || dim.References.Size != pts.Count ||
                    Key(dim.References.Cast<Reference>()) != Key(pts.Select(t => t.Reference))) return false;
                edits.Add(new(new(dim, pts, chain.Horizontal, chain.Axis, true), chain.Axis, chain.Labels));
            }
            foreach (var edit in edits)
            {
                var row = edit.Row;
                var lane = new DimensionLane(row.Horizontal, edit.Axis, plan.Paper);
                foreach (var label in edit.Labels) lane.Labels.Add(new(label, 0, 0, row.Horizontal));
                PlanDimensionLayout.Position(plan, row.Dim, row.Stations.Select(t => t.Value).ToList(),
                    row.Horizontal, row.Axis, lane);
            }
            foreach (var mark in marks) mark.Set();
            Doc.Regenerate();
            foreach (var mark in marks.Where(m => !m.InPlace())) mark.Set();
            var scene = Printed(measureShelves: true);
            bool Fits(ElementId id, int count) => scene.TryGetValue(id, out var ink) &&
                ink.HasNumbers(count) && ink.ClearNumbers() && ink.FitsModel(plan.Layout, modelPrint) &&
                ink.ClearsAnnotations(plan.Layout) && scene.All(item => item.Key == id || ink.ClearOf(item.Value, 0.06));
            if (edits.Any(e => !Fits(e.Row.Dim.Id, e.Labels.Length)) ||
                marks.Any(m => !m.InPlace() || !Fits(m.Tag.Id, 1))) return false;
            foreach (var move in moves.Where(m => m.Row.Horizontal))
            {
                var first = move.Labels[0];
                if (first.X < move.Row.Stations[0].Value && Math.Abs(first.Y - move.Axis) > Tolerance &&
                    !scene[move.Row.Dim.Id].HasShelf(first, true)) return false;
            }
            foreach (var e in edits.Skip(moves.Count))
            {
                var stations = e.Row.Stations;
                for (int i = 0; i < e.Labels.Length; i++)
                {
                    var value = Along(e.Labels[i], e.Row.Horizontal);
                    var tick = Math.Max(stations[i].Value, Math.Min(value, stations[i + 1].Value));
                    if (Math.Abs(tick - value) > Tolerance &&
                        !scene[e.Row.Dim.Id].ReachesNumber(e.Row.Horizontal, e.Axis, tick, value) &&
                        !scene[e.Row.Dim.Id].HasShelf(e.Labels[i], e.Row.Horizontal)) return false;
                }
            }
            if (tx.Commit() != TransactionStatus.Committed || marks.Any(m => !m.InPlace()) ||
                edits.Any(e => !Verified(e.Row.Dim, e.Row.Horizontal, e.Row.Stations)) ||
                group.Assimilate() != TransactionStatus.Committed) return false;
            drawn.AddRange(edits.Skip(moves.Count).Select(e => e.Row));
        }
        catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { return false; }
        catch (Autodesk.Revit.Exceptions.ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }

        refittedReturns = true;
        plan.Chains += chains.Count - replaced.Length;
        foreach (var chain in chains)
        {
            var pts = chain.Points;
            final.existing.Add(Key(pts.Select(t => t.Reference)));
            for (int i = 1; i < pts.Count; i++)
                final.measuredSpans.Add(chain.Horizontal, Key([pts[i - 1].Reference, pts[i].Reference]),
                    pts[i - 1].Value, pts[i].Value);
        }
        return true;
    }
}
#endif
