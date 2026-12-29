namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    public sealed partial class OpeningMap
    {
        // Balance a horizontal leader between the nearest symbol edge
        // (including untagged cuts) and a dash cap on the opposite side.
        private double? BalancedHeight(OpeningLeader r, PlanBox hole)
        {
            var y = r.End.Y;
            var span = PlanBox.Span(r.End, r.Bend);
            double lower = double.NegativeInfinity, upper = double.PositiveInfinity;
            // The projected symbol bounds run along the centre of a 0.20 mm outline.
            foreach (var b in solid)
            {
                if (b.Right <= span.Left || span.Right <= b.Left) continue;
                if (b.Top < y) lower = Math.Max(lower, b.Top + .10 * paper);
                if (b.Bottom > y) upper = Math.Min(upper, b.Bottom - .10 * paper);
            }
            if (Math.Min(y - lower, upper - y) >= .15 * paper) return null;

            double below = double.NegativeInfinity, above = double.PositiveInfinity;
            foreach (var s in strokes)
            {
                if (!CrossesDash(r.End, r.Bend, s)) continue;
                if (s.Top < y) below = Math.Max(below, s.Top - DashPadding * paper);
                if (s.Bottom > y) above = Math.Min(above, s.Bottom + DashPadding * paper);
            }
            if (y - lower < upper - y ? above >= upper : below <= lower) return null;
            lower = Math.Max(lower, below);
            upper = Math.Min(upper, above);
            var middle = (lower + upper) / 2;
            if (middle <= hole.Bottom || middle >= hole.Top || upper - lower < .30 * paper) return null;
            return middle;
        }

        // A tight corner can require a second shelf to move. Only accept the
        // pair if both choices clear the remaining annotations and openings.
        private void ResolveCorners(IReadOnlyList<OpeningNote> marks, Choice[] current)
        {
            for (int i = 0; i < marks.Count; ++i)
            {
                var old = current[i];
                var route = old.Route;
                var note = marks[i];
                var hole = note.Hole;
                var area = hole.Expand(40 * paper);
                var others = marks.Where((m, j) => i != j && m.Hole.Intersects(area)).Select(m => m.Hole).ToArray();
                if (!others.Any(h => Crosses(route.End, route.Bend, h.Expand(0.15 * paper)) ||
                    old.Shelf.Intersects(h.Expand(0.104 * paper)))) continue;

                var near = ink.Where(e => Crosses(e.A, e.B, area)).ToList();
                var peers = Enumerable.Range(0, current.Length).Where(j => j != i &&
                    (current[j].Label.Intersects(area) || current[j].Shelf.Intersects(area) ||
                    Crosses(current[j].Route.End, current[j].Route.Bend, area))).ToArray();
                var centre = new PlanPoint((hole.Left + hole.Right) / 2, (hole.Bottom + hole.Top) / 2);
                var dx = (hole.Right - hole.Left) / 2;
                var dy = (hole.Top - hole.Bottom) / 2;
                var ends = new List<PlanPoint> { route.End, centre };
                foreach (double x in new[] { -.95, .95, 0 })
                foreach (double y in new[] { -.95, .95, 0 }) ends.Add(centre.Shift(x * dx, y * dy));

                bool ClearOfCuts(Choice c, int index, double gap)
                {
                    for (int j = 0; j < marks.Count; j++)
                    {
                        if (j == index) continue;
                        var cut = marks[j].Hole;
                        if (Crosses(c.Route.End, c.Route.Bend, cut.Expand(gap * paper)) ||
                            c.Shelf.Intersects(cut.Expand((gap - .046) * paper))) return false;
                    }
                    return true;
                }
                bool Fits(Choice c, int index)
                {
                    if (c.Label != current[index].Label && (AtCut(c) || grids.Any(c.Label.Intersects) ||
                        marks.Any(m => m.Hole.Intersects(c.Label.Expand(.2 * paper))))) return false;
                    var bar = c.Shelf.Expand(-.046 * paper);
                    var field = c.ThroughGap ? GridGapMap() : this;
                    return !c.Shelf.Intersects(marks[index].Hole.Expand(.17 * paper)) &&
                        !Crosses(c.Route.End, c.Route.Bend, c.Label.Expand(.18 * paper)) &&
                        field.Room(c.Route, new(bar.Right, bar.Top), near, .205 * paper, new(bar.Left, bar.Bottom)) &&
                        Clear(c) && LabelClear(c);
                }
                bool Conflict(Choice c, int index, Choice t)
                {
                    var before = current[index];
                    var changed = c.Shelf == before.Shelf ? c with { Shelf = PlanBox.Span(c.Route.End, c.Route.End) } : c;
                    return Touch(c, t, .205 * paper) || c.Label.Expand(.2 * paper).Intersects(t.Label) ||
                        NearNumber(changed, t, .35 * paper) || (c.Label != before.Label && NearNumber(t, c, .35 * paper));
                }
                bool Adjust(int j, Choice candidate)
                {
                    var prior = current[j];
                    var other = marks[j];
                    bool Try(Choice next)
                    {
                        if (Conflict(next, j, candidate) || !ClearOfCuts(next, j, .3) ||
                            peers.Any(k => k != j && Conflict(next, j, current[k])) || !Fits(next, j)) return false;
                        current[j] = next;
                        return true;
                    }
                    if (prior.Vertical) return false;
                    var r = prior.Route;
                    var direction = Math.Sign(r.Head.X - r.Bend.X);
                    for (int n = 1; n <= 65; n++)
                    {
                        var head = r.Head.Shift(n * direction * .1 * paper, 0);
                        if (Try(Original(other with { Original = r with { Head = head } }))) return true;
                    }
                    // When a long bar closes the space above both openings,
                    // turn it along the side of the upper opening instead.
                    if (other.Half <= 5 * paper) return false;
                    var text = Label(other);
                    foreach (var side in new[] { -1, 1 })
                    foreach (var offset in new[] { 1.2, 1.4, 1.0, 1.6 })
                    {
                        var x = (side > 0 ? other.Hole.Right : other.Hole.Left) + side * offset * paper;
                        var y = other.Hole.Top + 3.45 * paper;
                        var head = new PlanPoint(x, y);
                        var bend = head.Shift(0, -3 * paper);
                        var label = new PlanBox(x - text.Top, y + text.Left, x - text.Bottom, y + text.Right);
                        var bar = PlanBox.Around(head, 0, 2 * other.Half).Expand(.046 * paper);
                        if (Try(new Choice(new(r.End, bend, head), label, bar, 0) { Vertical = true })) return true;
                    }
                    return false;
                }

                bool Place(PlanPoint head, PlanPoint bend, List<PlanPoint> tips, double gap, bool pair = false)
                {
                    if (Math.Abs(bend.X - head.X) < Label(note).Right + .25 * paper) return false;
                    var bar = Shelf(bend, head, note.Half);
                    if (others.Any(h => bar.Intersects(h.Expand((gap - .046) * paper)))) return false;
                    var label = old.Label.Shift(head.X - route.Head.X, head.Y - route.Head.Y);
                    foreach (var end in tips)
                    {
                        if (Math.Abs(end.Y - bend.Y) < .04 * paper || others.Any(h => Crosses(end, bend, h.Expand(gap * paper)))) continue;
                        var c = old with { Route = new(end, bend, head), Shelf = bar, Label = label };
                        int clash = -1;
                        foreach (var j in peers)
                        {
                            if (!Conflict(c, i, current[j])) continue;
                            if (!pair || clash >= 0) { clash = -2; break; }
                            clash = j;
                        }
                        if (clash == -2 || !Fits(c, i) || clash >= 0 && !Adjust(clash, c)) continue;
                        current[i] = c;
                        return true;
                    }
                    return false;
                }

                // On an upright bar try the narrow passage beside the cut.
                if (old.Vertical)
                {
                    foreach (var h in others)
                    foreach (var x in new[] { h.Left - .18 * paper, h.Right + .18 * paper })
                    {
                        var shift = x - route.Head.X;
                        if (Math.Abs(shift) > paper) continue;
                        var c = old with { Route = new(route.End, route.Bend.Shift(shift, 0), route.Head.Shift(shift, 0)),
                            Label = old.Label.Shift(shift, 0), Shelf = old.Shelf.Shift(shift, 0) };
                        if (!ClearOfCuts(c, i, .179) || peers.Any(j => Conflict(c, i, current[j])) || !Fits(c, i)) continue;
                        current[i] = c;
                        break;
                    }
                    continue;
                }

                bool Slide()
                {
                    for (int k = 0; k <= 50; k++)
                    foreach (var sign in new[] { -1, 1 })
                    {
                        var y = k * .1 * paper * sign;
                        var head = route.Head.Shift(0, y);
                        var bend = route.Bend.Shift(0, y);
                        if (Place(head, bend, ends, .32, true) ||
                            Place(head, new(route.End.X, head.Y), ends, .27) ||
                            Place(head, new(centre.X, head.Y), ends, .27)) return true;
                        foreach (var along in new[] { -.5, .5, -1, 1 })
                            if (Place(head.Shift(along * paper, 0), bend.Shift(along * paper, 0), ends, .32)) return true;
                    }
                    return false;
                }
                if (Slide()) continue;

                bool Above()
                {
                    foreach (var j in peers)
                    {
                        var upper = marks[j];
                        if (upper.Half <= 5 * paper || upper.Hole.Bottom < centre.Y ||
                            !Crosses(route.End, route.Bend, upper.Hole.Expand(.15 * paper))) continue;
                        foreach (var side in new[] { -1, 1 })
                        for (int n = 1; n <= 24; n++)
                        {
                            var x = (side > 0 ? upper.Hole.Right : upper.Hole.Left) + side * 2 * paper;
                            var bend = new PlanPoint(x, upper.Hole.Top + n * .5 * paper);
                            if (Place(bend.Shift(side * (Label(note).Right + .3 * paper), 0), bend, ends, .29, true)) return true;
                        }
                    }
                    return false;
                }
                if (Above()) continue;

                // A long shelf trapped below a row of openings may fit upright
                // beyond a dashed grid. Keep the number at the same height and
                // pass only the horizontal leader through a measured gap.
                bool AcrossGrid()
                {
                    if (note.Half <= 5 * paper || patterned.Count == 0) return false;
                    var text = Label(note);
                    foreach (var offset in new[] { 0, -.5, .5, -.9, .9 })
                    for (int step = 2; step <= 60; step++)
                    foreach (var side in new[] { -1, 1 })
                    {
                        var tip = centre.Shift(0, offset * dy);
                        var bend = tip.Shift(side * step * .5 * paper, 0);
                        if (!patterned.Any(g => g.Top - g.Bottom > g.Right - g.Left && Crosses(tip, bend, g))) continue;
                        var head = new PlanPoint(bend.X, route.Head.Y);
                        if (Math.Abs(bend.Y - head.Y) < text.Right + .3 * paper) continue;
                        var label = new PlanBox(head.X - text.Top, head.Y + text.Left, head.X - text.Bottom, head.Y + text.Right);
                        Choice At(double y) => new(new(new(tip.X, y), new(bend.X, y), head), label,
                            new PlanBox(head.X, Math.Min(y, head.Y - note.Half),
                                head.X, Math.Max(y, head.Y + note.Half)).Expand(.046 * paper), 0)
                            { Vertical = true, ThroughGap = true };
                        bool Safe(Choice choice) => !grids.Any(choice.Shelf.Intersects) && ClearOfCuts(choice, i, .3) &&
                            !peers.Any(j => Conflict(choice, i, current[j])) && Fits(choice, i);
                        var c = At(tip.Y);
                        if (!GridGapMap().Clear(c) || !Safe(c)) continue;
                        if (BalancedHeight(c.Route, hole) is { } y && Math.Abs(y - head.Y) >= text.Right + .3 * paper)
                        {
                            var next = At(y);
                            if (Safe(next)) c = next;
                        }
                        current[i] = c;
                        return true;
                    }
                    return false;
                }
                if (AcrossGrid()) continue;

                // Nested outlines have no clear ray from the inside. Stop the
                // free end just short of the visible edge, within the tagged
                // family bounds. Keep the actual Revit reference unchanged.
                if (note.HostBounds is not { } family) continue;
                var offsets = new List<PlanPoint>();
                foreach (var distance in new[] { .32, .4, .25 })
                foreach (var sign in new[] { -1, 1 })
                foreach (var t in new[] { 0, -.98, .98, -.75, .75, -1, 1 })
                {
                    var h = distance * paper;
                    foreach (var p in new[] { centre.Shift(sign * (dx + h), t * dy), centre.Shift(t * dx, sign * (dy + h)) })
                        if (family.Expand(.0001 * paper).Intersects(PlanBox.Span(p, p))) offsets.Add(p);
                }
                if (Place(route.Head, route.Bend, offsets, .27)) continue;
                for (int k = 1; k <= 32 && current[i] == old; k++)
                foreach (var sign in new[] { -1, 1 })
                {
                    var head = route.Head.Shift(k * .5 * paper * sign, 0);
                    var bend = head.Shift(sign * 5.5 * paper, 0);
                    if (Place(head, bend, offsets, .32)) break;
                }
            }
        }
    }
}
