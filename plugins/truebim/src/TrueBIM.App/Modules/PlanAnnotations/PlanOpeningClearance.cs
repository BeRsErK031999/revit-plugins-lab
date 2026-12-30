namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    public sealed partial class OpeningMap
    {
        // Use the finite segments for the print clearance. Expanding
        // their bounding boxes again would close diagonal gaps at ticks.
        private readonly List<(PlanPoint A, PlanPoint B, double Extra)> ink = [];

        internal static bool Close(PlanPoint a, PlanPoint b, PlanPoint c, PlanPoint d, double gap)
        {
            if (!PlanBox.Span(a, b).Expand(gap).Intersects(PlanBox.Span(c, d))) return false;
            bool Near(PlanPoint p, PlanPoint start, PlanPoint end)
            {
                double x = end.X - start.X, y = end.Y - start.Y;
                double u = p.X - start.X, v = p.Y - start.Y;
                var t = Math.Min(1, Math.Max(0, (u * x + v * y) / Math.Max(1e-14, x * x + y * y)));
                return (u - t * x) * (u - t * x) + (v - t * y) * (v - t * y) < gap * gap;
            }
            return Near(a, c, d) || Near(b, c, d) || Near(c, a, b) || Near(d, a, b);
        }

        private bool Room(OpeningLeader r, PlanPoint far,
            List<(PlanPoint A, PlanPoint B, double Extra)> near, double gap, PlanPoint? start = null)
        {
            foreach (var edge in near)
                if (Close(r.End, r.Bend, edge.A, edge.B, gap + edge.Extra) ||
                    Close(start ?? r.Bend, far, edge.A, edge.B, gap + edge.Extra)) return false;
            foreach (var g in grids)
            {
                var padded = g.Expand(gap - 0.07 * paper);
                if (Crosses(r.End, r.Bend, padded) || Crosses(start ?? r.Bend, far, padded)) return false;
            }
            return true;
        }

        // Two 0.1 mm strokes need just over 0.2 mm between centrelines
        // to retain 0.1 mm of white space after rounding on export.
        private void Widen(IReadOnlyList<OpeningNote> marks, Choice[] current)
        {
            bool Move(int i, double target, bool pair)
            {
                var old = current[i];
                var route = old.Route;
                var mark = marks[i];
                var hole = mark.Hole;
                // Include the entire stroke even if the free end is far
                // from the shelf. Local trials move at most 1 mm.
                var area = new PlanBox(Math.Min(hole.Left, old.Shelf.Left), Math.Min(hole.Bottom, old.Shelf.Bottom),
                    Math.Max(hole.Right, old.Shelf.Right), Math.Max(hole.Top, old.Label.Top)).Expand(2 * paper);
                var near = ink.Where(e => Crosses(e.A, e.B, area)).ToList();
                var others = Enumerable.Range(0, current.Length).Where(j => j != i &&
                    (current[j].Label.Intersects(area) || current[j].Shelf.Intersects(area) ||
                        Crosses(current[j].Route.End, current[j].Route.Bend, area))).ToList();
                var gap = target * paper;
                bool Room(Choice c)
                {
                    var r = c.Route;
                    var far = r.Head.Shift(r.Head.X < r.Bend.X ? -mark.Half : mark.Half, 0);
                    return this.Room(r, far, near, gap);
                }
                bool Free(Choice c) => !others.Any(j => Touch(c, current[j], gap));
                if (Room(old) && Free(old)) return true;
                var alternatives = new Dictionary<int, List<Choice>>();
                var centre = new PlanPoint((hole.Left + hole.Right) / 2, (hole.Bottom + hole.Top) / 2);
                var ends = new List<PlanPoint> { route.End };
                ends.AddRange(OpeningEnds(hole, centre));
                foreach (var sx in new[] { -0.45, 0.45, -0.49, 0.49, -0.1, 0.1, -0.05, 0.05 })
                    foreach (var sy in new[] { 0, -0.25, 0.25, 0.32, -0.32, 0.45, -0.45 })
                        ends.Add(centre.Shift((hole.Right - hole.Left) * sx, (hole.Top - hole.Bottom) * sy));
                bool Adjust(PlanPoint head, double dx)
                {
                    var bend = new PlanPoint(route.Bend.X + dx * paper, head.Y);
                    if (Math.Abs(bend.X - head.X) < mark.Half + 0.15 * paper) return false;
                    var basis = Original(mark with { Original = new(route.End, bend, head) });
                    if (head != route.Head && AtCut(basis)) return false;
                    foreach (var end in ends)
                    {
                        var trial = basis with { Route = new(end, bend, head) };
                        var x = end.X - bend.X;
                        var y = end.Y - bend.Y;
                        if (-x * Math.Sign(bend.X - head.X) > Math.Abs(y) || x * x + y * y < 0.64 * paper * paper ||
                            Crosses(end, bend, trial.Label) || !Room(trial)) continue;
                        if (!Free(trial))
                        {
                            if (!pair) continue;
                            var hits = others.Where(k => Touch(trial, current[k], gap)).Take(2).ToList();
                            if (hits.Count != 1) continue;
                            int j = hits[0];
                            if (!alternatives.TryGetValue(j, out var variants)) alternatives[j] = variants = [];
                            if (variants.Count < 4 && variants.All(c => c.Route.Bend != bend) && Clear(trial)) variants.Add(trial);
                            continue;
                        }
                        if (!Clear(trial)) continue;
                        current[i] = trial;
                        return true;
                    }
                    return false;
                }
                bool Slide(PlanPoint head)
                {
                    foreach (double dx in new[] { 0, -0.04, 0.04, -0.1, 0.1, -0.25, 0.25, -0.5, 0.5, -1, 1 })
                        if (Adjust(head, dx)) return true;
                    return false;
                }
                if (Slide(route.Head)) return true;
                foreach (double d in new[] { 0.02, 0.04, 0.06, 0.08, 0.10, 0.12, 0.15, 0.25, 0.5, 1.0 })
                    if (Slide(route.Head.Shift(0, d * paper)) || Slide(route.Head.Shift(0, -d * paper)) ||
                        Slide(route.Head.Shift(d * paper, 0)) || Slide(route.Head.Shift(-d * paper, 0)) ||
                        Slide(route.Head.Shift(0.02 * paper, d * paper)) || Slide(route.Head.Shift(d * paper, d * paper)) ||
                        Slide(route.Head.Shift(-d * paper, d * paper))) return true;
                // Try up to four distinct elbows against a single
                // neighbour. Keep both changes only if both routes fit.
                foreach (var group in alternatives)
                foreach (var trial in group.Value)
                {
                    current[i] = trial;
                    if (Move(group.Key, target, false)) return true;
                    current[i] = old;
                }
                return false;
            }
            // Prefer a small reserve. If there is no room, leave the
            // collision-free placement intact and try the pair together.
            for (int i = 0; i < current.Length; i++) Move(i, 0.225, false);
            for (int i = 0; i < current.Length; i++) Move(i, 0.205, true);
        }

        // The text box includes a margin above and below the ink. The
        // standard shelf digits occupy 0.50 to 3.04 mm above the bar.
        // Measure the diagonal against the four finite edges as well:
        // inflating a corner alone can flag a clear oblique leader.
        private bool NearNumber(Choice from, Choice to, double gap)
        {
            var box = to.Label;
            box = to.Vertical
                ? box with { Left = box.Left + 0.05 * paper, Right = box.Right - 0.025 * paper }
                : box with { Bottom = box.Bottom + 0.025 * paper, Top = box.Top - 0.05 * paper };
            if (from.Shelf.Expand(gap - 0.046 * paper).Intersects(box)) return true;
            var a = from.Route.End;
            var b = from.Route.Bend;
            if (!Crosses(a, b, box.Expand(gap))) return false;
            var tl = new PlanPoint(box.Left, box.Top);
            var tr = new PlanPoint(box.Right, box.Top);
            var bl = new PlanPoint(box.Left, box.Bottom);
            var br = new PlanPoint(box.Right, box.Bottom);
            return Crosses(a, b, box) || Close(a, b, tl, tr, gap) || Close(a, b, bl, br, gap) ||
                Close(a, b, tl, bl, gap) || Close(a, b, tr, br, gap);
        }

        private void WidenNumberGaps(IReadOnlyList<OpeningNote> marks, Choice[] current)
        {
            // 0.30 mm of white space plus half the line weight. Allow a
            // further 0.05 mm for rounding when placing a replacement.
            var limit = 0.35 * paper;
            var target = 0.4 * paper;
            var lineGap = 0.205 * paper;
            bool Clash(Choice a, Choice b) => Touch(a, b, lineGap) || a.Label.Expand(0.31 * paper).Intersects(b.Label) ||
                NearNumber(a, b, target) || NearNumber(b, a, target);

            for (int i = 0; i < current.Length; i++)
            for (int j = 0; j < current.Length; j++)
            {
                if (i == j || !NearNumber(current[i], current[j], limit)) continue;
                var fixedTags = current.Where((_, k) => k != i && k != j).ToList();

                // Keep both the full bar (including overhang beyond the elbow)
                // and the diagonal away from the surrounding annotation.
                bool Fits(Choice c, OpeningMap field)
                {
                    if (marks.Any(m => c.Shelf.Intersects(m.Hole.Expand(0.18 * paper))) ||
                        fixedTags.Any(t => Clash(c, t)) || AtCut(c) ||
                        Crosses(c.Route.End, c.Route.Bend, c.Label.Expand(0.18 * paper)) ||
                        field != this && grids.Any(c.Label.Intersects)) return false;
                    var shelf = c.Shelf.Expand(-0.046 * paper);
                    return field.Room(c.Route, new(shelf.Right, shelf.Top), ink, lineGap, new(shelf.Left, shelf.Bottom));
                }

                var crosswise = current[i].Vertical || current[j].Vertical;
                var stacked = current[i].Shelf.Bottom > current[j].Label.Top;
                var order = Math.Sign(current[i].Route.Head.Y - current[j].Route.Head.Y);

                // Slide along the shelf first. With one number directly
                // above another, move whole shelves apart instead.
                List<(Choice Choice, double Cost)> Trials(int k, OpeningMap field, bool local)
                {
                    var old = current[k];
                    var mark = marks[k] with { Original = old.Route };
                    double Distance(PlanPoint a, PlanPoint b) =>
                        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
                    double Move(Choice c) => Distance(c.Route.Head, old.Route.Head) +
                        0.2 * Distance(c.Route.Bend, old.Route.Bend) + 0.15 * Distance(c.Route.End, old.Route.End) +
                        (c.Vertical == old.Vertical ? 0 : 4 * paper);
                    var cuts = marks.Where(m => !m.Hole.Intersects(mark.Hole))
                        .Select(m => m.Hole.Expand(0.2 * paper)).ToList();
                    var list = new List<(Choice Choice, double Cost)>();
                    if (!local || !fixedTags.Any(t => Clash(old, t))) list.Add((old, 0));
                    if (local)
                    {
                        var r = old.Route;
                        var minRun = Label(mark).Right + 0.3 * paper;
                        int[] directions = stacked ? [1] : [-1, 1];
                        for (int n = 1; n <= 30; n++)
                        foreach (int side in directions)
                        {
                            var step = n * 0.05 * paper;
                            double dx = stacked ? 0 : side * step;
                            double dy = stacked ? (k == i ? step : -step) : 0;
                            var head = r.Head.Shift(dx, dy);
                            var bend = r.Bend.Shift(0, dy);
                            if (Math.Sign(r.Head.X - r.Bend.X) * (head.X - bend.X) < minRun) continue;
                            var c = Original(mark with { Original = new(r.End, bend, head) });
                            if (!Clear(c) || cuts.Any(h => Crosses(r.End, bend, h)) || !Fits(c, field)) continue;
                            list.Add((c, Move(c)));
                        }
                        return list.OrderBy(t => t.Cost).ToList();
                    }
                    // Preserve compact rows. Allow a new orientation and a
                    // wider search for long bars and for a gap in an axis.
                    bool keepNear = field == this && mark.Half <= 5 * paper;
                    IEnumerable<Choice> options = [];
                    if (!keepNear || !old.Vertical)
                        options = field.Options(mark, true, wideEnds: true, avoid: cuts, keepNear: keepNear);
                    if (!keepNear || old.Vertical)
                        options = options.Concat(field.VerticalOptions(mark, cuts, keepNear));
                    foreach (var c in options)
                    {
                        if (!Fits(c, field)) continue;
                        var cost = Move(c);
                        if (blocks.Any(c.Shelf.Expand(0.18 * paper).Intersects)) cost += 0.5 * paper;
                        if (mark.Half > 5 * paper && solid.Any(c.Shelf.Intersects)) cost += 0.5 * paper;
                        list.Add((c with { ThroughGap = field != this }, cost));
                    }
                    return list.OrderBy(t => t.Cost).ToList();
                }

                // Include both unchanged positions at zero cost. Stop each
                // sorted run as soon as it cannot improve the best pair.
                bool TryPair(OpeningMap field, bool local = false)
                {
                    var first = Trials(i, field, local);
                    var second = Trials(j, field, local);
                    double best = double.PositiveInfinity;
                    int budget = 1_000_000;
                    foreach (var a in first)
                    {
                        if (a.Cost >= best || budget <= 0) break;
                        foreach (var b in second)
                        {
                            if (--budget < 0 || a.Cost + b.Cost >= best) break;
                            // Do not reverse overlapping parallel shelves.
                            if (order != 0 && !crosswise && !a.Choice.Vertical && !b.Choice.Vertical &&
                                a.Choice.Shelf.Left < b.Choice.Shelf.Right && b.Choice.Shelf.Left < a.Choice.Shelf.Right &&
                                order * (a.Choice.Route.Head.Y - b.Choice.Route.Head.Y) < lineGap) continue;
                            if (Clash(a.Choice, b.Choice) || !Clear(a.Choice) || !Clear(b.Choice)) continue;
                            current[i] = a.Choice;
                            current[j] = b.Choice;
                            best = a.Cost + b.Cost;
                            break;
                        }
                    }
                    return best < double.PositiveInfinity;
                }
                if (!crosswise && TryPair(this, true)) continue;
                if (!TryPair(this) && patterned.Count != 0) TryPair(GridGapMap());
            }
        }
    }
}
