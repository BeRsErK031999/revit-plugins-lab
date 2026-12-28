namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    public sealed partial class OpeningMap
    {
        // The overall depth of a curtain wall can include space on both
        // sides of its panels. Narrow only that envelope, only for this pass.
        internal Func<PlanBox, PlanBox?>? CurtainBounds { get; set; }

        // A shelf placed through a grid gap can end up just above another
        // number. Try extending a neighbouring row on the same side of the
        // cuts. Keep the two existing attachments and check all three routes
        // together before giving up the original positions.
        private void SeparateStackedNumbers(IReadOnlyList<OpeningNote> marks, Choice[] current)
        {
            for (int i = 0; i < current.Length; i++)
            {
                var old = current[i];
                if (!old.ThroughGap || old.Vertical || !current.Any(c => !c.Vertical &&
                    c.Label.Top < old.Shelf.Bottom && c.Label.Expand(0.1 * paper).Intersects(old.Shelf))) continue;
                var side = Math.Sign(old.Route.Bend.X - old.Route.Head.X);
                var nearby = Enumerable.Range(0, current.Length).Where(j => !current[j].Vertical &&
                    current[j].Route.Head.Y > old.Label.Top && current[j].Route.Head.Y < old.Route.Head.Y + 15 * paper &&
                    Math.Sign(current[j].Route.Bend.X - current[j].Route.Head.X) == side &&
                    Math.Abs(current[j].Route.Head.X - old.Route.Head.X) < 8 * paper)
                    .OrderBy(j => side * current[j].Route.Head.X).ToList();
                for (int k = 1; k < nearby.Count; k++)
                    if (TryRow(i, nearby[k - 1], nearby[k], side)) break;
            }

            bool TryRow(int i, int j, int k, int side)
            {
                var first = current[j].Route;
                var second = current[k].Route;
                var step = second.Head.Y - first.Head.Y;
                if (step < 0.6 * paper || step > 2 * paper ||
                    side * (second.Head.X - first.Head.X) > 7 * paper) return false;
                var fixedTags = current.Where((_, n) => n != i && n != j && n != k).ToList();
                var holes = marks.Where((m, n) => n != i && !m.Hole.Intersects(marks[i].Hole))
                    .Select(m => m.Hole.Expand(0.21 * paper)).ToList();
                bool Fits(Choice c) => !AtCut(c) && Clear(c) &&
                    !blocks.Any(c.Label.Expand(0.12 * paper).Intersects) &&
                    !Crosses(c.Route.End, c.Route.Bend, c.Label.Expand(0.2 * paper)) &&
                    !fixedTags.Any(t => Touch(c, t, 0.22 * paper));
                var gap = 0.36 * paper;
                var left = Label(marks[i]).Right + marks[j].Half + gap;
                var right = Label(marks[j]).Right + marks[k].Half + gap;
                Choice Slide(int n, PlanPoint head)
                {
                    var route = current[n].Route;
                    double min = Math.Max(marks[n].Half + 0.16 * paper, Label(marks[n]).Right + 0.3 * paper);
                    double run = Math.Max(side * (route.Bend.X - head.X), min);
                    var bend = head.Shift(side * run, 0);
                    return Original(marks[n] with { Original = new(route.End, bend, head) });
                }
                for (int s = 0; s <= 80; s++)
                {
                    var head = first.Head.Shift(side * s * 0.05 * paper, 0);
                    var middle = Slide(j, head.Shift(0, 0.35 * paper));
                    var last = Slide(k, head.Shift(side * right, step));
                    if (Math.Abs(last.Route.Head.X - second.Head.X) > 4 * paper) continue;
                    if (!Fits(middle) || !Fits(last) || Touch(middle, last, 0.22 * paper)) continue;
                    var lead = head.Shift(-side * left, 0);
                    var hole = marks[i].Hole;
                    for (int t = 0; t < 10; t++)
                    {
                        var bend = first.Bend.Shift(-side * (0.4 + t * 0.1) * paper, 0);
                        if (side * (bend.X - lead.X) < marks[i].Half + 0.2 * paper) continue;
                        foreach (var end in OpeningEnds(hole, bend))
                        {
                            if (bend.Y - end.Y < 0.8 * paper || holes.Any(h => Crosses(end, bend, h))) continue;
                            var choice = Original(marks[i] with { Original = new(end, bend, lead) });
                            var far = lead.Shift(-side * marks[i].Half, 0);
                            if (!Fits(choice) || !Room(choice.Route, far, ink, 0.23 * paper) ||
                                Touch(choice, middle, 0.22 * paper) || Touch(choice, last, 0.22 * paper)) continue;
                            current[i] = choice;
                            current[j] = middle;
                            current[k] = last;
                            return true;
                        }
                    }
                }
                return false;
            }
        }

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
