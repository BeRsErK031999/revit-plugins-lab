using Autodesk.Revit.DB;
using Ink = TrueBIM.App.Modules.PlanAnnotations.PlanLayout.RowInk;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    private sealed record Drawn(Dimension Dim, List<Station> Stations, bool Horizontal,
        double Axis, bool Recovered);
    private readonly List<Drawn> drawn = [];

#if REVIT2022_OR_GREATER
    private Dictionary<ElementId, Ink> Printed()
    {
        Doc.Regenerate();
        var result = new Dictionary<ElementId, Ink>();
        Ink Row(Element e)
        {
            if (!result.TryGetValue(e.Id, out var item)) result.Add(e.Id, item = new(plan.Paper));
            return item;
        }
        var context = new PlanOpeningGraphics(plan, new(plan.Paper), [])
        {
            ReadStroke = (e, a, b) => Row(e).Line(a, b, e is Dimension and not SpotDimension),
            ReadLabel = (e, p, w, h, horizontal) =>
            {
                // A family label is reported at its centre, a dimension
                // number at its shelf. Use the same offset for both.
                if (e is IndependentTag) p = horizontal ? p.Shift(0, -0.77 * h) : p.Shift(0.77 * h, 0);
                Row(e).Label(p, w, h, horizontal);
            }
        };
        using var export = new CustomExporter(Doc, context)
        {
            IncludeGeometricObjects = true,
            Export2DIncludingAnnotationObjects = true,
            ShouldStopOnError = true
        };
        export.Export(View);
        return result;
    }

    private sealed record Shift(Drawn Row, double Amount, double? Shelf = null, double ShelfShift = 0)
    {
        internal ElementId Id => Row.Dim.Id;
    }

    private void ApplyShift(Shift shift)
    {
        var row = shift.Row;
        var dim = row.Dim;
        var horizontal = row.Horizontal;
        var lane = new DimensionLane(horizontal, row.Axis + shift.Amount, plan.Paper);
        var before = Key(dim.References.Cast<Reference>());
        void Number(XYZ position)
        {
            var point = plan.Project(position);
            var axis = Across(point, horizontal);
            var delta = shift.Shelf is { } shelf && Math.Abs(axis - shelf) < 0.01 * plan.Paper
                ? shift.ShelfShift : shift.Amount;
            var target = lane.Point(Along(point, horizontal), axis + delta);
            lane.Labels.Add(new(target, 0, 0, horizontal));
        }
        if (dim.NumberOfSegments == 0) Number(dim.TextPosition);
        else foreach (var segment in dim.Segments.Cast<DimensionSegment>()
                          .OrderBy(s => Along(plan.Project(s.Origin), horizontal)))
            Number(segment.TextPosition);
        PlanDimensionLayout.Position(plan, dim, row.Stations.Select(s => s.Value).ToList(),
            horizontal, row.Axis, lane);
        if (Key(dim.References.Cast<Reference>()) != before)
            throw new InvalidOperationException($"При сдвиге не подтверждены грани размера · ID {dim.Id}.");
    }

    private Func<double, bool>? SectionTest(Drawn row)
    {
        var tests = new List<Func<double, bool>>();
        foreach (var station in row.Stations)
        {
            var reference = station.Reference;
            if (reference.LinkedElementId != ElementId.InvalidElementId)
            {
                var support = supports.FirstOrDefault(s => s.Horizontal == row.Horizontal &&
                    s.Station.Reference.ElementId == reference.ElementId &&
                    s.Station.Reference.LinkedElementId == reference.LinkedElementId &&
                    Math.Abs(s.Station.Value - station.Value) < Tolerance);
                if (support == null) return null;
                // A tie can already have a witness to an offset support.
                // Keep its end on the same side or shorten the witness.
                tests.Add(x => x > Math.Min(row.Axis, support.Low) + Tolerance &&
                               x < Math.Max(row.Axis, support.High) - Tolerance);
                continue;
            }
            var key = Key([reference]);
            var face = faces.FirstOrDefault(f => f.Wall == reference.ElementId &&
                f.Horizontal == row.Horizontal && Key([f.Station.Reference]) == key);
            if (face == null) return null;
            tests.Add(x => OnFace(face, x));
        }
        return axis => tests.All(test => test(axis));
    }

    private void SeparateRows(PlanDimensions first, PlanContext owner)
    {
        // Only a width recovered during this invocation can start a move.
        // Old rows, grid strings and previously placed tags remain obstacles.
        var seeds = drawn.Where(r => r.Recovered && r.Stations.Count == 2 &&
            r.Stations[1].Value - r.Stations[0].Value <= 3 * plan.Paper)
            .OrderBy(r => r.Stations[1].Value - r.Stations[0].Value).ToList();
        if (seeds.Count == 0) return;
        var fixedRows = new HashSet<ElementId>();
        if (owner.TryCreate("Проверка засечек и выносных линий", () =>
        {
            var paper = plan.Paper;
            var scene = Printed();
            var candidates = drawn.Concat(first.drawn).Where(r => r.Dim.IsValidObject &&
                scene.TryGetValue(r.Dim.Id, out var item) && item.HasNumbers(r.Stations.Count - 1))
                .ToDictionary(r => r.Dim.Id);

            // Test the inexpensive translation first. Revit can shorten or
            // lengthen individual witnesses on a move, so the regenerated
            // print geometry is decisive for both halves of a swap.
            bool TryMove(Shift firstMove, Shift? second = null)
            {
                var moves = second == null ? new[] { firstMove } : new[] { firstMove, second };
                Ink? previous = null;
                foreach (var m in moves)
                {
                    var proposed = scene[m.Id].Shift(m.Row.Horizontal, m.Amount, m.Shelf, m.ShelfShift);
                    if ((m.ShelfShift != 0 || !m.Shelf.HasValue) && !proposed.FitsModel(plan.Layout)) return false;
                    if (previous != null && !previous.ClearOf(proposed)) return false;
                    var gap = second == null ? 0.3 : 0.15;
                    if (scene.Any(p => p.Key != firstMove.Id && p.Key != second?.Id &&
                        !proposed.ClearOf(p.Value, gap, scene[m.Id]))) return false;
                    previous = proposed;
                }
                using var sub = new SubTransaction(Doc);
                if (sub.Start() != TransactionStatus.Started) return false;
                foreach (var m in moves) ApplyShift(m);
                var actual = Printed();
                foreach (var m in moves)
                {
                    if (!actual.TryGetValue(m.Id, out var test) || !test.HasNumbers(m.Row.Stations.Count - 1) ||
                        actual.Any(p => p.Key != m.Id && !test.ClearOf(p.Value, 0.04, scene[m.Id])))
                    {
                        sub.RollBack();
                        return false;
                    }
                }
                if (sub.Commit() != TransactionStatus.Committed) return false;
                scene = actual;
                foreach (var m in moves) fixedRows.Add(m.Id);
                return true;
            }

            bool Slide(Drawn row)
            {
                var valid = SectionTest(row);
                if (valid == null) return false;
                // Prefer half-millimetre steps. Try the intervening
                // quarter steps when the available section is short.
                foreach (int i in Enumerable.Range(1, 16).OrderBy(k => k % 2))
                foreach (var side in new[] { -1, 1 })
                {
                    var offset = i * side * 0.25 * paper;
                    if (!valid(row.Axis + offset)) continue;
                    if (TryMove(new(row, offset))) return true;
                    // If the outside number would land on another tick,
                    // let its shelf move less than the axis of the chain.
                    if (row.Stations.Count != 3 || Math.Abs(offset) < paper) continue;
                    foreach (DimensionSegment segment in row.Dim.Segments)
                    {
                        var shelf = Across(plan.Project(segment.TextPosition), row.Horizontal);
                        if ((shelf - row.Axis) * side < 5 * paper) continue;
                        if (TryMove(new(row, offset, shelf, offset - side * paper))) return true;
                    }
                }
                return false;
            }

            bool Swap(Drawn row, Drawn other)
            {
                if (row.Horizontal != other.Horizontal || row.Stations.Count != 2 || other.Stations.Count != 2 ||
                    !row.Stations.Any(s => other.Stations.Any(t => t.Reference.ElementId == s.Reference.ElementId)) ||
                    Math.Abs(row.Axis - other.Axis) > 5 * paper) return false;
                var left = SectionTest(row);
                var right = SectionTest(other);
                if (left == null || right == null) return false;
                double direction = Math.Sign(other.Axis - row.Axis);
                var text = Across(plan.Project(other.Dim.TextPosition), other.Horizontal);
                if (Math.Abs(text - other.Axis) < 4 * paper) return false;
                for (int i = 1; i <= 8; i++)
                {
                    var offset = other.Axis - row.Axis - i * 0.25 * paper * direction;
                    if (Math.Abs(text - other.Axis + offset) >= 4 * paper &&
                        left(row.Axis + offset) && right(other.Axis - offset) &&
                        TryMove(new(row, offset), new(other, -offset, text))) return true;
                }
                return false;
            }

            bool Outside(Drawn row)
            {
                if (row.Stations.Count != 2 || row.Stations[0].Reference.ElementId != row.Stations[1].Reference.ElementId ||
                    SectionTest(row)?.Invoke(row.Axis) != true) return false;
                var run = runs.FirstOrDefault(r => r.Wall.Id == row.Stations[0].Reference.ElementId);
                if (run == null || run.Max - run.Min > 2 * paper) return false;
                var side = Math.Sign(Across(plan.Project(row.Dim.TextPosition), row.Horizontal) - row.Axis);
                for (int i = 13; i <= 18; i++)
                    if (side != 0 && TryMove(new Shift(row, side * i * 0.25 * paper))) return true;
                return false;
            }

            foreach (var r in seeds)
            {
                if (!r.Dim.IsValidObject) continue;
                var id = r.Dim.Id;
                if (!candidates.ContainsKey(id) || fixedRows.Contains(id)) continue;
                foreach (var next in scene.Keys.ToList())
                {
                    if (id == next || !scene[id].AtTick(scene[next])) continue;
                    if (owner.NewOpeningShelves.TryGetValue(next, out var hole) &&
                        Reroute(next, hole, ref scene)) break;
                    if (Slide(r)) break;
                    if (!fixedRows.Contains(next) && candidates.TryGetValue(next, out var other) &&
                        (Swap(r, other) || Slide(other))) break;
                    if (Outside(r)) break;
                }
            }
        })) movedRows.UnionWith(fixedRows);
    }

    private readonly HashSet<ElementId> movedRows = [];

    private void CheckMovedRows()
    {
        foreach (var id in movedRows)
            if (Doc.GetElement(id) is not Dimension d || !d.IsValid || !d.AreReferencesAvailable)
                throw new InvalidOperationException($"После сдвига размер потерял опоры · ID {id}.");
    }

    private bool Reroute(ElementId id, PlanBox hole, ref Dictionary<ElementId, Ink> scene)
    {
        if (Doc.GetElement(id) is not IndependentTag { HasLeader: true,
                TagOrientation: TagOrientation.Horizontal, LeaderEndCondition: LeaderEndCondition.Free } tag ||
            tag.GetTaggedReferences().Count != 1) return false;
        var reference = tag.GetTaggedReferences().Single();
        if (!tag.HasLeaderElbow(reference)) return false;
        var head = plan.Project(tag.TagHeadPosition);
        var elbow = plan.Project(tag.GetLeaderElbow(reference));
        var side = Math.Sign(elbow.X - head.X);
        var paper = plan.Paper;
        var endZ = tag.GetLeaderEnd(reference).Z;
        var min = PlanLayout.ShelfLabelHalf(tag.TagText.TrimEnd('-'), paper) + 0.25 * paper;
        for (int step = 0; step <= 12; step++)
        {
            var bend = elbow.Shift(-side * step * 0.1 * paper, 0);
            if ((bend.X - head.X) * side < min) break;
            foreach (var end in PlanLayout.OpeningEnds(hole, head))
            {
                var test = new Ink(paper);
                test.Line(end, bend, false);
                if (scene.Any(p => p.Key != id && !test.ClearOf(p.Value, 0.18))) continue;
                using var sub = new SubTransaction(Doc);
                if (sub.Start() != TransactionStatus.Started) return false;
                tag.SetLeaderEnd(reference, plan.Point(end, endZ));
                tag.SetLeaderElbow(reference, plan.Point(bend, tag.TagHeadPosition.Z));
                var actual = Printed();
                bool Same(XYZ value, PlanPoint expected) =>
                    value.DistanceTo(plan.Point(expected, value.Z)) < 0.01 * paper;
                if (actual.TryGetValue(id, out var updated) && actual.All(p => p.Key == id ||
                    updated.ClearOf(p.Value, 0.04)) && Same(tag.TagHeadPosition, head) &&
                    Same(tag.GetLeaderEnd(reference), end) && Same(tag.GetLeaderElbow(reference), bend))
                {
                    if (sub.Commit() != TransactionStatus.Committed) return false;
                    scene = actual;
                    return true;
                }
                sub.RollBack();
            }
        }
        return false;
    }
#endif
}
