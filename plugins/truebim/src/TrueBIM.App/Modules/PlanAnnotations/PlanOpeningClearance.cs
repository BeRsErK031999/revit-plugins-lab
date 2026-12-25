namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    public sealed partial class OpeningMap
    {
        // Use the finite segments for the print clearance. Expanding
        // their bounding boxes again would close diagonal gaps at ticks.
        private readonly List<(PlanPoint A, PlanPoint B, double Extra)> ink = [];

        private static bool Close(PlanPoint a, PlanPoint b, PlanPoint c, PlanPoint d, double gap)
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
            List<(PlanPoint A, PlanPoint B, double Extra)> near, double gap)
        {
            foreach (var edge in near)
                if (Close(r.End, r.Bend, edge.A, edge.B, gap + edge.Extra) ||
                    Close(r.Bend, far, edge.A, edge.B, gap + edge.Extra)) return false;
            foreach (var g in grids)
            {
                var padded = g.Expand(gap - 0.07 * paper);
                if (Crosses(r.End, r.Bend, padded) || Crosses(r.Bend, far, padded)) return false;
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
    }
}
