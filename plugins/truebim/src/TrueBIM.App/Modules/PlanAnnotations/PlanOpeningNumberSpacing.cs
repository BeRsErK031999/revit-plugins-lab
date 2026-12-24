namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    public sealed partial class OpeningMap
    {
        // The overall depth of a curtain wall can include space on both
        // sides of its panels. Narrow only that envelope, only for this pass.
        internal Func<PlanBox, PlanBox?>? CurtainBounds { get; set; }

        // A single row can contain several adjacent pairs. Move them
        // together so a wider gap never consumes the next one.
        private void SpreadNumbers(IReadOnlyList<OpeningNote> marks, Choice[] current)
        {
            var order = Enumerable.Range(0, current.Length).Where(i => !current[i].Vertical)
                .OrderBy(i => current[i].Label.Left).ToList();
            while (order.Count > 1)
            {
                var row = new List<int> { order[0] };
                order.RemoveAt(0);
                for (int k = 0; k < order.Count; ++k)
                {
                    var a = current[row[row.Count - 1]].Label;
                    var b = current[order[k]].Label;
                    if (b.Left > a.Right + 0.19 * paper) break;
                    if (b.Left < a.Right || !a.Expand(0.19 * paper).Intersects(b) ||
                        Math.Abs(a.Bottom - b.Bottom) > 2 * paper) continue;
                    row.Add(order[k]);
                    order.RemoveAt(k--);
                }
                if (row.Count is >= 2 and <= 8) SpreadRow(row, marks, current);
            }
        }

        private void SpreadRow(List<int> row, IReadOnlyList<OpeningNote> marks, Choice[] current)
        {
            var gap = 0.205 * paper;
            var fixedTags = current.Where((c, i) => !row.Contains(i)).ToList();
            var options = new List<List<Choice>>();
            var heights = new List<Choice>();
            var turns = new List<Choice>();
            var first = current[row[0]];
            foreach (int i in row)
            {
                var old = current[i];
                var m = marks[i];
                var r = old.Route;
                var side = Math.Sign(r.Head.X - r.Bend.X);
                var trials = new List<Choice> { old };
                options.Add(trials);
                bool Free(Choice c, PlanPoint far)
                {
                    if (AtCut(c) || Crosses(c.Route.End, c.Route.Bend, c.Label) ||
                        !Clear(c) || !Room(c.Route, far, ink, gap)) return false;
                    return !fixedTags.Any(t => Touch(c, t, gap) || c.Label.Expand(0.31 * paper).Intersects(t.Label));
                }
                // Reserve a perpendicular option for pairs trapped between
                // a grid and a tick. The free tip must stay inside its hole.
                if (row.Count == 2 && i == row[0] && side < 0 && m.Half <= 2.5 * paper)
                {
                    var text = Label(m);
                    var hole = m.Hole;
                    var centre = new PlanPoint((hole.Left + hole.Right) / 2, (hole.Bottom + hole.Top) / 2);
                    var ends = new List<PlanPoint> { r.End, centre.Shift(0, -0.2 * (hole.Top - hole.Bottom)) };
                    ends.AddRange(OpeningEnds(hole, r.Head));
                    for (int x = 0; x <= 10; ++x)
                    for (int y = 0; y <= 8; ++y)
                    {
                        var bend = r.Head.Shift((1.2 + x * 0.1) * paper, y * 0.025 * paper);
                        var h = bend.Shift(0, m.Half + 0.15 * paper);
                        var far = h.Shift(0, m.Half);
                        var label = new PlanBox(h.X - text.Top, h.Y + text.Left, h.X - text.Bottom, h.Y + text.Right);
                        var shelf = PlanBox.Span(bend, far).Expand(0.046 * paper);
                        foreach (var end in ends)
                        {
                            if (end.X < bend.X + paper) continue;
                            var c = new Choice(new(end, bend, h), label, shelf, 0) { Vertical = true };
                            if (Free(c, far) && !Crosses(end, bend, current[row[1]].Label.Expand(0.12 * paper)))
                            {
                                turns.Add(c);
                                break;
                            }
                        }
                    }
                }
                if (row.Count > 2 && i == row[row.Count - 1] && r.End.Y > first.Route.Head.Y + 4 * paper)
                {
                    // On longer rows the leader from above can carry its
                    // number on a separate shelf above the other labels.
                    double top = current[row[1]].Label.Top + 0.13 * paper;
                    for (int y = 0; y <= 8; ++y)
                    for (int x = 0; x <= 10; ++x)
                    {
                        var head = new PlanPoint(first.Route.Head.X + x * 0.1 * paper, top + y * 0.05 * paper);
                        var bend = head.Shift(m.Half + 0.35 * paper, 0);
                        if (r.End.X <= bend.X || r.End.Y <= bend.Y) continue;
                        var c = Original(m with { Original = new(r.End, bend, head) });
                        var pad = c.Label.Expand(0.29 * paper);
                        if (solid.Any(b => b.Intersects(pad) && (CurtainBounds?.Invoke(b) ?? b).Intersects(pad)) ||
                            edges.Any(e => Crosses(e.From, e.To, pad)) || !Clear(c) ||
                            !Room(c.Route, head.Shift(-m.Half, 0), ink, gap) ||
                            fixedTags.Any(t => Touch(c, t, gap) || c.Label.Expand(0.31 * paper).Intersects(t.Label))) continue;
                        heights.Add(c);
                    }
                }
                for (int k = 1; k <= 56; ++k)
                foreach (int direction in new[] { -1, 1 })
                {
                    var h = r.Head.Shift(direction * k * 0.025 * paper, 0);
                    var bend = r.Bend;
                    if ((h.X - bend.X) * side < m.Half + 0.15 * paper)
                        bend = h.Shift(-side * (m.Half + 0.15 * paper), 0);
                    var trial = Original(m with { Original = new(r.End, bend, h) });
                    if (Free(trial, h.Shift(side * m.Half, 0))) trials.Add(trial);
                    if (row.Count > 2 && direction > 0 && side < 0 && r.End.X > r.Bend.X)
                    {
                        var b = r.Bend.Shift(direction * k * 0.025 * paper, 0);
                        if (b.X + 0.5 * paper < r.End.X)
                        {
                            var shifted = Original(m with { Original = new(r.End, b, h) });
                            if (Free(shifted, h.Shift(side * m.Half, 0))) trials.Add(shifted);
                        }
                    }
                }
            }

            // Prune runs that cannot fit all remaining labels to the right.
            // Test actual strokes as well as text for each partial solution.
            var count = row.Count;
            var result = new Choice[row.Count];
            var right = new double[row.Count];
            int budget;
            bool Fit(int index, double space)
            {
                foreach (var c in options[index])
                {
                    if (c.Label.Right > right[index]) continue;
                    if (--budget < 0) return false;
                    if (index > 0 && c.Label.Left - result[index - 1].Label.Right < space * paper) continue;
                    int j = 0;
                    while (j < index && !Touch(result[j], c, gap)) ++j;
                    if (j != index) continue;
                    result[index] = c;
                    if (index + 1 < count)
                    {
                        if (Fit(index + 1, space)) return true;
                        continue;
                    }
                    if (count == row.Count) return true;
                    foreach (var top in heights)
                    {
                        if (result.Take(count).Any(a => Touch(a, top, gap) || a.Label.Expand(0.54 * paper).Intersects(top.Label) ||
                            Crosses(top.Route.End, top.Route.Bend, a.Label.Expand(0.11 * paper)))) continue;
                        result[count] = top;
                        return true;
                    }
                }
                return false;
            }
            bool Place(double space)
            {
                for (int k = count - 1; k >= 0; --k)
                {
                    right[k] = k + 1 == count ? double.PositiveInfinity :
                        options[k + 1].Where(t => t.Label.Right <= right[k + 1]).Select(t => t.Label.Left)
                            .DefaultIfEmpty(double.NegativeInfinity).Max() - space * paper;
                }
                budget = 20000;
                if (!Fit(0, space)) return false;
                for (int k = 0; k < row.Count; ++k) current[row[k]] = result[k];
                return true;
            }
            foreach (double space in new[] { 1.0, 0.9, 0.8, 0.7, 0.6, 0.55, 0.5 })
            {
                if (Place(space)) return;
                if (heights.Count == 0) continue;
                --count;
                if (Place(space)) return;
                ++count;
            }
            if (turns.Count > 0)
            {
                options[0] = turns;
                if (!Place(0.75)) Place(0.5);
            }
        }
    }
}
