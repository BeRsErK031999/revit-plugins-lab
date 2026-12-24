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
    // Local paper coordinates: x runs along the dimension, y towards the
    // printed numbers. In a dense chain put the innermost shelves furthest
    // from the line, so the two fans of leaders stay in segment order.
    public static PlanPoint[]? Arrange(IReadOnlyList<PipeLabel> labels, double height, int side,
        Func<PlanBox, bool> clear, Func<PlanBox, bool> preferred)
    {
        if (labels.Count == 0) return [];
        double step = height + 0.65;
        var anchors = new PlanPoint[labels.Count];
        var placed = new bool[labels.Count];
        var boxes = new List<PlanBox>();
        var leaders = new PlanLayout(1);
        var missing = new List<int>();
        PlanBox Box(int i, PlanPoint p) => new PlanBox(p.X - labels[i].Width / 2, p.Y,
            p.X + labels[i].Width / 2, p.Y + height).Expand(0.28);
        bool Fits(PlanBox box) => !boxes.Any(box.Intersects) && clear(box);
        PlanPoint Start(int i) => new(labels[i].Center, 0);
        PlanPoint Elbow(int i, PlanPoint p) =>
            p.Shift(Math.Sign(labels[i].Center - p.X) * labels[i].Width / 2, 0);
        void Keep(int i, PlanPoint p)
        {
            anchors[i] = p;
            placed[i] = true;
            var box = Box(i, p);
            boxes.Add(box);
            leaders.Reserve(box);
            if (p.Y != 0) leaders.Leader(Start(i), Elbow(i, p));
        }

        for (int i = 0; i < labels.Count; i++)
        {
            var label = labels[i];
            double room = (label.Span - label.Width) / 2 - 0.14;
            PlanPoint? best = null;
            for (double d = 0; d <= room && d <= 12; d += 0.5)
            {
                foreach (double sign in new[] { -1, 1 })
                {
                    var p = new PlanPoint(label.Center + sign * d, 0);
                    var box = Box(i, p);
                    if (!Fits(box)) continue;
                    best ??= p;
                    if (!preferred(box)) continue;
                    best = p;
                    break;
                }
                if (best.HasValue && preferred(Box(i, best.Value))) break;
            }
            if (best.HasValue && preferred(Box(i, best.Value))) Keep(i, best.Value);
            else missing.Add(i);
        }

        double first = labels[0].Center - labels[0].Span / 2;
        double last = labels.Last().Center + labels.Last().Span / 2;
        // Keep consecutive short spans in order. Evaluate both sides together
        // before taking any space, including room above a long inline label.
        for (int j = 0; j < missing.Count;)
        {
            int from = missing[j++];
            while (j < missing.Count && missing[j] == missing[j - 1] + 1) j++;
            int to = missing[j - 1];
            if (from == to || labels.Count == 2 || labels.Skip(from).Take(to - from + 1).Any(l => l.Span > l.Width + 1)) continue;
            double low = labels[from].Center - labels[from].Span / 2;
            double high = labels[to].Center + labels[to].Span / 2;
            if (high - low > 36) continue;
            double best = double.PositiveInfinity;
            PlanPoint[]? fan = null;
            foreach (int direction in new[] { side, -side })
                for (int split = from; split <= to + 1; split++)
                    for (int offset = 0; offset <= 2; offset++)
                    {
                        double score = 2 * Math.Abs(2 * split - from - to - 1) + (direction == side ? 0 : 9) + offset;
                        if (score >= best) continue;
                        var trial = new PlanPoint[to - from + 1];
                        for (int i = from; i <= to; i++)
                        {
                            bool left = i < split;
                            int row = left ? i - from : to - i;
                            bool outside = left ? from == 0 : to == labels.Count - 1;
                            row += Math.Max(outside ? 0 : 1, offset);
                            double reach = labels[i].Width / 2 + 0.6;
                            double y = row * step + (direction < 0 && row > 0 ? 0.65 : 0);
                            var anchor = new PlanPoint(left ? low - reach : high + reach, direction * y);
                            var box = Box(i, anchor);
                            if (!Fits(box)) { score = double.PositiveInfinity; break; }
                            if (!preferred(box)) score += 4;
                            if (!leaders.Free(box) || y != 0 && !leaders.LeaderFits(Start(i), Elbow(i, anchor))) score += 7;
                            trial[i - from] = anchor;
                        }
                        if (score >= best) continue;
                        best = score;
                        fan = trial;
                    }
            if (fan == null || best > 4 * (to - from + 1)) continue;
            for (int i = from; i <= to; i++) Keep(i, fan[i - from]);
        }

        foreach (int i in missing.Where(i => !placed[i]).OrderBy(i => Math.Min(i, labels.Count - 1 - i)))
        {
            var label = labels[i];
            double reach = label.Width / 2 + 0.8;
            double best = double.PositiveInfinity;
            PlanPoint? target = null;
            void Try(double x, double y, double cost)
            {
                if (cost >= best) return;
                var p = new PlanPoint(x, y);
                var box = Box(i, p);
                if (!Fits(box)) return;
                if (!leaders.Free(box) || y != 0 && !leaders.LeaderFits(Start(i), Elbow(i, p))) cost += 12;
                if (!preferred(box)) cost += 4;
                if (cost >= best) return;
                target = p;
                best = cost;
            }
            if (label.Span >= label.Width + 0.3) Try(label.Center, 0, 1);
            for (double extra = 0; extra <= 3; extra += 0.5)
            {
                if (i == 0) Try(first - reach - extra, 0, extra * 0.3);
                if (i == labels.Count - 1) Try(last + reach + extra, 0, extra * 0.3);
            }
            for (int row = 1; row <= 8 && row < best; row++)
                foreach (int direction in new[] { side, -side })
                    for (int gap = 0; gap <= 16; gap++)
                    {
                        double cost = row + gap * 0.3 + (direction == side ? 0 : 3.5);
                        double offset = direction * row * step;
                        Try(label.Center - reach - gap, offset, cost);
                        Try(label.Center + reach + gap, offset, cost);
                    }
            if (!target.HasValue) return null;
            Keep(i, target.Value);
        }
        return anchors;
    }
}
