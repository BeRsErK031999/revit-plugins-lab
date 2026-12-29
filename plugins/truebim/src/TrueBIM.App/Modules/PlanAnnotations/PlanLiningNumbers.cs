namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    public static PlanBox ShelfBounds(PlanPoint head, double half, double paper, bool vertical) =>
        vertical ? new(head.X - 4.2 * paper, head.Y - half, head.X + 1.2 * paper, head.Y + half)
                 : new(head.X - half, head.Y - 1.2 * paper, head.X + half, head.Y + 4.2 * paper);

    public sealed partial class OpeningMap
    {
        // At a shaft a tall opening can share a projection with a cut
        // in the lining. Two adjacent numbers on almost coincident
        // shelves can read as a single number even if no strokes meet.
        private void SeparateLiningNumbers(IReadOnlyList<OpeningNote> marks, Choice[] current)
        {
            bool Crowded(Choice a, Choice b) =>
                Math.Abs(a.Route.Head.Y - b.Route.Head.Y) < 0.6 * paper &&
                a.Label.Expand(0.85 * paper).Intersects(b.Label);
            for (int i = 0; i < marks.Count; ++i)
            {
                var upper = marks[i].Hole;
                if (upper.Top - upper.Bottom < 1.5 * paper || current[i].Vertical) continue;
                for (int j = 0; j < marks.Count; ++j)
                {
                    var lower = marks[j].Hole;
                    if (lower.Top - lower.Bottom >= 0.6 * paper || lower.Right - lower.Left <= paper ||
                        upper.Bottom <= lower.Top || upper.Bottom - lower.Top >= paper ||
                        lower.Right < upper.Left - 2 * paper || lower.Left >= upper.Right ||
                        !Crowded(current[i], current[j])) continue;
                    if (PlacePair(i, j, marks, current)) break;
                }
            }
        }

        private bool PlacePair(int i, int j, IReadOnlyList<OpeningNote> marks, Choice[] current)
        {
            var high = marks[i];
            var low = marks[j];
            var gap = 0.215 * paper;
            bool Free(Choice c, PlanPoint far)
            {
                if (Crosses(c.Route.End, c.Route.Bend, c.Label) || AtCut(c) || !Clear(c) ||
                    !Room(c.Route, far, ink, gap)) return false;
                for (int k = 0; k < current.Length; ++k)
                    if (k != i && k != j && (Touch(c, current[k], gap) ||
                        c.Label.Expand(0.85 * paper).Intersects(current[k].Label))) return false;
                return true;
            }

            // In the same shaft, stagger the two shelves to the right,
            // leaving the ends of the leaders inside their original cuts.
            if (low.Hole.Right > high.Hole.Left)
            {
                var lower = current[j].Route;
                var higher = current[i].Route;
                if (lower.Head.X <= lower.Bend.X || higher.Head.X <= higher.Bend.X) return false;
                for (double dx = 4; dx >= 2; dx -= 0.1)
                for (double dy = 2.4; dy >= 1.8; dy -= 0.1)
                {
                    var h = lower.Head.Shift(dx * paper, -dy * paper);
                    var b = h.Shift(-low.Half - 1.5 * paper, 0);
                    var a = Original(low with { Original = new(lower.End, b, h) });
                    if (!Free(a, h.Shift(low.Half, 0))) continue;
                    for (double shift = 3.4; shift >= 2; shift -= 0.1)
                    {
                        var head = higher.Head.Shift(-shift * paper, 0);
                        var bend = head.Shift(-high.Half - 0.5 * paper, 0);
                        var c = Original(high with { Original = new(higher.End, bend, head) });
                        if (bend.X < higher.End.X || !Free(c, head.Shift(high.Half, 0)) || Touch(a, c, gap) ||
                            a.Label.Left - c.Label.Right < 0.85 * paper) continue;
                        current[i] = c;
                        current[j] = a;
                        return true;
                    }
                }
                return false;
            }

            // For a neighbouring cut, bound the space on the left by
            // the nearest grid below and the two faces of the return.
            var axes = grids.Where(g => g.Left < low.Hole.Left && g.Right > high.Hole.Right &&
                g.Right - g.Left > g.Top - g.Bottom && g.Top < low.Hole.Bottom &&
                low.Hole.Bottom - g.Top < 4 * paper).ToList();
            if (axes.Count == 0) return false;
            var grid = axes.Max(g => (g.Top + g.Bottom) / 2);
            var sides = solid.Where(b => b.Bottom < high.Hole.Bottom + paper && b.Top > high.Hole.Bottom + 0.1 * paper &&
                b.Right < low.Hole.Left && b.Top - b.Bottom > b.Right - b.Left).ToList();
            var walls = sides.Where(b => b.Bottom <= grid && low.Hole.Left - b.Right < 30 * paper).ToList();
            if (walls.Count == 0) return false;
            var left = walls.Max(b => b.Right);
            var right = sides.Where(b => b.Left > left).Select(b => b.Left).DefaultIfEmpty(left).Min();
            if (right - left < 6 * paper) return false;
            var endLow = new PlanPoint(low.Hole.Left + (low.Hole.Right - low.Hole.Left) * 0.12,
                low.Hole.Bottom + (low.Hole.Top - low.Hole.Bottom) * 0.06);
            var endHigh = current[i].Route.End;
            var lowText = Label(low);
            var highText = Label(high);
            var bottom = new PlanPoint(left - lowText.Left + 0.38 * paper, grid + 0.24 * paper);
            var bottomFar = bottom.Shift(-low.Half, 0);
            var runs = new List<Choice>();
            for (double d = 3.5; d <= 12; d += 0.5)
            {
                var elbow = bottom.Shift(d * paper, 0);
                if (elbow.X > endLow.X - paper || d * paper <= low.Half) continue;
                var c = Original(low with { Original = new(endLow, elbow, bottom) });
                if (Free(c, bottomFar)) runs.Add(c);
            }
            if (runs.Count == 0) return false;
            bool Accept(Choice c, PlanPoint far)
            {
                if (!Free(c, far)) return false;
                foreach (var a in runs)
                {
                    if (Touch(a, c, gap)) continue;
                    current[i] = c;
                    current[j] = a;
                    return true;
                }
                return false;
            }
            var x = right - highText.Right - 0.4 * paper;
            if (x + highText.Left - runs[0].Label.Right >= 1.5 * paper)
                for (double dy = 0.5; dy <= 2; dy += 0.1)
                for (double dx = 3; dx <= 10; dx += 0.25)
                {
                    var h = new PlanPoint(x, grid + dy * paper);
                    var b = h.Shift(dx * paper, 0);
                    if (b.X >= endHigh.X - paper || dx * paper <= high.Half) continue;
                    if (Accept(Original(high with { Original = new(endHigh, b, h) }), h.Shift(-high.Half, 0))) return true;
                }
            // If two horizontal numbers do not fit, turn only the
            // upper tag, keeping its native rule and its reference.
            for (double dx = 0.35; dx <= 1.5; dx += 0.1)
            for (double dy = 0.55; dy <= 1.6; dy += 0.1)
            {
                var bend = new PlanPoint(right - dx * paper, grid + dy * paper);
                var head = bend.Shift(0, high.Half + 0.8 * paper);
                var far = head.Shift(0, high.Half);
                var label = new PlanBox(head.X - highText.Top, head.Y + highText.Left,
                    head.X - highText.Bottom, head.Y + highText.Right);
                if (label.Left - runs[0].Label.Right < 0.45 * paper) continue;
                var choice = new Choice(new(endHigh, bend, head), label, PlanBox.Span(bend, far).Expand(0.046 * paper), 0)
                    { Vertical = true };
                if (Accept(choice, far)) return true;
            }
            return false;
        }
    }
}
