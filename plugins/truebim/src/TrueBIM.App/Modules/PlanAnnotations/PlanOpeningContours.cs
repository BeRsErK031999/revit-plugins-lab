namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    public sealed partial class OpeningMap
    {
        // Work after the number spacing pass. At a tight intersection the
        // pointer may only need a different point inside its own opening.
        private void AvoidOtherOpenings(IReadOnlyList<OpeningNote> marks, Choice[] current)
        {
            for (int i = 0; i < marks.Count; ++i)
            {
                var old = current[i];
                var route = old.Route;
                var mark = marks[i] with { Original = route };
                var hole = mark.Hole;
                var area = hole.Expand(40 * paper);
                var others = marks.Where((m, j) => i != j && m.Hole.Intersects(area))
                    .Select(m => m.Hole).ToList();
                bool Hits(Choice c, double margin) => others.Any(h =>
                    Crosses(c.Route.End, c.Route.Bend, h.Expand(margin * paper)) ||
                    c.Shelf.Intersects(h.Expand((margin - 0.046) * paper)));
                if (!Hits(old, 0.15)) continue;
                var peers = current.Where((_, j) => j != i).ToList();
                var field = old.ThroughGap ? GridGapMap() : this;
                var near = ink.Where(e => Crosses(e.A, e.B, area)).ToList();
                bool Accept(Choice c)
                {
                    if (Hits(c, 0.24) || !Clear(c) || Crosses(c.Route.End, c.Route.Bend, c.Label.Expand(0.18 * paper))) return false;
                    if (c.Label != old.Label && (AtCut(c) || grids.Any(c.Label.Intersects) ||
                        marks.Any(m => c.Label.Expand(0.2 * paper).Intersects(m.Hole)))) return false;
                    if (c.Shelf.Intersects(hole.Expand(.18 * paper))) return false;
                    var bar = c.Shelf.Expand(-0.046 * paper);
                    if (!field.Room(c.Route, new(bar.Right, bar.Top), near, 0.205 * paper, new(bar.Left, bar.Bottom))) return false;
                    return !peers.Any(t => Touch(c, t, 0.205 * paper) || NearNumber(c, t, 0.38 * paper) ||
                        NearNumber(t,c, 0.35 * paper) || c.Label.Expand(0.2 * paper).Intersects(t.Label));
                }
                var centre = new PlanPoint((hole.Left + hole.Right) / 2, (hole.Bottom + hole.Top) / 2);
                var ends = new List<PlanPoint> { route.End };
                ends.AddRange(OpeningEnds(hole, centre));
                foreach (double x in new[] { -0.45, 0, 0.45, -0.25, 0.25 })
                foreach (double y in new[] { -0.45, 0, 0.45, -0.25, 0.25 })
                    ends.Add(centre.Shift(x * (hole.Right - hole.Left), y * (hole.Top - hole.Bottom)));
                var free = ends.Distinct().Where(p => !others.Any(h => h.Expand(0.24 * paper).Intersects(PlanBox.Span(p, p)))).ToList();
                if (free.Count == 0) continue;

                // Keep the bar in place before trying small parallel shifts.
                bool Local(double offset)
                {
                    var dx = old.Vertical ? offset : 0;
                    var dy = old.Vertical ? 0 : offset;
                    var r = route with { Head = route.Head.Shift(dx, dy), Bend = route.Bend.Shift(dx, dy) };
                    double Along(PlanPoint p) => old.Vertical ? p.Y : p.X;
                    var side = Math.Sign(Along(r.Bend)-Along(r.Head));
                    for (int n = 0; n <= (offset == 0 ? 48 : 5); ++n)
                    foreach (int dir in new[] { -1, 1 })
                    {
                        var move = dir * n * 0.1 * paper;
                        var b = r.Bend.Shift(old.Vertical ? 0 : move, old.Vertical ? move : 0);
                        if ((Along(b)-Along(r.Head))*side < Label(mark).Right + 0.25 * paper) continue;
                        var a = old.Vertical ? r.Head.Shift(0, -mark.Half) : r.Head.Shift(-mark.Half, 0);
                        var z = old.Vertical ? r.Head.Shift(0,mark.Half) : r.Head.Shift(mark.Half, 0);
                        if (Along(b) < Along(a)) a = b;
                        if (Along(b) > Along(z)) z = b;
                        var shelf = PlanBox.Span(a, z).Expand(0.046 * paper);
                        foreach (var p in free)
                        {
                            var c = old with { Route = new(p, b, r.Head), Shelf = shelf, Label = old.Label.Shift(dx, dy) };
                            if (!Accept(c)) continue;
                            current[i] = c;
                            return true;
                        }
                    }
                    return false;
                }
                if (Local(0)) continue;
                if (Enumerable.Range(1, 18).Any(k => Local(k * 0.1 * paper) || Local(-k * 0.1 * paper))) continue;
                var cuts = others.Select(h => h.Expand(0.24 * paper)).ToList();
                var options = field.Options(mark, true, wideEnds: true, avoid: cuts)
                    .Concat(field.VerticalOptions(mark, cuts));
                var best = options.Select(c => c with { ThroughGap = old.ThroughGap }).Where(Accept).OrderBy(c =>
                    Math.Abs(c.Route.Head.X - route.Head.X) + Math.Abs(c.Route.Head.Y - route.Head.Y) +
                    (old.Vertical == c.Vertical ? 0 : 4 * paper)).FirstOrDefault();
                if (best != default) current[i] = best;
            }
        }
    }
}
