using TrueBIM.App.Modules.PlanAnnotations;

namespace TrueBIM.App.Modules.Iszh;

internal static class PipeDimensionRules
{
    internal const double Tolerance = 0.5 / 304.8;

    public static bool NeedsEnd(double first, double second) => Math.Abs(second - first) > Tolerance;

    // Compare signed stations, including the grid. A shared segment on a
    // different row does not make the rest of the new chain redundant.
    public static bool Covered(IReadOnlyList<double> stations, IReadOnlyList<double> existing,
        double rowGap, double paper, bool sameElements)
    {
        bool near = Math.Abs(rowGap) <= paper;
        if (!near && (!sameElements || stations.Count != existing.Count)) return false;
        return stations.All(s => existing.Any(x => Math.Abs(s - x) <= Tolerance));
    }

    public static bool OnTop(IReadOnlyList<double> stations, IReadOnlyList<double> existing,
        double rowGap, double paper) =>
        Math.Abs(rowGap) <= paper &&
        Math.Min(stations.Last(), existing.Last()) - Math.Max(stations.First(), existing.First()) > Tolerance;
}

internal readonly record struct PipeLabel(double Center, double Span, double Width);

internal static class PipeLabelLayout
{
    // All coordinates here are millimetres on paper. X follows the dimension.
    // The line from a tick midpoint ends at the near edge of the text shelf.
    private readonly record struct Slot(PlanPoint Anchor, PlanBox Bounds, PlanPoint Start, PlanPoint Elbow, double Cost)
    {
        public bool Leader => Anchor.Y != 0;

        public bool Fits(PlanLayout layout) =>
            layout.Free(Bounds) && (!Leader || layout.LeaderFits(Start, Elbow));

        public void Reserve(PlanLayout layout)
        {
            layout.Reserve(Bounds);
            if (Leader) layout.Leader(Start, Elbow);
        }
    }

    public static PlanPoint[]? Arrange(IReadOnlyList<PipeLabel> labels, double height, int side,
        Func<PlanBox, bool> clear, Func<PlanBox, bool> preferred,
        Func<PlanPoint, PlanPoint, double>? obstruction = null,
        Func<PlanPoint, PlanPoint, bool>? route = null, Func<PlanBox, bool>? offWall = null,
        Func<PlanPoint, PlanPoint, bool>? clearRow = null, Func<PlanBox, bool>? offPipe = null,
        Func<PlanBox, bool>? offSymbol = null, Func<PlanBox, bool>? offFixture = null)
    {
        if (labels.Count == 0) return [];
        var regular = Solve(false);
        // Retry crowded rows, not every isolated label near a wall. A new fan
        // also consumes space needed by the next dimension in the same view.
        bool NeedsRoom(Slot[] slots)
        {
            if (clearRow != null && slots.Any(s => s.Leader && !clearRow(s.Start, s.Elbow))) return true;
            if (offWall == null) return false;
            int blocked = slots.Count(s => !offWall(s.Bounds));
            // A two-segment chain has just one inner tick. For longer chains
            // keep existing inline numbers in place if there is room for them.
            return blocked > 0 && (slots.Length == 2 || labels.All(l => l.Span < l.Width));
        }
        if (labels.Count > 1 && offWall != null && (regular == null || NeedsRoom(regular)))
        {
            // A compact row should not turn into a fan reaching across the room.
            double limit = regular == null ? double.MaxValue : Math.Max(5 * height, Reach(regular) + height);
            Slot[]? Retry(Func<PlanBox, bool>? guard)
            {
                var other = Solve(true, guard);
                return other != null && Reach(other) <= limit ? other : null;
            }
            regular = (offPipe == null ? null : Retry(offPipe)) ?? Retry(null) ?? regular;
        }
        if (offFixture != null && regular != null && (regular.Any(s => !offFixture(s.Bounds.Expand(-0.15))) ||
            labels.Count == 1 && offWall != null && !offWall(regular[0].Bounds)))
        {
            bool Free(PlanBox b) => offFixture(new PlanBox(b.Left + 0.26, b.Bottom + 0.68,
                b.Right - 0.26, b.Top - 0.14));
            regular = Solve(true, Free, true, regular) ?? Solve(true, Free, true) ??
                Solve(true, Free, true, regular, true) ?? Solve(true, Free, true, null, true) ?? regular;
        }
        return regular?.Select(s => s.Anchor).ToArray();

        static double Reach(Slot[] slots) => slots.Max(s => Math.Max(Math.Abs(s.Anchor.Y), Math.Abs(s.Start.X - s.Anchor.X)));

        Slot[]? Solve(bool compact, Func<PlanBox, bool>? extra = null, bool crowded = false, Slot[]? keep = null, bool relax = false) => Layout(labels, height, side,
            box => clear(box) && (extra == null || extra(box)), preferred,
            obstruction, route, offWall, relax ? null : clearRow, compact, offSymbol, crowded, keep);
    }

    private static Slot[]? Layout(IReadOnlyList<PipeLabel> labels, double height, int side,
        Func<PlanBox, bool> clear, Func<PlanBox, bool> preferred,
        Func<PlanPoint, PlanPoint, double>? obstruction, Func<PlanPoint, PlanPoint, bool>? route,
        Func<PlanBox, bool>? offWall, Func<PlanPoint, PlanPoint, bool>? clearRow, bool compact, Func<PlanBox, bool>? offSymbol, bool crowded, Slot[]? keep)
    {
        double step = height + (compact ? 0.28 : 0.65);
        double first = labels[0].Center - labels[0].Span / 2;
        double last = labels.Last().Center + labels.Last().Span / 2;
        var chosen = new Slot?[labels.Count];
        var fixedLayout = new PlanLayout(1);
        var cache = new Dictionary<(int, PlanPoint), Slot?>();
        Slot? Inspect(int i, PlanPoint p)
        {
            if (cache.TryGetValue((i, p), out var prior)) return prior;
            var l = labels[i];
            var box = new PlanBox(p.X - l.Width / 2, p.Y, p.X + l.Width / 2, p.Y + height);
            // On a second pass use the full text width without the optional margin.
            // Keep space below the number for Revit’s horizontal shelf.
            if (!compact) box = box.Expand(0.28);
            var elbow = p.Shift(Math.Sign(l.Center - p.X) * l.Width * 0.46, 0);
            var start = new PlanPoint(l.Center, 0);
            if ((compact && offWall != null && !offWall(crowded ? box.Expand(-0.25) : box)) || !clear(box) || !fixedLayout.Free(box) || p.Y != 0 &&
                (!fixedLayout.LeaderFits(start, elbow) || route != null && !route(start, elbow) ||
                    compact && clearRow != null && !clearRow(start, elbow)))
                return cache[(i, p)] = null;
            double cost = (compact || offWall == null || offWall(box)) && preferred(box) ? 0 : 5;
            // Prefer a short stack extending in the reading direction.
            if (crowded && p.Y != 0 && last - first <= 2 * height && p.X < first - height) cost += 14;
            if (crowded && clearRow == null && p.Y != 0 && p.X > l.Center) cost += 7;
            if (p.Y != 0 && obstruction != null) cost += obstruction(start, elbow);
            return cache[(i, p)] = new Slot(p, compact ? box with { Bottom = p.Y - 0.15 } : box, start, elbow, cost);
        }

        if (keep != null)
        {
            for (int i = 0; i < keep.Length; i++)
            {
                if (Inspect(i, keep[i].Anchor) is not { } valid) continue;
                chosen[i] = valid;
                valid.Reserve(fixedLayout);
            }
            cache.Clear();
        }
        // Keep long, legible segments inline. Revit can suppress the leader
        // when a displaced number still projects between its own ticks.
        for (int i = 0; i < labels.Count; i++)
        {
            if (chosen[i].HasValue) continue;
            var l = labels[i];
            double room = (l.Span - l.Width) / 2 - 0.14;
            Slot? best = null;
            for (double d = 0; d <= room && d <= 12 && best?.Cost != 0; d += 0.5)
            {
                foreach (double sign in new[] { -1, 1 })
                {
                    if (Inspect(i, new PlanPoint(l.Center + sign * d, 0)) is not { } slot) continue;
                    if (best == null || slot.Cost < best.Value.Cost) best = slot;
                    if (slot.Cost == 0) break;
                }
            }
            if (best is { Cost: 0 } inline)
            {
                chosen[i] = inline;
                inline.Reserve(fixedLayout);
            }
        }
        cache.Clear();

        // Try contiguous rows on each side before breaking up a dense run.
        // Each half can be shifted independently to clear existing annotations.
        for (int j = 0; !crowded && j < labels.Count;)
        {
            if (chosen[j].HasValue) { j++; continue; }
            int from = j;
            while (j < labels.Count && !chosen[j].HasValue) j++;
            int to = j - 1;
            if (to == from || to - from > 15 ||
                labels.Skip(from).Take(j - from).Any(l => l.Span > l.Width + 2.5)) continue;
            double low = labels[from].Center - labels[from].Span / 2;
            double high = labels[to].Center + labels[to].Span / 2;
            if (high - low > 36) continue;

            (Slot[] Parts, double Cost) Half(int count, bool left)
            {
                if (count == 0) return ([], 0);
                bool outside = left ? from == 0 : to == labels.Count - 1;
                double min = double.PositiveInfinity;
                Slot[] result = [];
                foreach (int dir in new[] { side, -side })
                for (int offset = outside ? 0 : 1; offset <= 3; offset++)
                for (int gap = 0; gap <= 15; gap++)
                {
                    double score = (dir == side ? 0 : 2) + 1.8 * offset + gap * 0.7;
                    if (score >= min) continue;
                    var trial = new Slot[count];
                    var layout = new PlanLayout(1);
                    for (int i = 0; i < count; i++)
                    {
                        int index = left ? from + i : to - i;
                        int row = i + offset;
                        double reach = labels[index].Width / 2 + 0.65 + gap;
                        double x = left ? low - reach : high + reach;
                        // On the text side the next diagonal must clear the top of
                        // the previous number before turning onto its shelf.
                        double rise = dir > 0 && count >= 4 ? step + 1.4 : step;
                        double y = dir * (row * rise + (dir < 0 && row != 0 ? 0.65 : 0));
                        if (Inspect(index, new PlanPoint(x, y)) is not { } slot || !slot.Fits(layout))
                        {
                            score = double.PositiveInfinity;
                            break;
                        }
                        trial[left ? i : count - i - 1] = slot;
                        score += slot.Cost + row * 0.32;
                        slot.Reserve(layout);
                    }
                    if (score >= min) continue;
                    min = score;
                    result = trial;
                }
                return (result, min);
            }
            double best = double.PositiveInfinity;
            Slot[]? pair = null;
            int n = to - from + 1;
            foreach (int split in Enumerable.Range(0, n + 1).OrderBy(k => Math.Abs(2 * k - n)))
            {
                double penalty = 0.7 * Math.Abs(2 * split - n);
                if (penalty >= best) continue;
                var left = Half(split, true);
                if (left.Cost + penalty >= best) continue;
                var right = Half(n - split, false);
                double score = penalty + left.Cost + right.Cost;
                if (score >= best) continue;
                best = score;
                pair = left.Parts.Concat(right.Parts).ToArray();
            }
            if (pair == null || (compact || n < 9) && (best >= 18 || best > 4 * n)) continue;
            for (int i = from; i <= to; i++)
            {
                chosen[i] = pair[i - from];
                pair[i - from].Reserve(fixedLayout);
            }
            cache.Clear();
        }

        // If a wall or a tag interrupts the rows, route the remaining leaders
        // together. Reconsider earlier choices rather than crossing a neighbour.
        var missing = Enumerable.Range(0, labels.Count).Where(i => !chosen[i].HasValue)
            .OrderBy(i => Math.Min(i, labels.Count - 1 - i)).ToArray();
        bool refine = compact;
        int rowLimit = crowded ? 24 : compact ? 19 : 13;
        var choices = new Dictionary<int, Slot[]>();
        Slot[] Candidates(int i)
        {
            if (choices.TryGetValue(i, out var saved)) return saved;
            var l = labels[i];
            double reach = l.Width / 2 + (crowded ? 0.1 : compact ? 0.35 : 0.5);
            var options = new List<Slot>();
            void Try(double x, double y, double cost)
            {
                if (Inspect(i, new PlanPoint(x, y)) is { } slot)
                    options.Add(slot with { Cost = slot.Cost + cost });
            }
            if (l.Span >= l.Width + 0.3)
            {
                double room = (l.Span - l.Width) / 2 - 0.14;
                for (double d = 0; d <= room && d <= 12; d += 0.5)
                {
                    Try(l.Center + d, 0, d * 0.1);
                    if (d > 0) Try(l.Center - d, 0, d * 0.1);
                }
            }
            for (double extra = 0; extra <= 4; extra += 0.5)
            {
                if (i == 0) Try(first - reach - extra, 0, extra * 0.3);
                if (i == labels.Count - 1) Try(last + reach + extra, 0, extra * 0.3);
            }
            for (int row = crowded ? 2 : 1; row <= (refine ? rowLimit : 12); row++)
            foreach (int dir in new[] { side, -side })
            for (double gap = 0; gap <= (crowded ? 18 : refine ? 12 : 17); gap += compact && gap < 4 ? 0.25 : refine ? 0.5 : 1)
            {
                double distance = refine ? (row + 1) * step / 4 : (row + 1) * step / 2;
                double cost = distance * 0.46 + gap * 0.63 + (dir == side ? 0 : 1.4);
                double y = dir * (distance + (dir < 0 && !compact ? 0.65 : 0));
                double dx = Math.Max(reach, crowded ? (l.Span - l.Width) / 2 + 0.45 : l.Span / 2 + 0.65) + gap;
                cost += Math.Max(0, l.Span - l.Width) * 0.21;
                Try(l.Center - dx, y, cost);
                Try(l.Center + dx, y, cost);
            }
            return choices[i] = options.OrderBy(s => s.Cost).ToArray();
        }

        // Keep the cost of the optional second pass bounded in crowded views.
        int budget = crowded ? 160 : compact ? 40 : 1000;
        bool strict = true;
        bool Place(int k)
        {
            if (k == missing.Length) return true;
            if (--budget < 0) return false;
            var layout = new PlanLayout(1);
            for (int i = 0; i < k; i++) chosen[missing[i]]!.Value.Reserve(layout);
            // Put the most constrained shelf first. A blocked interval in
            // any later row eliminates the branch immediately.
            int next = k;
            int fewest = int.MaxValue;
            for (int j = k; j < missing.Length; j++)
            {
                int count = 0;
                foreach (var slot in Candidates(missing[j]))
                    if ((!strict || slot.Cost < 50) && slot.Fits(layout) && ++count >= fewest) break;
                if (count == 0) return false;
                if (count < fewest) { fewest = count; next = j; }
            }
            (missing[k], missing[next]) = (missing[next], missing[k]);
            int index = missing[k];
            IEnumerable<Slot> slots = Candidates(index);
            // Prefer a column of shelves with a consistent pitch.
            if (compact && k > 0)
            {
                var anchors = missing.Take(k).Select(j => chosen[j]!.Value.Anchor).ToArray();
                slots = slots.Where(s => !strict || s.Cost < 50).OrderBy(s => s.Cost -
                    (anchors.Any(p => Math.Abs(s.Anchor.X - p.X) < 0.6 && Math.Abs(Math.Abs(s.Anchor.Y - p.Y) - step) < 0.2) ? 3 : 0));
            }
            foreach (var slot in slots)
            {
                if (budget <= 0 || strict && slot.Cost >= 50) break;
                if (!slot.Fits(layout)) continue;
                chosen[index] = slot;
                if (Place(k + 1)) return true;
            }
            (missing[k], missing[next]) = (missing[next], missing[k]);
            return false;
        }
        if (!Place(0))
        {
            if (compact)
            {
                strict = false;
                budget = crowded ? 380 : 40;
                if (!Place(0)) return null;
                return Finish();
            }
            // Try shorter leaders with intermediate shelves before allowing a path
            // through an existing annotation's bounding rectangle.
            refine = true;
            choices.Clear();
            budget = 600;
            if (!Place(0))
            {
                strict = false;
                budget = 1000;
                if (!Place(0))
                {
                    refine = false;
                    choices.Clear();
                    budget = 3500;
                    if (!Place(0)) return null;
                }
            }
        }
        return Finish();

        Slot[] Finish()
        {
            var slots = chosen.Select(s => s!.Value).ToArray();
            if (!compact || offSymbol == null) return slots;
            // Keep each shelf on its side of the tick. Small local moves are
            // enough to clear many symbols without disturbing the rest of the fan.
            foreach (int i in Enumerable.Range(0, slots.Length).OrderBy(i => Math.Abs(slots[i].Anchor.Y)))
            {
                var old = slots[i];
                if (!old.Leader || offSymbol(old.Bounds)) continue;
                fixedLayout = new PlanLayout(1);
                cache.Clear();
                for (int j = 0; j < slots.Length; j++)
                    if (i != j) slots[j].Reserve(fixedLayout);
                var label = labels[i];
                double minOffset = Math.Max(label.Width * 0.46, (label.Span - label.Width) / 2 + 0.15);
                foreach (var p in Nearby(old.Anchor))
                {
                    if (Math.Sign(p.X - old.Start.X) != Math.Sign(old.Anchor.X - old.Start.X) ||
                        Math.Sign(p.Y) != Math.Sign(old.Anchor.Y) ||
                        Math.Abs(p.X - old.Start.X) < minOffset ||
                        Inspect(i, p) is not { } moved || !offSymbol(moved.Bounds)) continue;
                    var check = new PlanLayout(1);
                    moved.Reserve(check);
                    if (slots.Where((_, j) => j != i).All(s => s.Fits(check)))
                    {
                        slots[i] = moved;
                        break;
                    }
                }
            }
            return slots;
        }

        IEnumerable<PlanPoint> Nearby(PlanPoint p)
        {
            for (double d = 0.25; d <= 1.5 * step; d += 0.25)
            {
                yield return p.Shift(d, 0);
                yield return p.Shift(-d, 0);
                yield return p.Shift(0, d);
                yield return p.Shift(0, -d);
            }
        }
    }
}
