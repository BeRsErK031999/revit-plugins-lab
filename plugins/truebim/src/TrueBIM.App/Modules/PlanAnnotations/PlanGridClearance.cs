namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    internal PlanGridClearance? GridClearance { get; set; }
    private readonly Dictionary<int, List<(PlanPoint A, PlanPoint B)>> linkedInk = [];
    private int InkBand(double x) => (int)Math.Floor(x / (20 * paper));
    internal void LinkedInk(PlanPoint a, PlanPoint b)
    {
        int last = InkBand(Math.Max(a.X, b.X));
        for (int i = InkBand(Math.Min(a.X, b.X)); i <= last; i++)
        {
            if (!linkedInk.TryGetValue(i, out var band)) linkedInk.Add(i, band = []);
            band.Add((a, b));
        }
    }
    internal bool OverInk(PlanBox box)
    {
        int last = InkBand(box.Right);
        for (int i = InkBand(box.Left); i <= last; i++)
            if (linkedInk.TryGetValue(i, out var band))
                foreach (var segment in band)
                    if (Crosses(segment.A, segment.B, box)) return true;
        return false;
    }

    internal static bool CutsText(PlanPoint from, PlanPoint to, PlanBox box) => Crosses(from, to, box);
}

// The end of the datum is the inner tangent of the head, not its centre.
// All geometric inputs use projected view coordinates. Margins are on paper.
public sealed class PlanGridClearance(double paper)
{
    private readonly List<(bool Vertical, double Station, double End, int Side, double Radius, bool Linked)> ends = [];
    private readonly List<PlanBox> strokes = [];
    private readonly List<PlanBox> facadeWitnesses = [];
    private readonly List<(PlanPoint Point, double Radius)> heads = [];
    private readonly Dictionary<bool, (double Low, double High, double Offset, double Step, bool Grids, bool Walls)> sides = [];

    public void Add(PlanPoint a, PlanPoint b, bool first, bool last, bool linked, double radius)
    {
        bool vertical = Math.Abs(a.X - b.X) < 1e-6;
        if (!vertical && Math.Abs(a.Y - b.Y) >= 1e-6) return;
        strokes.Add(PlanBox.Span(a, b).Expand(0.1 * paper));
        int direction = Math.Sign(vertical ? b.Y - a.Y : b.X - a.X);
        if (first) End(a, -direction);
        if (last) End(b, direction);

        void End(PlanPoint p, int sign)
        {
            ends.Add((vertical, vertical ? p.X : p.Y, vertical ? p.Y : p.X, sign, radius, linked));
            heads.Add((vertical ? p.Shift(0, sign * radius) : p.Shift(sign * radius, 0), radius));
        }
    }

    public void Prepare(bool horizontal, double low, double high, double offset, double step, bool grids, bool walls) =>
        sides[horizontal] = (low, high, offset, step, grids, walls);

    public bool Outside(bool horizontal, double axis) =>
        sides.TryGetValue(horizontal, out var s) && (axis < s.Low || axis > s.High);

    public bool HitsHead(PlanBox box) => heads.Any(h =>
    {
        var dx = Math.Max(0, Math.Max(box.Left - h.Point.X, h.Point.X - box.Right));
        var dy = Math.Max(0, Math.Max(box.Bottom - h.Point.Y, h.Point.Y - box.Top));
        return dx * dx + dy * dy < h.Radius * h.Radius;
    });

    public bool HitsGrid(PlanBox box) => strokes.Any(box.Intersects) || HitsHead(box);

    // Allocate space for the whole stack before drawing its innermost row.
    // Moving the overall dimension past a head would leave a witness through it.
    public double Preferred(bool horizontal, double axis, IReadOnlyList<double> stations, bool grid, bool overall)
    {
        if (!sides.TryGetValue(horizontal, out var s) || !Outside(horizontal, axis)) return axis;
        var sign = axis < s.Low ? -1 : 1;
        double edge = sign < 0 ? s.Low : s.High;
        var relevant = ends.Where(e => e.Vertical == horizontal && e.Side == sign &&
            e.Station >= stations[0] - 6 * paper && e.Station <= stations.Last() + 6 * paper &&
            (e.End - edge) * sign > 0).ToList();
        if (relevant.Count == 0)
        {
            // With symbols on the bottom only, align the two elevations.
            // This also keeps the top number below the elevation marker.
            if (sign > 0 && horizontal && !grid && s.Grids &&
                Math.Abs(axis - edge - s.Offset) < 1e-6 && s.Offset > 0)
                return edge + s.Low - Preferred(horizontal, s.Low - s.Offset, stations, false, false);
            return axis;
        }
        double distance = (axis - edge) * sign;
        var stop = relevant.Min(e => (e.End - edge) * sign);
        if (sign > 0)
            return edge + Math.Min(distance, Math.Max(6 * paper, stop - (horizontal ? 6.5 : 2.25) * paper));

        double span = s.Grids ? (s.Walls ? 2 : 1) * s.Step : 0;
        double reach = s.Offset + span;
        if (reach <= stop - 2.5 * paper) return axis;
        // A linked head can lie between the facade and the host grid chain.
        // Leave the facade on its inside and put both grid rows in the next gap.
        double host = relevant.Where(e => !e.Linked).Select(e => edge - e.End).DefaultIfEmpty(stop).Min();
        var far = relevant.Where(e => e.Linked && edge - e.End < stop + 2 * paper)
            .Select(e => edge - e.End + 2 * e.Radius).DefaultIfEmpty(host).Max();
        if (stop < 12 * paper && host - far >= 8 * paper && s.Grids)
        {
            if (!grid) return edge - Math.Max(5 * paper, stop - paper);
            var total = host - 1.6 * paper;
            return edge - (overall ? total : Math.Max(far + 1.6 * paper, total - s.Step));
        }

        var gap = 2.5 * paper;
        var step = s.Step;
        var offset = stop - gap - span;
        if (s.Grids && s.Walls && offset < 10 * paper)
        {
            step = Math.Min(step, Math.Max(5 * paper, (stop - 12.5 * paper) / 2));
            offset = stop - gap - 2 * step;
            if (offset < 10 * paper) offset = Math.Min(10 * paper, stop - 1.5 * paper - 2 * step);
        }
        offset = Math.Max(5 * paper, offset);
        return edge - offset - (grid && s.Walls ? step : 0) - (overall ? step : 0);
    }

    public bool ClearLine(DimensionLane lane, IReadOnlyList<double> stations)
    {
        if (HitsHead(lane.Lines[0].Expand(0.5 * paper))) return false;
        foreach (var station in stations)
            if (HitsHead(PlanBox.Around(lane.Point(station, lane.Axis), 2.7 * paper, 2.7 * paper))) return false;
        return true;
    }
    public void ReserveFacade(bool horizontal, double axis, IReadOnlyList<double> stations)
    {
        if (!sides.TryGetValue(horizontal, out var s) || !Outside(horizontal, axis)) return;
        double edge = axis < s.Low ? s.Low : s.High;
        int side = Math.Sign(axis - edge);
        // A wall return can sit behind the outermost layer of the facade.
        // Protect its witness as far as the perimeter strip used for ties.
        PlanPoint Point(double at, double cross) => horizontal ? new(at, cross) : new(cross, at);
        foreach (var station in stations)
            facadeWitnesses.Add(PlanBox.Span(Point(station, axis + side * paper),
                Point(station, edge - side * 6 * paper)).Expand(0.18 * paper));
    }

    public void ClearNumbers(PlanLayout layout, DimensionLane lane, IReadOnlyList<double> stations,
        bool horizontal, bool exterior, bool corridor = false)
    {
        double Along(PlanPoint p) => horizontal ? p.X : p.Y;
        double Across(PlanPoint p) => horizontal ? p.Y : p.X;
        for (int i = 0; i < lane.Labels.Count; i++)
        {
            var label = lane.Labels[i];
            double start = stations[i], end = stations[i + 1], middle = (start + end) / 2;
            var origin = lane.Point(middle, lane.Axis);
            var position = Along(label.Anchor);
            var across = Across(label.Anchor);
            bool leader = Math.Abs(across - lane.Axis) > 0.01 * paper;
            // Tight shelves can use the space reserved around the printed
            // glyphs when the full text bounds would hit a neighbouring row.
            PlanBox Ink(PlanBox b)
            {
                return horizontal
                    ? b with { Left = b.Left + 0.5 * paper, Right = b.Right - 0.5 * paper,
                        Bottom = b.Bottom + 0.65 * paper, Top = b.Top - 0.8 * paper }
                    : b with { Left = b.Left + 0.8 * paper, Right = b.Right - 0.65 * paper,
                        Bottom = b.Bottom + 0.5 * paper, Top = b.Top - 0.5 * paper };
            }
            // A corridor shares its leader positions with several adjoining
            // rows. Keep this arrangement unless a grid cuts a printed digit.
            if (corridor && !HitsGrid(Ink(label.Bounds))) continue;
            int oldLine = leader ? lane.Lines.IndexOf(PlanBox.Span(origin, label.Anchor).Expand(0.18 * paper)) : -1;
            bool Witness(double at) => stations.Any(s => Math.Abs(s - at) < label.Width / 2 + 0.35 * paper);
            bool Blocked(PlanBox box) => HitsGrid(box) || facadeWitnesses.Any(box.Intersects) ||
                exterior && layout.OverInk(box);
            bool CutsNeighbour(PlanPoint endPoint) => lane.Labels.Where((_, j) => i != j).Any(l =>
                PlanLayout.CutsText(origin, endPoint, l.Bounds.Expand(0.1 * paper)));
            if (!Blocked(label.Bounds.Expand(0.3 * paper)) &&
                !(leader && (exterior ? Witness(position) : CutsNeighbour(label.Anchor)))) continue;

            // Prefer a small inline displacement. At equal distances the
            // positive half of a bay avoids the rising slash on its left.
            bool Place(double at, double cross, bool tight = false, bool shelf = false)
            {
                bool newLeader = Math.Abs(cross - lane.Axis) > 0.01 * paper;
                var text = label with { Anchor = lane.Point(at, cross) };
                var ink = tight ? Ink(text.Bounds) : text.Bounds;
                var box = ink.Expand((tight ? 0.12 : 0.2) * paper);
                if (Blocked(ink.Expand((tight ? 0.15 : shelf ? 0.2 : 0.55) * paper)) ||
                    lane.Labels.Where((_, j) => i != j).Any(l => box.Intersects(l.Bounds))) return false;
                if (!newLeader)
                {
                    var half = label.Width / 2 + 0.2 * paper;
                    if (!(at >= start + half && at <= end - half ||
                        i == 0 && at <= start - half || i == lane.Labels.Count - 1 && at >= end + half)) return false;
                }
                else if (exterior && (Witness(at) || end - start >= label.Width && (at < start || at > end)) ||
                    lane.Lines.Count != 0 && box.Intersects(lane.Lines[0])) return false;
                if (!layout.Free(box) || lane.Lines.Where((_, j) => j > 0 && j != oldLine).Any(box.Intersects))
                    return false;
                if (newLeader)
                {
                    // Revit attaches an oblique leader to the near end of
                    // the shelf. Its diagonal does not reach the text centre.
                    var bend = shelf ? lane.Point(at + Math.Sign(middle - at) * (label.Width / 2 - 0.5 * paper),
                        cross) : text.Anchor;
                    if (!layout.LeaderFits(origin, bend) || CutsNeighbour(bend) ||
                        shelf && !layout.LeaderFits(bend, text.Anchor)) return false;
                }
                if (oldLine > 0) lane.Lines.RemoveAt(oldLine);
                if (newLeader) lane.AddLine(origin, text.Anchor);
                lane.Labels[i] = text;
                return true;
            }

            bool moved = false;
            // A short return beside an inline opening width can lose the
            // next opening's only lane if its shelf flips across the row.
            // Try a small outward step before moving it to the other side.
            if (!exterior && !corridor && leader && oldLine > 0 && lane.Labels.Count == 2 &&
                Math.Abs(Across(lane.Labels[1 - i].Anchor) - lane.Axis) < 0.01 * paper &&
                end - start < label.Width && Math.Abs(position - middle) > label.Width / 2 &&
                HitsGrid(label.Bounds.Expand(0.3 * paper)) && !HitsGrid(Ink(label.Bounds)) &&
                Place(position, across + Math.Sign(across - lane.Axis) * 0.25 * paper, shelf: true))
                continue;
            if (leader && end - start >= label.Width + 0.4 * paper &&
                Math.Abs(middle - position) < label.Width)
            {
                for (int k = 0; k <= 32 && !moved; k++)
                {
                    var delta = k * 0.25 * paper;
                    moved = Place(middle + delta, lane.Axis) || Place(middle - delta, lane.Axis);
                }
            }
            for (int k = 1; k <= 48 && !moved; k++)
            {
                var delta = k * 0.25 * paper;
                moved = Place(position + delta, across) || Place(position - delta, across);
            }
            if (!moved && leader && !exterior)
                for (int k = 1; k <= 24 && !moved; k++)
                {
                    var delta = k * 0.25 * paper;
                    moved = Place(position + delta, across, true) || Place(position - delta, across, true);
                }
            if (moved) continue;
            bool ShortShelf()
            {
                for (int k = 1; k <= 18; k++)
                {
                    var delta = k * 0.25 * paper;
                    if (Place(position, across + delta, true) || Place(position, across - delta, true)) return true;
                }
                return false;
            }
            if (!exterior && lane.Labels.Count == 1 && ShortShelf()) continue;
            foreach (var side in new[] { -1, 1 })
            {
                var cross = lane.Axis + side * (label.Height + paper);
                for (int k = 0; k <= 20 && !moved; k++)
                {
                    var delta = k * 0.5 * paper;
                    moved = Place(middle + delta, cross) || Place(middle - delta, cross);
                }
                if (moved) break;
            }
            if (moved || exterior) continue;
            // A grid parallel to an internal tie can cut every inline
            // position. Try short shelves only after full ones so the
            // adjacent wall thickness can share the same column.
            if (lane.Labels.Count > 1 && ShortShelf()) continue;
            // The wall face can leave a clear gap only at an oblique
            // angle. Keep the leader within one printed text width.
            for (int k = 1; k <= 16 && !moved; k++)
            foreach (var side in new[] { -1, 1 })
            {
                var cross = across + side * k * 0.5 * paper;
                for (int j = 1; j <= 14 && !moved; j++)
                {
                    var delta = j * 0.5 * paper;
                    moved = Place(position + delta, cross, true) || Place(position - delta, cross, true);
                }
                if (moved) break;
            }
        }
    }
}
