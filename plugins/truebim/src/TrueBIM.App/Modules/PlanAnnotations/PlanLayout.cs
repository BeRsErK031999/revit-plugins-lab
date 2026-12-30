namespace TrueBIM.App.Modules.PlanAnnotations;

// Plan coordinates use Revit feet. Only distances on paper scale with the view.
public readonly record struct PlanPoint(double X, double Y)
{
    public PlanPoint Shift(double x, double y) => new(X + x, Y + y);
}

public readonly record struct PlanBox(double Left, double Bottom, double Right, double Top)
{
    public bool Intersects(PlanBox other) =>
        Left < other.Right && other.Left < Right && Bottom < other.Top && other.Bottom < Top;

    public bool FitsAt(PlanPoint origin, Func<PlanPoint, bool> inside) =>
        inside(origin.Shift(Left, Bottom)) && inside(origin.Shift(Left, Top)) &&
        inside(origin.Shift(Right, Bottom)) && inside(origin.Shift(Right, Top));

    public PlanBox Expand(double gap) => new(Left - gap, Bottom - gap, Right + gap, Top + gap);
    public PlanBox Shift(double x, double y) => new(Left + x, Bottom + y, Right + x, Top + y);

    public static PlanBox Span(PlanPoint a, PlanPoint b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    public static PlanBox Around(PlanPoint center, double width, double height) =>
        new(center.X - width / 2, center.Y - height / 2, center.X + width / 2, center.Y + height / 2);
}

public sealed partial class PlanLayout(double paper)
{
    private readonly List<PlanBox> occupied = [];

    private readonly List<PlanBox> model = [];
    private readonly List<PlanBox> lines = [];
    private readonly List<PlanBox> dimensions = [];
    private readonly HashSet<PlanBox> mainLines = [];
    private readonly HashSet<PlanBox> corridors = [];
    private readonly HashSet<PlanBox> witnesses = [];
    private readonly List<(PlanPoint From, PlanPoint To)> boundaries = [];
    private readonly List<(PlanPoint From, PlanPoint To)> leaders = [];

    public void Reserve(PlanBox box) => occupied.Add(box);
    internal void Release(PlanBox box) => occupied.Remove(box);
    internal void ReleaseDimension(PlanBox line)
    {
        dimensions.Remove(line);
        lines.Remove(line);
    }
    internal void ReserveNumber(PlanBox box)
    {
        dimensionLabels.Add(box);
        Reserve(box);
    }
    internal void ReleaseNumber(PlanBox box)
    {
        occupied.Remove(box);
        dimensionLabels.Remove(box);
    }
    internal void ReleaseStroke(PlanBox line)
    {
        ReleaseDimension(line);
        mainLines.Remove(line);
        witnesses.Remove(line);
    }
    public static PlanBox ElevationFrame(double paper) => new(-6 * paper, 0, 6 * paper, 5 * paper);
    public void Obstacle(PlanBox box) => model.Add(box);

    // Let the first row see the continuation before its outer label
    // takes the space needed by the second dimension line.
    public bool WithClearance(PlanBox continuation, Func<bool> draw)
    {
        int index = model.Count;
        model.Add(continuation);
        try { return draw(); }
        finally { model.RemoveAt(index); }
    }
    public void Stroke(PlanBox box) => lines.Add(box);

    // Revit exposes the dimension extents but not the individual printed
    // witness ends. Keep recovered numbers out of the possible stroke at
    // each reference, without masking the clear area between references.
    public void ReserveWitness(bool horizontal, double station, PlanBox extents)
    {
        var line = horizontal
            ? new PlanBox(station, extents.Bottom, station, extents.Top)
            : new PlanBox(extents.Left, station, extents.Right, station);
        Stroke(line.Expand(0.18 * paper));
    }
    public void Dimension(PlanBox line, bool mainLine = false, bool witness = false, bool corridor = false)
    {
        dimensions.Add(line);
        if (mainLine) mainLines.Add(line);
        if (mainLine && corridor) corridors.Add(line);
        if (witness) witnesses.Add(line);
        Stroke(line);
    }

    private readonly List<PlanPoint> ticks = [];
    internal void RememberTick(PlanPoint point) => ticks.Add(point);

    // Revit extends the dimension line beyond the end references.
    // Prefer a free end even if another valid axis is closer to the wall.
    internal bool CrowdedEnd(PlanPoint point)
    {
        if (ticks.Any(t => Math.Abs(t.X - point.X) < 1.8 * paper &&
                           Math.Abs(t.Y - point.Y) < 1.8 * paper)) return true;
        var end = PlanBox.Around(point, 2.1 * paper, 2.1 * paper);
        return dimensions.Any(end.Intersects) || leaders.Any(l => Crosses(l.From, l.To, end));
    }

    // A snapshot initially treats every existing stroke as an obstruction.
    // Reopen only individual spans, so each intermediate tick keeps its gap.
    internal void IdentifySpan(PlanBox line)
    {
        if (dimensions.Contains(line)) mainLines.Add(line);
    }

    // An inline label beyond a tick extends the printed line up to
    // the label. This extension must not be crossed like a measured span.
    internal void ReserveExtension(PlanPoint origin, PlanPoint text, bool horizontal, double length)
    {
        var offset = horizontal ? text.Y - origin.Y : text.X - origin.X;
        var along = horizontal ? text.X - origin.X : text.Y - origin.Y;
        if (Math.Abs(offset) > 0.01 * paper || Math.Abs(along) <= length / 2) return;
        var end = Math.Sign(along) * length / 2;
        var tick = horizontal ? origin.Shift(end, 0) : origin.Shift(0, end);
        Dimension(PlanBox.Span(tick, text).Expand(0.18 * paper));
    }

    internal void ClipNumber(PlanBox reserved, PlanBox extents, bool horizontal)
    {
        var index = occupied.IndexOf(reserved);
        if (index < 0) return;
        var edge = extents.Expand(0.05 * paper);
        var clipped = horizontal
            ? reserved with { Left = Math.Max(edge.Left, reserved.Left), Right = Math.Min(edge.Right, reserved.Right) }
            : reserved with { Bottom = Math.Max(edge.Bottom, reserved.Bottom), Top = Math.Min(edge.Top, reserved.Top) };
        if (clipped.Left < clipped.Right && clipped.Bottom < clipped.Top)
            occupied[index] = clipped;
    }

    public bool CanDraw(PlanBox line, bool through = false, bool mainLine = false) => Clear(line) &&
        !dimensions.Any(d => line.Intersects(d) && !((through && mainLines.Contains(d) ||
            mainLine && corridors.Contains(d)) && CrossesMiddle(line, d)))
        && !leaders.Any(l => Crosses(l.From, l.To, line));

    // Two dimensions to the same face may use the same extension line.
    // The short row can end on this line, never run through it. Do not
    // treat a neighbouring tick, main line or text leader as an extension.
    internal bool CanTie(PlanBox line, PlanBox first, PlanBox last) => Clear(line) &&
        !dimensions.Any(d => line.Intersects(d) && !(witnesses.Contains(d) &&
            (Shared(first, d) || Shared(last, d)))) &&
        !leaders.Any(l => Crosses(l.From, l.To, line));

    private bool Shared(PlanBox a, PlanBox b)
    {
        if (!a.Intersects(b)) return false;
        bool horizontal = a.Right - a.Left > a.Top - a.Bottom;
        if (horizontal != (b.Right - b.Left > b.Top - b.Bottom)) return false;
        return Math.Abs(horizontal ? a.Bottom - b.Bottom : a.Left - b.Left) < 1e-6 * paper;
    }

    // Two perpendicular through dimensions can cross in open space, as
    // long as neither the labels, leaders, tick ends nor witnesses touch.
    private bool CrossesMiddle(PlanBox a, PlanBox b)
    {
        if (a.Right - a.Left < a.Top - a.Bottom) (a, b) = (b, a);
        var gap = 1.25 * paper;
        return b.Left > a.Left + gap && b.Right < a.Right - gap &&
               a.Bottom > b.Bottom + gap && a.Top < b.Top - gap;
    }

    private readonly List<PlanBox> grids = [];
    private readonly List<PlanBox> openings = [];
    private readonly List<(PlanPoint Point, bool Horizontal)> doorPiers = [];
    public void DoorPier(PlanPoint point, bool horizontal) => doorPiers.Add((point, horizontal));
    public void Opening(PlanBox bounds) => openings.Add(bounds);
    public bool BlocksOpening(PlanBox text) => openings.Any(text.Expand(1.5 * paper).Intersects);
    public int OpenSide(PlanPoint point, bool horizontal)
    {
        var area = PlanBox.Around(point, 36 * paper, 36 * paper);
        var sides = openings.Where(area.Intersects).Select(o => horizontal
            ? Math.Sign((o.Bottom + o.Top) / 2 - point.Y)
            : Math.Sign((o.Left + o.Right) / 2 - point.X)).Distinct().ToList();
        return sides.Count == 1 ? -sides[0] : 0;
    }
    private readonly List<PlanBox> tagGrids = [];
    private readonly List<PlanBox> linkedGrids = [];
    public void Grid(PlanBox line)
    {
        grids.Add(line);
        tagGrids.Add(line);
    }

    public void GridContinuation(PlanBox line)
    {
        bool vertical = line.Top - line.Bottom > line.Right - line.Left;
        if (grids.Any(g => g.Intersects(line) && (g.Top - g.Bottom > g.Right - g.Left) == vertical &&
            Math.Abs(vertical ? g.Left - line.Left : g.Bottom - line.Bottom) < 1e-6))
        {
            tagGrids.Add(line);
            linkedGrids.Add(line);
        }
    }
    public bool OverGrid(PlanBox box) => grids.Any(box.Intersects);

    public static bool JointReturn(double grid, double start, double end, double edge, double next, double depth)
    {
        const double tolerance = 0.5 / 304.8;
        return start < grid - tolerance && grid < edge - tolerance && Math.Abs(end - edge) <= tolerance &&
            edge - start < depth && next - edge > tolerance && next - edge < depth;
    }

    public static bool JointCap(double seam, double tip, double start, double end, double axis,
        double width, double depth) =>
        Math.Abs(end - seam) <= width / 2 && Math.Abs(axis - tip) <= width &&
        end - start > width && seam - start < depth;

    // At a section joint a coincident linked grid can end in a bubble
    // beyond the host datum. Leave room for the number and the slash
    // below the head. Search in half-millimetre steps towards the facade.
    public double JointAxis(double axis, double boundary, double left, double right)
    {
        if (axis <= boundary) return axis;
        var ends = linkedGrids.Where(g => g.Top - g.Bottom > g.Right - g.Left &&
            g.Right >= left && g.Left <= right && g.Bottom < boundary)
            .Select(g => g.Top - 0.08 * paper).ToList();
        for (var y = axis; y >= boundary + 6 * paper; y -= 0.5 * paper)
            if (!ends.Any(end => y > end - 6.5 * paper && y < end + 8 * paper)) return y;
        return axis;
    }
    public bool NearCorridor(PlanPoint point) =>
        corridors.Any(PlanBox.Around(point, 36 * paper, 36 * paper).Intersects);
    public bool Clear(PlanBox box) => !occupied.Any(box.Intersects);
    public void Boundary(PlanPoint start, PlanPoint end) => boundaries.Add((start, end));

    public bool Free(PlanBox box)
    {
        if (!Clear(box) || lines.Any(box.Intersects) || model.Any(box.Intersects)) return false;
        // A floor may cover the whole building. Only its perimeter and openings obstruct text.
        foreach (var edge in boundaries)
        {
            if (Crosses(edge.From, edge.To, box)) return false;
        }
        return true;
    }

    private static bool Crosses(PlanPoint start, PlanPoint end, PlanBox box)
    {
        if (Math.Max(start.X, end.X) < box.Left || Math.Min(start.X, end.X) > box.Right ||
            Math.Max(start.Y, end.Y) < box.Bottom || Math.Min(start.Y, end.Y) > box.Top) return false;
        double from = 0, to = 1;
        return Clip(start.X, end.X - start.X, box.Left, box.Right, ref from, ref to) &&
            Clip(start.Y, end.Y - start.Y, box.Bottom, box.Top, ref from, ref to);
    }

    // Check an oblique leader against the actual segment, not the entire rectangle
    // between head and host. A leader may cross a wall, but never another label.
    public bool LeaderFits(PlanPoint start, PlanPoint end) => LeaderFits(start, end, null, null);

    private bool LeaderFits(PlanPoint start, PlanPoint end, PlanBox? ownLabel,
        (PlanPoint From, PlanPoint To)? replaced)
    {
        foreach (var line in dimensions)
            if (Crosses(start, end, line)) return false;
        foreach (var leader in leaders)
        {
            if (leader == replaced) continue;
            if (Side(start, end, leader.From) * Side(start, end, leader.To) < -1e-10 &&
                Side(leader.From, leader.To, start) * Side(leader.From, leader.To, end) < -1e-10) return false;
        }
        foreach (var box in occupied)
            if (box != ownLabel && Crosses(start, end, box)) return false;
        return true;
    }

    // A leader with a horizontal shelf can pass through a narrow gap even
    // when the default elbow is blocked by a dimension witness line.
    public PlanPoint? ShelfBend(PlanPoint start, PlanPoint head, PlanBox label)
    {
        var direction = start.X < head.X ? -1 : 1;
        double edge = direction < 0 ? label.Left : label.Right;
        foreach (var gap in new[] { 1.0, 0.5, 2.0, 3.5, 5.0, 7.5 })
        {
            var bend = new PlanPoint(edge + direction * gap * paper, head.Y);
            if (!LeaderFits(start, bend) || !LeaderFits(bend, head)) continue;
            if (Crosses(start, bend, label)) continue;
            return bend;
        }
        return null;
    }

    public static IEnumerable<PlanPoint> OpeningEnds(PlanBox hole, PlanPoint head)
    {
        var centre = new PlanPoint((hole.Left + hole.Right) / 2, (hole.Bottom + hole.Top) / 2);
        yield return centre;
        var x = (head.X < centre.X ? -0.38 : 0.38) * (hole.Right - hole.Left);
        var y = (head.Y < centre.Y ? -0.38 : 0.38) * (hole.Top - hole.Bottom);
        yield return centre.Shift(x, y);
        yield return centre.Shift(x, 0);
        yield return centre.Shift(0, y);
        yield return centre.Shift(-x, y);
        yield return centre.Shift(x, -y);
        yield return centre.Shift(-x, 0);
        yield return centre.Shift(0, -y);
        yield return centre.Shift(-x, -y);
    }

    // A long leader across a grid can occupy the only section available
    // to the next partition. Try the printed height of a one-line tag
    // before sending it past the grid, retaining its full shelf width.
    public (PlanPoint Head, PlanPoint End)? OpeningRoute(PlanBox hole, ref PlanBox label, PlanBox compact)
    {
        var route = OpeningShelf(hole, label, fine: true);
        if (label == compact) return route;
        bool AcrossGrid(PlanPoint from, PlanPoint to) => grids.Any(g =>
            g.Top - g.Bottom > g.Right - g.Left && Crosses(from, to, g));
        if (route is { } current && (!NearCorridor(current.End) ||
            Math.Abs(current.Head.X - current.End.X) < 20 * paper ||
            !AcrossGrid(current.End, current.Head))) return route;
        if (OpeningShelf(hole, compact, fine: true) is not { } shorter) return route;
        if (route is { } original && (AcrossGrid(shorter.End, shorter.Head) ||
            Math.Abs(shorter.Head.X - shorter.End.X) > Math.Abs(original.Head.X - original.End.X) / 2))
            return route;
        label = compact;
        return shorter;
    }

    public (PlanPoint Head, PlanPoint End)? OpeningShelf(PlanBox hole, PlanBox relative, bool fine = false)
    {
        var centre = new PlanPoint((hole.Left + hole.Right) / 2, (hole.Bottom + hole.Top) / 2);
        var ends = new Dictionary<PlanPoint, PlanPoint>();
        bool Fits(PlanPoint point)
        {
            var box = relative.Shift(point.X, point.Y);
            PlanPoint? fallback = null;
            foreach (var end in OpeningEnds(hole, point))
            {
                if (ShelfBend(end, point, box) is not { } elbow) continue;
                // Reaching back over the hole can cut off the neighbouring
                // shelf. Try the other attachment points on the same host
                // before accepting a return leader in a corridor.
                if (corridors.Count > 0 && (point.X - end.X) * (elbow.X - end.X) < 0)
                {
                    fallback ??= end;
                    continue;
                }
                ends[point] = end;
                return true;
            }
            if (fallback == null) return false;
            ends[point] = fallback.Value;
            return true;
        }
        var head = FindNear(centre, relative, false, Fits, 28, null, false);
        if (head == null && fine) head = FindNear(centre, relative, false, Fits, 30, null, false, true);
        // The digits on a compact opening tag start above its shelf.
        // At a door pier the only free slot can straddle a horizontal
        // grid. Recheck both the label and the leader on either side.
        if (fine && head is { } shelf && doorPiers.Count > 0 &&
            Math.Abs(relative.Bottom / paper + 0.25) < 0.01 &&
            Math.Abs(relative.Top / paper - 3.6) < 0.01)
        {
            var ink = new PlanBox(relative.Left, 0.4 * paper, relative.Right, 3 * paper);
            var printed = relative with { Top = ink.Top + 0.2 * paper };
            foreach (var grid in grids)
            {
                if (grid.Top - grid.Bottom >= grid.Right - grid.Left ||
                    !grid.Intersects(ink.Shift(shelf.X, shelf.Y))) continue;
                var axis = (grid.Top + grid.Bottom) / 2;
                foreach (var y in new[] { axis - 0.3 * paper, axis - 3.3 * paper })
                {
                    var p = new PlanPoint(shelf.X, y);
                    if (ThroughDigits(p) || grids.Any(g => g.Top - g.Bottom < g.Right - g.Left &&
                        g.Intersects(ink.Shift(p.X, p.Y))) ||
                        !Free(printed.Shift(p.X, p.Y).Expand(0.2 * paper)) || !Fits(p)) continue;
                    return (p, ends[p]);
                }
            }
        }
        // A shelf can straddle a vertical grid even when the digits need
        // only a fraction of a millimetre of sideways clearance. Keep the
        // initial route as a fallback and recheck the full label and elbow.
        if (fine && head is { } placed && ThroughDigits(placed))
        {
            double[] offsets = [0, -0.25, 0.25];
            for (int step = 1; step <= 20; step++)
            {
                for (int side = -1; side <= 1; side += 2)
                foreach (var dy in offsets)
                {
                    var p = placed.Shift(side * step * 0.1 * paper, dy * paper);
                    if (ThroughDigits(p) || !Free(relative.Shift(p.X, p.Y).Expand(0.2 * paper)) || !Fits(p)) continue;
                    return (p, ends[p]);
                }
            }
        }
        return head.HasValue ? (head.Value, ends[head.Value]) : null;

        bool ThroughDigits(PlanPoint p)
        {
            var digits = new PlanBox(p.X - 1.2 * paper, p.Y + 0.4 * paper, p.X + 1.2 * paper, p.Y + 3 * paper);
            return grids.Any(g => g.Top - g.Bottom > g.Right - g.Left && g.Intersects(digits));
        }
    }

    // These one-line tags print above the shelf. The reference geometry is
    // taller than the text, but a wide digit can reach past the centre band.
    public (PlanPoint Head, PlanPoint End) ClearOpeningGrid(PlanBox hole, PlanPoint head,
        PlanPoint end, string digits, ref PlanBox label)
    {
        if (digits.Length is < 1 or > 3 || !digits.All(char.IsDigit)) return (head, end);
        double half = (digits.Length == 1 ? 0.75 : digits.Length == 2 ? 1.54 : 2.3) * paper;
        var ink = new PlanBox(-half, 0.4 * paper, half, 3.15 * paper);
        var bounds = ink.Shift(head.X, head.Y);
        var printed = new PlanBox(label.Left, -0.2 * paper, label.Right, 3.25 * paper);
        bool ClearAt(PlanPoint p) => !tagGrids.Any(ink.Shift(p.X, p.Y).Intersects);
        foreach (var grid in tagGrids)
        {
            if (!grid.Intersects(bounds)) continue;
            bool vertical = grid.Top - grid.Bottom > grid.Right - grid.Left;
            var axis = vertical ? (grid.Left + grid.Right) / 2 : (grid.Bottom + grid.Top) / 2;
            if (vertical)
            {
                double offset = head.X < axis ? -1 : 1;
                double x = axis + offset * (half + 0.15 * paper);
                double dx = x - head.X;
                if (dx - half >= label.Left && dx + half <= label.Right &&
                    (x - end.X) * (head.X - end.X) > 0 && ClearAt(new(x, head.Y)))
                {
                    label = label.Shift(-dx, 0);
                    return (new(x, head.Y), end);
                }
            }

            var candidates = vertical
                ? new[] { new PlanPoint(axis - half - 0.15 * paper, head.Y), new PlanPoint(axis + half + 0.15 * paper, head.Y) }
                : new[] { new PlanPoint(head.X, axis - 0.25 * paper), new PlanPoint(head.X, axis - 3.4 * paper) };
            foreach (var point in candidates.OrderBy(p => Math.Abs(p.X - head.X) + Math.Abs(p.Y - head.Y)))
            {
                var box = printed.Shift(point.X, point.Y);
                // A vertical adjustment must not open a new slot under
                // the shelf. Two openings can be stacked at the same XY.
                // Keep the part of the original reservation still in use
                // by the layout and check the new edge and elbow together.
                if (!vertical)
                    box = box with
                    {
                        Bottom = Math.Min(box.Bottom, head.Y + label.Bottom),
                        Top = Math.Max(box.Top, head.Y + label.Top)
                    };
                if (!ClearAt(point) || !Free(box.Expand(0.1 * paper))) continue;
                foreach (var start in OpeningEnds(hole, point))
                {
                    if (ShelfBend(start, point, box) == null) continue;
                    label = box.Shift(-point.X, -point.Y);
                    return (point, start);
                }
            }
        }
        if (digits.Length == 3)
        {
            double dx = ThreeDigitOffset(head, end, digits);
            label = label.Shift(-dx, 0);
            head = head.Shift(dx, 0);
        }
        return (head, end);
    }

    // Through dimensions can reach past the end of a support. Their
    // individual extensions are only known after the row has been placed.
    // Keep them out of the search for dimension lanes and opening routes.
    private readonly List<PlanBox> extensions = [];
    public void Extension(PlanPoint from, PlanPoint to) => extensions.Add(PlanBox.Span(from, to));

    internal static double ShelfLabelHalf(string n, double paper) =>
        (n.Sum(DigitWidth) + 0.45 * (n.Length - 1) + 0.065) * paper / 2;

    internal static PlanBox ShelfText(string number, double paper)
    {
        double half = ShelfLabelHalf(number, paper);
        return new(-half, 0.475 * paper, half, 3.09 * paper);
    }

    private static double DigitWidth(char c) => c switch { '1' => 0.68, '4' => 1.36, _ => 1.14 };

    public (PlanPoint Head, PlanPoint Bend) ClearOpeningLines(PlanPoint start, PlanPoint bend, PlanPoint head,
        PlanBox slot, string digits)
    {
        if (digits.Length is < 1 or > 3 || !digits.All(char.IsDigit)) return (head, bend);
        var half = (digits.Sum(DigitWidth) + 0.45 * (digits.Length - 1)) * paper / 2;
        var ink = new PlanBox(-half, 0.5 * paper, half, 3.1 * paper).Expand(0.1 * paper);
        var bounds = ink.Shift(head.X, head.Y);
        var gap = 0.25 * paper;
        foreach (var line in extensions)
        {
            if (!line.Intersects(bounds)) continue;
            var vertical = line.Right - line.Left < line.Top - line.Bottom;
            var candidates = vertical
                ? new[] { new PlanPoint(line.Left + (head.X < line.Left ? ink.Left - gap : ink.Right + gap), head.Y) }
                : new[] { new PlanPoint(head.X, line.Bottom - ink.Bottom + gap),
                    new PlanPoint(head.X, line.Bottom - ink.Top - gap) };
            foreach (var point in candidates.OrderBy(p => Math.Abs(p.Y - head.Y)))
            {
                var moved = ink.Shift(point.X, point.Y);
                if (moved.Left < slot.Left || moved.Right > slot.Right || moved.Top > slot.Top ||
                    tagGrids.Any(moved.Intersects) || extensions.Any(moved.Intersects) ||
                    dimensions.Any(moved.Intersects)) continue;
                // A nearby dimension label may prevent raising the shelf.
                // Check the extra strip before dropping it below the witness.
                var bottom = point.Y - gap;
                if (bottom < slot.Bottom && !Free(slot with { Bottom = bottom, Top = slot.Bottom })) continue;
                var box = slot with { Bottom = Math.Min(slot.Bottom, bottom) };
                var side = Math.Sign(bend.X - head.X);
                for (int step = 0; step <= 3; step++)
                {
                    var elbow = new PlanPoint(bend.X + step * side * 0.5 * paper, point.Y);
                    if ((elbow.X - point.X) * side <= 0 || Crosses(start, elbow, box) ||
                        !LeaderFits(start, elbow, slot, (bend, head)) ||
                        !LeaderFits(elbow, point, slot, (start, bend))) continue;
                    return (point, elbow);
                }
            }
        }
        return (head, bend);
    }

    // In a narrow slot align the existing grid with the space between
    // digits. Widths and spacing are in printed mm for the standard shelf.
    public double ThreeDigitOffset(PlanPoint head, PlanPoint end, string digits)
    {
        if (digits.Length != 3) return 0;
        double pitch = (DigitWidth(digits[1]) + 0.45) / 2;
        double centre = (DigitWidth(digits[0]) - DigitWidth(digits[2])) / 2;
        foreach (var grid in tagGrids)
        {
            if (grid.Top - grid.Bottom <= grid.Right - grid.Left ||
                grid.Bottom >= head.Y + 3 * paper || grid.Top <= head.Y + 0.4 * paper) continue;
            var distance = head.X - (grid.Left + grid.Right) / 2;
            double dx = (Math.Sign(distance) * pitch - centre) * paper - distance;
            if (distance != 0 && Math.Abs(dx) <= 0.4 * paper &&
                (head.X - end.X) * (head.X + dx - end.X) > 0) return dx;
        }
        return 0;
    }

    // A neighbouring shelf can use up the only route out of a busy shaft.
    // Try the blocked openings first on the next pass. Simulate only the
    // layout, without changing any elements or leaving occupied space behind.
    public int[] OpeningOrder(IReadOnlyList<(PlanBox Hole, PlanBox Label)> items,
        IReadOnlyList<PlanBox>? compact = null)
    {
        var all = Enumerable.Range(0, items.Count).ToArray();
        if (doorPiers.Count == 0) return ShelfOrder(items, all);
        // A shelf aligned with the door pier has only one exit. Solve
        // the group within leader reach first, so a congested shaft in
        // another room does not decide which of its neighbours goes first.
        var priority = new List<int>();
        foreach (var (point, horizontal) in doorPiers)
        {
            double Offset(int i, bool along)
            {
                var b = items[i].Hole;
                return Math.Abs(along == horizontal ? (b.Left + b.Right) / 2 - point.X :
                    (b.Bottom + b.Top) / 2 - point.Y);
            }
            var group = all.Where(i => !priority.Contains(i) && Offset(i, true) <= 28 * paper &&
                Offset(i, false) <= 25 * paper).ToArray();
            if (group.Length == 0) continue;
            var order = ShelfOrder(items, group).OrderByDescending(i => Offset(i, false) <= paper).ToArray();
            // Openings on one screen may be enumerated in opposite orders
            // on otherwise identical levels. Check the actual shelf sizes
            // before swapping neighbours, and retain only an improvement.
            if (compact != null && group.Length > 1)
            {
                int missed = Blocked(items, order, compact).Count;
                for (int i = 1; i < order.Length && missed > 0; i++)
                {
                    if (Math.Abs(Offset(order[i], false) - Offset(order[i - 1], false)) > 0.1 * paper) continue;
                    var trial = (int[])order.Clone();
                    (trial[i - 1], trial[i]) = (trial[i], trial[i - 1]);
                    int count = Blocked(items, trial, compact).Count;
                    if (count >= missed) continue;
                    order = trial;
                    missed = count;
                }
            }
            priority.AddRange(order);
        }
        return priority.Concat(ShelfOrder(items, all).Except(priority)).ToArray();
    }

    private int[] ShelfOrder(IReadOnlyList<(PlanBox Hole, PlanBox Label)> items, int[] order)
    {
        var best = order;
        int missed = order.Length;
        for (int pass = 0; pass < 4; pass++)
        {
            var blocked = Blocked(items, order, null);
            if (blocked.Count < missed) { best = order; missed = blocked.Count; }
            if (missed == 0) break;
            order = order.OrderByDescending(blocked.Contains).ToArray();
        }
        return best;
    }

    private HashSet<int> Blocked(IReadOnlyList<(PlanBox Hole, PlanBox Label)> items, int[] order,
        IReadOnlyList<PlanBox>? compact)
    {
        int boxesBefore = occupied.Count, linesBefore = lines.Count, leadersBefore = leaders.Count;
        var blocked = new HashSet<int>();
        try
        {
            foreach (int i in order)
            {
                var (hole, label) = items[i];
                var path = compact == null ? OpeningShelf(hole, label) : OpeningRoute(hole, ref label, compact[i]);
                if (path is not { } route) { blocked.Add(i); continue; }
                var box = label.Shift(route.Head.X, route.Head.Y);
                var bend = ShelfBend(route.End, route.Head, box)!.Value;
                Reserve(box);
                Leader(route.End, bend);
                Leader(bend, route.Head);
            }
            return blocked;
        }
        finally
        {
            occupied.RemoveRange(boxesBefore, occupied.Count - boxesBefore);
            lines.RemoveRange(linesBefore, lines.Count - linesBefore);
            leaders.RemoveRange(leadersBefore, leaders.Count - leadersBefore);
        }
    }

    public PlanPoint? FindShelf(PlanPoint centre, PlanBox relative, PlanPoint start)
    {
        // Search the next millimetre before moving a shelf to another room.
        bool Fits(PlanPoint p) => ShelfBend(start, p, relative.Shift(p.X, p.Y)).HasValue;
        var close = FindNear(centre, relative, false, Fits, 14, null, false);
        if (close.HasValue) return close;
        var signs = new[] { -1, 1 };
        for (int radius = 15; radius <= 30; radius++)
        {
            for (int i = -radius; i <= radius; i++)
            {
                foreach (var sign in signs)
                {
                    var p = centre.Shift(i * paper, sign * radius * paper);
                    if (Free(relative.Shift(p.X, p.Y).Expand(0.55 * paper)) && Fits(p)) return p;
                    if (Math.Abs(i) == radius) continue;
                    p = centre.Shift(sign * radius * paper, i * paper);
                    if (Free(relative.Shift(p.X, p.Y).Expand(0.55 * paper)) && Fits(p)) return p;
                }
            }
        }
        return null;
    }

    private static double Side(PlanPoint start, PlanPoint end, PlanPoint p) =>
        (end.X - start.X) * (p.Y - start.Y) - (end.Y - start.Y) * (p.X - start.X);

    private static bool Clip(double start, double delta, double min, double max, ref double from, ref double to)
    {
        if (Math.Abs(delta) < 1e-9) return start >= min && start <= max;
        double a = (min - start) / delta, b = (max - start) / delta;
        from = Math.Max(from, Math.Min(a, b));
        to = Math.Min(to, Math.Max(a, b));
        return from <= to;
    }

    public void Leader(PlanPoint start, PlanPoint end)
    {
        if (start == end) return;
        leaders.Add((start, end));
        var count = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y)) / paper));
        var last = start;
        for (int i = 1; i <= count; i++)
        {
            var next = start.Shift((end.X - start.X) * i / count, (end.Y - start.Y) * i / count);
            Stroke(PlanBox.Span(last, next).Expand(0.15 * paper));
            last = next;
        }
    }

    // Imported constraints can miss the intended whole millimetre by
    // hundredths. Never round a designed fractional build-up (e.g. 12.5).
    public static bool NearIntegerMillimetres(double? feet) =>
        feet.HasValue && Math.Abs(feet.Value * 304.8 - Math.Round(feet.Value * 304.8)) < 0.05;

    public static bool HasWallTypeMark(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value!.Trim().Any(c => c is not ('-' or '–' or '—' or '−') && !char.IsWhiteSpace(c));

    public static bool CheckPrecision(string? text) =>
        text != null && System.Text.RegularExpressions.Regex.IsMatch(text, @"\d[.,]\d{4,}");

    public static bool DimensionOpening(bool perimeter, double bottom, double cut) =>
        perimeter || bottom <= cut + 0.5 / 304.8;

    internal const int ExteriorSearchMm = 8;

    // At a tight step the row of grid intervals may already have used up
    // its full outward allowance. Give the overall dimension the same room
    // beyond that row, without moving or recomputing the interval dimension.
    public static IReadOnlyList<double>? GridTotalFallback(double gridAxis, double step, double paper) =>
        step < 6 * paper
            ? Enumerable.Range(ExteriorSearchMm + 1, ExteriorSearchMm).Select(i => gridAxis - step - i * paper).ToList()
            : null;

    public static bool BacksOpening(double layerLow, double layerHigh, double wallLow, double wallHigh,
        double start, double end, double left, double right)
    {
        const double tolerance = 0.5 / 304.8;
        return left >= start - tolerance && right <= end + tolerance &&
            (Math.Abs(layerLow - wallHigh) <= tolerance || Math.Abs(layerHigh - wallLow) <= tolerance);
    }

    // The lining either closes just the clear gap or wraps both boxes.
    // A finish that merely runs past the pair is not evidence of a shared row.
    public static bool JoinsBays(double left, double from, double to, double right,
        double sheetStart, double sheetEnd, double thickness)
    {
        // Include exactly half a millimetre after conversion to Revit feet.
        const double tolerance = 0.5 / 304.8 + 1e-9;
        if (from <= left || from + tolerance >= to || to >= right || thickness <= 0 ||
            sheetEnd <= sheetStart) return false;
        return Math.Abs(sheetStart - from) <= tolerance && Math.Abs(sheetEnd - to) <= tolerance ||
            Math.Abs(sheetStart - left) <= thickness + tolerance && Math.Abs(sheetEnd - right) <= thickness + tolerance;
    }

    public static bool FoldedCover(double left, double right, double start, double end,
        double thickness, IEnumerable<double> folds)
    {
        const double tolerance = 0.5 / 304.8 + 1e-9;
        if (right <= left || thickness <= 0 || end <= start) return false;
        bool low = start < left - thickness && Math.Abs(end - right) <= thickness + tolerance;
        bool high = end > right + thickness && Math.Abs(start - left) <= thickness + tolerance;
        return (low || high) && folds.Any(x => Math.Abs((low ? start : end) - x) <= tolerance);
    }

    public static bool ClosesBayGap(double from, double to, double rib, double start, double end,
        double capFace, double sheetFace)
    {
        const double tolerance = 0.5 / 304.8 + 1e-9;
        return Math.Abs(capFace - sheetFace) <= tolerance &&
            from + tolerance < to && to - from < rib && end > start &&
            Math.Abs(from - start) <= tolerance && Math.Abs(to - end) <= tolerance;
    }

    public static bool CorridorCap(double first, double second, double firstTip, double secondTip,
        double start, double end, double axis)
    {
        const double tolerance = 0.5 / 304.8 + 1e-9;
        return first + tolerance < second && Math.Abs(start - first) <= tolerance &&
            Math.Abs(end - second) <= tolerance && Math.Abs(axis - firstTip) <= tolerance &&
            Math.Abs(axis - secondTip) <= tolerance;
    }

    public static bool ShaftEndFits(double previous, double projection, double edge, double back, double far) =>
        previous < projection && projection < edge && edge < back && far - back > back - previous;

    // At a folded corner the end of the parallel wall is the inside seam.
    // Use the exposed face of the return only when it meets that seam.
    public static bool WrapsCorner(double edge, double seam, double low, double high)
    {
        const double tolerance = 0.5 / 304.8;
        return Math.Abs((edge < seam ? low : high) - seam) <= tolerance;
    }

    public static bool SeparatesJamb(double jamb, double lining, double support, double normal)
    {
        const double tolerance = 0.5 / 304.8;
        return (jamb - support) * normal > tolerance && (support - lining) * normal > tolerance;
    }

    // Measure the first rib in full, then the same face of every equal rib.
    // The opening must fit between two ribs with equal, non-zero clearance.
    public static bool RibbedOpening(IReadOnlyList<(double Left, double Right)> ribs, double left, double right)
    {
        const double tolerance = 0.5 / 304.8;
        if (ribs.Count < 3 || right <= left + tolerance) return false;
        var width = ribs[0].Right - ribs[0].Left;
        if (width <= tolerance) return false;
        bool framed = false;
        for (int i = 1; i < ribs.Count; i++)
        {
            var previous = ribs[i - 1].Right;
            if (ribs[i].Left <= previous + tolerance ||
                Math.Abs(ribs[i].Right - ribs[i].Left - width) > tolerance) return false;
            var gap = left - previous;
            if (gap > tolerance && gap < width && Math.Abs(gap - (ribs[i].Left - right)) <= tolerance)
                framed = true;
        }
        return framed;
    }

    // On the lower dimension line the visible projections, not the
    // recessed corner seams, set the ends of the first and last bays.
    public static bool SpanRecessedCorners(bool bottom, double leftDepth, double rightDepth,
        double fieldDepth, double leftBay, double rightBay)
    {
        const double tolerance = 0.5 / 304.8;
        return bottom && leftDepth > fieldDepth + tolerance && rightDepth > fieldDepth + tolerance &&
            Math.Abs(leftDepth - rightDepth) <= tolerance && Math.Abs(leftBay - rightBay) <= tolerance;
    }

    // A row of sills can belong to a narrower opening than the finish
    // visible at the cut. Only substitute a complete, regular pier run.
    public static List<int> SillPierReturns(IReadOnlyList<(double Left, double Right, double Tip)> returns,
        double start, double end, double firstSill, double lastSill, double maxWidth)
    {
        const double tolerance = 0.5 / 304.8;
        var pairs = PierReturns(returns, start, end, maxWidth);
        if (pairs.Count == 0) return [];
        var tip = returns[pairs[0]].Tip;
        var row = Enumerable.Range(0, returns.Count)
            .Where(i => returns[i].Left > start + tolerance && returns[i].Right < end - tolerance &&
                Math.Abs(returns[i].Tip - tip) <= tolerance)
            .OrderBy(i => returns[i].Left).ToList();
        if (row.Count != pairs.Count + 2 || !row.Skip(1).Take(pairs.Count).SequenceEqual(pairs)) return [];
        double first = returns[row[0]].Right, last = returns[row[row.Count - 1]].Left;
        if (first >= firstSill - tolerance || last <= lastSill + tolerance ||
            Math.Abs((first - start) - (end - last)) > tolerance) return [];
        double opening = returns[row[1]].Left - first;
        if (opening <= maxWidth) return [];
        for (int i = 2; i < row.Count; i += 2)
            if (Math.Abs(returns[row[i + 1]].Left - returns[row[i]].Right - opening) > tolerance) return [];
        return row;
    }

    // Side faces of a projecting pier are on two short perpendicular
    // returns. Isolated reveals and different projection depths must not
    // introduce extra ticks in a normal window row.
    public static List<int> PierReturns(IReadOnlyList<(double Left, double Right, double Tip)> returns,
        double start, double end, double maxWidth)
    {
        const double tolerance = 0.5 / 304.8;
        var sorted = Enumerable.Range(0, returns.Count)
            .Where(i => returns[i].Left > start + tolerance && returns[i].Right < end - tolerance)
            .OrderBy(i => returns[i].Left).ToList();
        var pairs = new List<(int A, int B, double Width, double Tip)>();
        for (int i = 0; i + 1 < sorted.Count; i++)
        {
            int a = sorted[i], b = sorted[i + 1];
            var left = returns[a];
            var right = returns[b];
            if (right.Left <= left.Right + tolerance || right.Right - left.Left > maxWidth ||
                Math.Abs(left.Tip - right.Tip) > tolerance ||
                Math.Abs(left.Right - left.Left - (right.Right - right.Left)) > tolerance) continue;
            pairs.Add((a, b, right.Right - left.Left, left.Tip));
        }

        // A consistent run must occupy a substantial part of this facade.
        // Leave irregular bays to the ordinary wall-face algorithm.
        var best = new List<int>();
        foreach (var sample in pairs)
        {
            var group = new List<int>();
            double last = start;
            foreach (var pair in pairs)
            {
                if (Math.Abs(sample.Width - pair.Width) > tolerance || Math.Abs(sample.Tip - pair.Tip) > tolerance ||
                    returns[pair.A].Left <= last + tolerance) continue;
                group.Add(pair.A);
                group.Add(pair.B);
                last = returns[pair.B].Right;
            }
            if (group.Count >= 4 && group.Count > best.Count &&
                last - returns[group[0]].Left >= 0.35 * (end - start)) best = group;
        }
        return best;
    }

    public static bool IsSheetFacing(string name, double widthMm) =>
        widthMm > 0 && widthMm <= 20 && MatchesFilter(name, "плита гипсовая|гипсокартон|гкл|plasterboard|gypsum board");

    public static bool AboveBrickPartitionCut(string wall, double? bottom, double cut) =>
        bottom.HasValue && bottom.Value > cut + 0.5 / 304.8 &&
        MatchesFilter(wall, "перегород|partition") && MatchesFilter(wall, "кирпич|brick");

    public int NearestEntrance(PlanPoint text, IReadOnlyList<PlanPoint> doors)
    {
        var nearby = Enumerable.Range(0, doors.Count)
            .Select(i => (Index: i, Distance: Math.Sqrt(Math.Pow(doors[i].X - text.X, 2) +
                Math.Pow(doors[i].Y - text.Y, 2)) / paper))
            .OrderBy(x => x.Distance).Take(2).ToList();
        if (nearby.Count == 0 || nearby[0].Distance > 15 ||
            nearby.Count > 1 && nearby[1].Distance - nearby[0].Distance < 1) return -1;
        return nearby[0].Index;
    }

    public static bool PairedHoles(PlanBox a, PlanBox b, double paper)
    {
        const double tolerance = 0.5 / 304.8;
        var width = a.Right - a.Left;
        var height = a.Top - a.Bottom;
        if (width <= tolerance || height <= tolerance ||
            Math.Abs(width - (b.Right - b.Left)) > tolerance ||
            Math.Abs(height - (b.Top - b.Bottom)) > tolerance) return false;
        var dx = Math.Abs(a.Left - b.Left);
        var dy = Math.Abs(a.Bottom - b.Bottom);
        return dx <= tolerance && dy > height + tolerance && dy <= 4 * paper ||
               dy <= tolerance && dx > width + tolerance && dx <= 4 * paper;
    }

    public static bool IsFinishLayer(string name)
    {
        // Do not discard an entire masonry wall just because one of its
        // internal layers is named sound insulation.
        var category = name.TrimStart().TrimStart('(').Split(')')[0];
        return MatchesFilter(category, "отделк|облицовочн|утеплитель|cladding|finish") ||
            category.StartsWith("изоляция", StringComparison.OrdinalIgnoreCase) ||
            category.StartsWith("insulation", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsMonolithic(string name) =>
        MatchesFilter(name, "монолит|железобетон|ж/б|cast-in-place|cast in place|monolithic") ||
        MatchesFilter(name, "несущая стена|несущая колонна|несущий пилон|structural column") &&
        MatchesFilter(name, "бетон b|бетон в|concrete");

    // Keep an aligned label near the element. Grid avoidance is a local
    // preference: it must not push an otherwise clear mark across a room.
    public PlanPoint? FindNear(PlanPoint origin, PlanBox relative, bool vertical, Func<PlanPoint, bool> inside,
        int limit, Func<PlanPoint, bool>? preferred = null, bool tryCentre = true, bool fine = false)
    {
        PlanPoint? best = null;
        var step = fine ? 0.5 : 1;
        double cost = double.PositiveInfinity;
        void Consider(double along, double across)
        {
            double distance = Math.Sqrt(along * along + across * across) + Math.Abs(along) * 0.18;
            if (distance >= cost) return;
            var p = origin.Shift((vertical ? across : along) * paper, (vertical ? along : across) * paper);
            var box = relative.Shift(p.X, p.Y).Expand((fine ? 0.2 : 0.35) * paper);
            if (preferred != null && !preferred(p)) distance += 5;
            if (OverGrid(box)) distance += 1.5;
            if (distance >= cost || !Free(box) || !inside(p)) return;
            best = p;
            cost = distance;
        }
        if (tryCentre) Consider(0, 0);
        for (double r = step; r <= limit && r < cost; r += step)
        {
            for (double i = -r; i <= r; i += step)
            {
                Consider(i, r);
                Consider(i, -r);
                if (Math.Abs(i) == r) continue;
                Consider(r, i);
                Consider(-r, i);
            }
        }
        return best;
    }

    // In a small bathroom an empty corner between the two labels may
    // contain a fixture. Test each footprint, including the offset of the
    // triangle's insertion point, instead of reserving their enclosing box.
    public (PlanPoint Number, PlanPoint Floor)? StaggeredPair(PlanPoint centre, PlanBox number,
        PlanBox floor, Func<PlanPoint, bool> inside)
    {
        var gap = 0.6 * paper;
        var down = number.Bottom - floor.Top - gap;
        var right = number.Right - floor.Left + gap;
        var left = number.Left - floor.Right - gap;
        var aligned = (number.Top + number.Bottom - floor.Top - floor.Bottom) / 2;
        var possible = new List<(PlanPoint Number, PlanPoint Floor, double Score)>();
        foreach (var shift in new[] { 0, 3, -3, 6, -6 })
        {
            double delta = shift * paper;
            foreach (var (dx, dy) in new[] { (delta, down), (right, aligned + delta), (left, aligned + delta) })
            {
                var middle = centre.Shift(-dx / 2, -dy / 2);
                var candidate = FindNear(middle, number, false, a =>
                {
                    var b = a.Shift(dx, dy);
                    return Free(floor.Shift(b.X, b.Y).Expand(0.2 * paper)) && inside(a) && inside(b);
                }, 12, fine: true);
                if (candidate is not { } first) continue;
                var distance = Math.Abs(first.X - middle.X) + Math.Abs(first.Y - middle.Y);
                possible.Add((first, first.Shift(dx, dy), distance + Math.Abs(delta) * 0.45));
            }
        }
        if (possible.Count == 0) return null;
        var best = possible.OrderBy(x => x.Score).First();
        return (best.Number, best.Floor);
    }

    public static bool MatchesFilter(string name, string filter)
    {
        bool include = false, hasPositive = false;
        foreach (var value in filter.Split('|'))
        {
            var term = value.Trim();
            bool exclude = term.StartsWith("!", StringComparison.Ordinal);
            if (exclude) term = term.Substring(1).Trim();
            if (term.Length == 0) continue;
            bool found = name.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
            if (exclude && found) return false;
            if (!exclude) { hasPositive = true; include |= found; }
        }
        return !hasPositive || include;
    }

    public PlanPoint? Find(PlanPoint origin, double width, double height, bool vertical,
        bool onHost, Func<PlanPoint, bool> allowed)
    {
        return Find(origin, PlanBox.Around(default, width * paper, height * paper), vertical, onHost, allowed);
    }

    public PlanPoint? Find(PlanPoint origin, PlanBox relative, bool vertical, bool onHost, Func<PlanPoint, bool> allowed,
        Func<PlanPoint, bool>? preferred = null, bool extended = false)
    {
        PlanPoint? opposite = null;
        PlanPoint? fallback = null;
        foreach (var offset in Candidates(onHost, extended))
        {
            var point = origin.Shift((vertical ? offset.Y : offset.X) * paper,
                (vertical ? offset.X : offset.Y) * paper);
            var box = relative.Shift(point.X, point.Y).Expand(0.55 * paper);
            if (!Free(box) || !allowed(point)) continue;
            if (preferred != null && !preferred(point))
            {
                if (!OverGrid(box)) opposite ??= point;
                else fallback ??= point;
                continue;
            }
            if (!OverGrid(box)) return point;
            fallback ??= point;
        }
        return opposite ?? fallback;
    }

    private static IEnumerable<PlanPoint> Candidates(bool onHost, bool extended)
    {
        if (onHost) yield return new(0, 0);
        foreach (var distance in extended ? new[] { 6, 9, 12, 15, 18, 21, 24, 28, 32, 36, 40, 45, 50, 56, 64 } :
                     new[] { 6, 9, 12, 15, 18, 21, 24, 28 })
        {
            foreach (var sign in new[] { 1, -1 })
                yield return new(0, sign * distance);
            for (int step = 3; step <= distance; step += 3)
                foreach (var sign in new[] { 1, -1 })
                    foreach (var along in new[] { step, -step })
                    {
                        yield return new(along, sign * distance);
                        if (step < distance) yield return new(sign * distance, along);
                    }
            yield return new(distance, 0);
            yield return new(-distance, 0);
        }
    }

    // Two parallel sides of a stepped boundary meet at the same cross
    // section. The second side must actually reach the dimension line.
    public static bool FloorStep(double joint, double line, double low, double high, double nextLow, double nextHigh)
    {
        const double tolerance = 0.5 / 304.8;
        if (line > joint + tolerance)
            return low < joint - tolerance && Math.Abs(high - joint) <= tolerance &&
                Math.Abs(nextLow - joint) <= tolerance && nextHigh >= line - tolerance;
        return line < joint - tolerance && high > joint + tolerance && Math.Abs(low - joint) <= tolerance &&
            Math.Abs(nextHigh - joint) <= tolerance && nextLow <= line + tolerance;
    }

    public static bool StackedFloors(PlanBox a, double top, PlanBox b, double otherTop)
    {
        const double tolerance = 0.5 / 304.8;
        return Math.Abs(top - otherTop) > tolerance &&
            Math.Abs(a.Left - b.Left) <= tolerance && Math.Abs(a.Right - b.Right) <= tolerance &&
            Math.Abs(a.Bottom - b.Bottom) <= tolerance && Math.Abs(a.Top - b.Top) <= tolerance;
    }

    public static bool RoomAtJunction(double outer, double low, double high, double left, double right,
        IEnumerable<(double Low, double High)> neighbours)
    {
        const double tolerance = 0.5 / 304.8;
        if (outer < low - tolerance || outer > high + tolerance || left >= right - tolerance) return false;
        return Math.Abs(high - left) <= tolerance && neighbours.Any(o => Math.Abs(o.Low - right) <= tolerance) ||
            Math.Abs(low - right) <= tolerance && neighbours.Any(o => Math.Abs(o.High - left) <= tolerance);
    }

    public static bool ContinuousFacing(double start, double end, double openingStart, double openingEnd,
        double coreStart, double coreEnd, double edge)
    {
        const double tolerance = 0.5 / 304.8;
        return start < edge - tolerance && end > edge + tolerance &&
            openingStart <= coreStart + tolerance && openingEnd >= coreEnd - tolerance &&
            (Math.Abs(openingStart - edge) <= tolerance && Math.Abs(coreStart - edge) <= tolerance ||
             Math.Abs(openingEnd - edge) <= tolerance && Math.Abs(coreEnd - edge) <= tolerance);
    }

    // A reference row can be split at a wall. Accept a complete, contiguous
    // sequence of at least three spans, never an isolated equal length.
    public static int CorridorMatch(IReadOnlyList<double> stations, IReadOnlyList<double> source,
        double distance, double paper)
    {
        const double tolerance = 0.5 / 304.8 + 1e-9;
        if (source.Count < 4 || source.Count > stations.Count || Math.Abs(distance) > 11 * paper)
            return -1;
        for (int i = 0; i <= stations.Count - source.Count; i++)
        {
            int j = 0;
            while (j < source.Count && Math.Abs(stations[i + j] - source[j]) <= tolerance &&
                   (j == 0 || source[j] - source[j - 1] > tolerance)) j++;
            if (j == source.Count) return i;
        }
        return -1;
    }

    public static List<T> DistinctStations<T>(IEnumerable<T> input, Func<T, double> station)
    {
        var result = new List<T>();
        foreach (var item in input.OrderBy(station))
            if (result.Count == 0 || station(item) - station(result[result.Count - 1]) > 0.5 / 304.8)
                result.Add(item);
        return result;
    }

    public static bool Matches(double? measured, double expected) =>
        measured.HasValue && Math.Abs(Math.Abs(measured.Value) - expected) <= 0.5 / 304.8;
}

// The text position returned by Revit is a point on the dimension line.
// Model the printed text above a horizontal line and to the left of a vertical line.
public readonly record struct PlanDimensionText(PlanPoint Anchor, double Width, double Height, bool Horizontal)
{
    public PlanBox Bounds => Horizontal
        ? new(Anchor.X - Width / 2, Anchor.Y, Anchor.X + Width / 2, Anchor.Y + Height)
        : new(Anchor.X - Height, Anchor.Y - Width / 2, Anchor.X, Anchor.Y + Width / 2);
}

public enum LaneObstacle { Opening, Line, Witness, Number }

public sealed class DimensionLane(bool horizontal, double axis, double paper)
{
    public LaneObstacle Obstacle { get; private set; } = LaneObstacle.Line;
    private int witnessCount;
    public double Axis => axis;
    public List<PlanBox> Lines { get; } = [];
    public List<PlanDimensionText> Labels { get; } = [];

    public PlanPoint Point(double along, double across) =>
        horizontal ? new(along, across) : new(across, along);

    public void AddLine(PlanPoint start, PlanPoint end) =>
        Lines.Add(PlanBox.Span(start, end).Expand(0.18 * paper));

    public void Reserve(PlanLayout layout, bool corridor = false)
    {
        for (int i = 0; i < Lines.Count; i++) layout.Dimension(Lines[i], i == 0, i > 0 && i <= witnessCount, corridor);
        foreach (var label in Labels) layout.ReserveNumber(label.Bounds.Expand(0.35 * paper));
    }

    internal void Release(PlanLayout layout)
    {
        foreach (var line in Lines) layout.ReleaseStroke(line);
        foreach (var label in Labels) layout.ReleaseNumber(label.Bounds.Expand(0.35 * paper));
    }

    // Test both rows together. Keep the original reservation until the
    // subtransaction applying both text positions has actually committed.
    public static (DimensionLane Tie, DimensionLane Opening)? PairAtOpening(
        PlanLayout layout, double paper, bool horizontal, IReadOnlyList<double> stations,
        IReadOnlyList<double> widths, double height, double wall, int toward, DimensionLane original,
        IReadOnlyList<double> tieStations, double host, double halfDepth)
    {
        var sign = Math.Sign(original.Axis - host);
        if (sign == 0 || toward == 0 || original.Labels.Count != 2 || tieStations.Count != 3) return null;
        var tieWidths = original.Labels.Select(l => l.Width).ToList();
        original.Release(layout);
        try
        {
            foreach (var distance in new[] { 2.0, 2.25, 2.5, 2.75, 3.0, 3.5, 4.0 })
            {
                var axis = wall + toward * distance * paper;
                var opening = new DimensionLane(horizontal, axis, paper);
                if (!opening.Fit(layout, stations, wall, widths, height, true, corner: true)) continue;
                opening.Reserve(layout);
                try
                {
                    for (int step = 0; step < 15; step++)
                    {
                        var cross = host + sign * (halfDepth + (1 + 0.25 * step) * paper);
                        if (Math.Abs(cross - host) >= Math.Abs(original.Axis - host)) break;
                        var tie = new DimensionLane(!horizontal, cross, paper);
                        if (tie.Fit(layout, tieStations, host, tieWidths, original.Labels[0].Height, true, corner: true))
                            return (tie, opening);
                    }
                }
                finally { opening.Release(layout); }
            }
            return null;
        }
        finally { original.Reserve(layout); }
    }

    // Keep an inline number between its ticks. Moving the chain at this
    // point would take away the neighbouring shelf's only route.
    public void ClearTieGrid(PlanLayout layout, IReadOnlyList<double> stations)
    {
        if (Labels.Count != 2 || stations.Count != 3 || Lines.Count != 1) return;
        for (int i = 0; i < Labels.Count; i++)
        {
            var label = Labels[i];
            if (!layout.OverGrid(label.Bounds)) continue;
            double middle = (stations[i] + stations[i + 1]) / 2;
            double room = (stations[i + 1] - stations[i] - label.Width) / 2 - 0.15 * paper;
            for (double delta = 0.5 * paper; delta < room; delta += 0.5 * paper)
            {
                if (!TryMove(middle - delta) && !TryMove(middle + delta)) continue;
                break;
            }

            bool TryMove(double position)
            {
                var moved = label with { Anchor = Point(position, axis) };
                var box = moved.Bounds.Expand(0.2 * paper);
                if (layout.OverGrid(moved.Bounds) || !layout.Free(box) ||
                    layout.BlocksOpening(moved.Bounds) || box.Intersects(Labels[1 - i].Bounds)) return false;
                Labels[i] = moved;
                return true;
            }
        }
    }

    // At a pier the grid continues through the facade dimension to the
    // outer grid chain. Centre inline text in the wider clear half. With
    // equal halves the positive side avoids the rising slash on the first tick.
    public void ClearPierText(PlanLayout layout, IReadOnlyList<double> stations, IReadOnlyList<double> grids,
        double? jointGrid = null)
    {
        for (int i = 0; i < Labels.Count; i++)
        {
            var label = Labels[i];
            var along = horizontal ? label.Anchor.X : label.Anchor.Y;
            var across = horizontal ? label.Anchor.Y : label.Anchor.X;
            var start = stations[i];
            var end = stations[i + 1];
            var origin = Point((start + end) / 2, axis);
            bool leader = Math.Abs(across - axis) > 0.01 * paper;
            double target;
            if (!leader && i == 0 && jointGrid is { } joint && start > joint && along < start)
            {
                // Without a neighbouring face the short local dimension
                // is outside its first tick. Keep it beyond the grid too.
                target = joint - label.Width / 2 - 1.2 * paper;
            }
            else if (leader)
            {
                // A short label on a shelf may still straddle its own witness.
                if (along >= start && along <= end) continue;
                if (Math.Min(Math.Abs(start - along), Math.Abs(end - along)) > label.Width / 2) continue;
                var room = label.Width / 2 + paper;
                target = along < (start + end) / 2 ? start - room : end + room;
                if (grids.Any(g => Math.Abs(g - target) < room)) continue;
            }
            else
            {
                var cuts = grids.Where(g => g > start && g < end).ToList();
                if (cuts.Count != 1 || Math.Abs(cuts[0] - along) > label.Width / 2) continue;
                var grid = cuts[0];
                var left = grid - start;
                var right = end - grid;
                // The reserved box includes padding. Only the glyphs have
                // to fit between a grid and a tick on the same line.
                if (Math.Max(left, right) < 0.82 * label.Width) continue;
                target = right + 1e-8 >= left ? grid + right / 2 : grid - left / 2;
            }
            var moved = label with { Anchor = Point(target, across) };
            var box = moved.Bounds.Expand(0.2 * paper);
            if (!layout.Free(box) || Labels.Where((_, j) => i != j).Any(l => box.Intersects(l.Bounds))) continue;
            if (leader)
            {
                var oldLine = PlanBox.Span(origin, label.Anchor).Expand(0.18 * paper);
                var index = Lines.IndexOf(oldLine);
                if (index < 1 || !layout.LeaderFits(origin, moved.Anchor)) continue;
                Lines[index] = PlanBox.Span(origin, moved.Anchor).Expand(0.18 * paper);
            }
            Labels[i] = moved;
        }
    }

    // Keep the accepted part of the row in place, including its leaders.
    // Reserve it again for subsequent marks but test only the changed span.
    public bool RefitJoint(PlanLayout layout, IReadOnlyList<double> stations, double grid,
        IReadOnlyList<double> widths, double height, IReadOnlyList<PlanPoint> anchors)
    {
        if (!Fit(layout, [stations[0], stations[1]], axis, [widths[0]], height, false, continues: true)) return false;
        ClearPierText(layout, stations, [grid], grid);
        Lines[0] = PlanBox.Span(Point(stations[0], axis), Point(stations.Last(), axis)).Expand(0.18 * paper);
        for (int i = 1; i < widths.Count; i++)
        {
            var label = new PlanDimensionText(anchors[i], widths[i], height, horizontal);
            if (label.Bounds.Expand(0.2 * paper).Intersects(Labels[0].Bounds)) return false;
            Labels.Add(label);
            var across = horizontal ? label.Anchor.Y : label.Anchor.X;
            if (Math.Abs(across - axis) > 0.01 * paper)
                AddLine(Point((stations[i] + stations[i + 1]) / 2, axis), label.Anchor);
        }
        return true;
    }

    // Outer labels can sit beyond the last tick. Only group interior ones.
    public static int ShortRunEnd(IReadOnlyList<double> stations, IReadOnlyList<double> widths,
        int first, double paper)
    {
        int end = first - 1;
        while (end + 2 < widths.Count && stations[end + 2] - stations[end + 1] <= widths[end + 1] + 0.4 * paper)
            end++;
        return end;
    }

    public bool Fit(PlanLayout layout, IReadOnlyList<double> stations, double wallAxis,
        IReadOnlyList<double> widths, double height, bool witnesses, bool through = false, bool corridor = false,
        bool fixedSection = false, bool continues = false, bool recovery = false, double witnessInset = 0,
        bool corner = false, bool acrossCorner = false)
    {
        AddLine(Point(stations[0], axis), Point(stations[stations.Count - 1], axis));
        if (witnesses && Math.Abs(axis - wallAxis) > 1e-8)
        {
            // Opposing witness lines stop at the wall instead of sharing
            // an artificial intersection at its centre line.
            var gap = recovery ? Math.Max(0.5 * paper, witnessInset) : 0.5 * paper;
            var start = wallAxis + Math.Sign(axis - wallAxis) * Math.Min(gap, Math.Abs(axis - wallAxis));
            foreach (var s in stations) AddLine(Point(s, start), Point(s, axis));
        }
        witnessCount = Lines.Count - 1;
        // A fixed tie from an opening to a jamb may end on an existing
        // extension of that face. Keep the two witnesses for CanTie to
        // distinguish a shared extension from a crossing or another tick.
        bool tie = witnessCount == 2 && (stations[1] - stations[0] <= 3 * paper || fixedSection && through);
        bool Clear(PlanBox line, bool main) => tie ? layout.CanTie(line, Lines[1], Lines[2])
            : layout.CanDraw(line, main && through, mainLine: main);
        if (!Clear(Lines[0], true)) return false;
        Obstacle = LaneObstacle.Witness;
        if (Lines.Skip(1).Any(line => !Clear(line, false))) return false;
        Obstacle = LaneObstacle.Number;
        // A run of short spans may only have room on the side opposite
        // the witnesses. Keep the labels in order and fan out their leaders
        // together so a middle number cannot take the last free position.
        bool OutsideRow(int first, int last)
        {
            double offset = Math.Sign(axis - wallAxis) * (height + paper);
            double gap = 0.8 * paper;
            double span = widths.Skip(first).Take(last - first + 1).Sum() + (last - first) * gap;
            var start = (stations[first] + stations[last + 1] - span) / 2;
            foreach (var shift in new[] { 0, -0.5, 0.5, -1, 1 })
            {
                var edge = start + shift * paper;
                var group = new List<(PlanPoint Origin, PlanDimensionText Text)>();
                for (int k = first; k <= last; k++)
                {
                    var centre = (stations[k] + stations[k + 1]) / 2;
                    var position = edge + widths[k] / 2;
                    // Even with ordered heads an oblique leader can run
                    // through a neighbour. Keep its origin between them.
                    if (Math.Abs(position - centre) > widths[k] / 2 + gap + 0.3 * paper) break;
                    var origin = Point(centre, axis);
                    var text = new PlanDimensionText(Point(position, axis + offset), widths[k], height, horizontal);
                    var box = text.Bounds.Expand(0.3 * paper);
                    if (!layout.Free(box) || Labels.Any(l => box.Intersects(l.Bounds)) ||
                        layout.OverGrid(text.Bounds.Expand(-0.2 * paper)) || !layout.LeaderFits(origin, text.Anchor))
                        break;
                    group.Add((origin, text));
                    edge += widths[k] + gap;
                }
                if (group.Count != last - first + 1) continue;
                foreach (var item in group)
                {
                    Labels.Add(item.Text);
                    AddLine(item.Origin, item.Text.Anchor);
                }
                return true;
            }
            return false;
        }

        for (int i = 0; i < widths.Count; i++)
        {
            if (i > 0 && witnessCount > 0 && i + 3 < widths.Count)
            {
                var last = ShortRunEnd(stations, widths, i, paper);
                if (last - i >= 2 && OutsideRow(i, last))
                {
                    i = last;
                    continue;
                }
            }
            double from = stations[i], to = stations[i + 1], width = widths[i];
            var centre = (from + to) / 2;
            var anchor = Point(centre, axis);
            bool Place(double position, double offset, bool avoidGrid = false, double padding = 0.3)
            {
                var text = new PlanDimensionText(Point(position, axis + offset), width, height, horizontal);
                var box = text.Bounds.Expand(padding * paper);
                if (corner && layout.OverGrid(box)) return false;
                if (recovery && (layout.OverGrid(box) || layout.BlocksOpening(text.Bounds))) return false;
                if (avoidGrid && (layout.OverGrid(text.Bounds.Expand(-0.2 * paper)) ||
                    through && layout.BlocksOpening(text.Bounds))) return false;
                if (!layout.Free(box) || Labels.Any(label => box.Intersects(label.Bounds))) return false;
                // This row is not reserved in the shared layout yet. A label
                // moved towards the wall must clear its own witness lines too.
                if (offset != 0 && witnessCount > 0 && Lines.Skip(1).Take(witnessCount).Any(box.Intersects))
                    return false;
                if (offset != 0 && !layout.LeaderFits(anchor, text.Anchor)) return false;
                Labels.Add(text);
                if (offset != 0) AddLine(anchor, text.Anchor);
                return true;
            }

            // Short outer segments go beyond the last tick, not on top of it.
            bool Inline(bool avoidGrid)
            {
                double slack = (to - from - width) / 2;
                if (slack > 0.2 * paper && Place(centre, 0, avoidGrid)) return true;
                // When a grid blocks the centre, try the half nearest the
                // measured wall before approaching the crowded jamb.
                if (acrossCorner && widths.Count == 2 && to - from > width &&
                    stations[2 - i] - stations[1 - i] < widths[1 - i])
                {
                    var towardWall = i == 0 ? 1 : -1;
                    for (double d = 0.5 * paper; d < slack - 0.8 * paper; d += 0.5 * paper)
                        if (Place(centre + towardWall * d, 0, avoidGrid)) return true;
                }
                for (double shift = 0.5 * paper; shift < slack - 0.15 * paper; shift += 0.5 * paper)
                    if (Place(centre - shift, 0, avoidGrid) || Place(centre + shift, 0, avoidGrid)) return true;
                if (slack > 2 * paper) return false;
                foreach (var step in new[] { 1.0, 0.4, 1.5, 2.0, 3.0, 4.0 })
                {
                    if (i == 0 && Place(from - width / 2 - step * paper, 0, avoidGrid)) return true;
                    if (!continues && i == widths.Count - 1 && Place(to + width / 2 + step * paper, 0, avoidGrid))
                        return true;
                }
                // A perpendicular witness may end exactly at the outside
                // edge of a short tie. Try half a millimetre beyond it.
                return widths.Count == 1 && avoidGrid && witnessCount > 0 &&
                    (Place(from - width / 2 - 4.5 * paper, 0, true) ||
                     Place(to + width / 2 + 4.5 * paper, 0, true));
            }
            if (layout.AboveShelves && fixedSection && !horizontal && widths.Count == 1 && to - from < paper &&
                Enumerable.Range(0, 21).Any(k => Place(centre + (9 + k * 0.5) * paper, 6.5 * paper, true) ||
                    Place(centre + (9 + k * 0.5) * paper, 0, true))) continue;
            // A single short return has no adjacent numbers on the same
            // line. Keep it just over its own ticks when a centred shelf
            // would be detached from the row on paper.
            if (corner && widths.Count == 1 && to - from < width)
            {
                bool OverTicks()
                {
                    const double tickGap = 1.25;
                    for (int k = 0; k <= 6; k++)
                        if (Place(centre + k * 0.25 * paper, tickGap * paper, true) ||
                            k != 0 && Place(centre - k * 0.25 * paper, tickGap * paper, true)) return true;
                    return false;
                }
                if (OverTicks()) continue;
            }
            // In long rows a wide span leaves room to move its text off a grid.
            if ((to - from - width) / 2 > 0.2 * paper && Place(centre, 0, witnessCount >= 8)) continue;
            // At a solid jamb the adjacent number is already reserved
            // with a margin. Keep the extra clearance of a dimension
            // stroke when the standard spacing would push the longer
            // label into the path of the perpendicular section.
            if (fixedSection && through && witnessCount == 0 && widths.Count == 2 &&
                to - from > width + 2 * paper && stations[2 - i] - stations[1 - i] <= paper &&
                Place(centre, 0, false, 0.18)) continue;
            // A grid parallel to a wall section can run through every
            // inline position for the thickness. Try a clear leader first
            // and keep the old inline slot if both sides are blocked.
            bool shortTie = through && !corridor && witnessCount == 0 &&
                widths.Count == 2 && to - from <= paper && to - from < width &&
                layout.OverGrid(new PlanDimensionText(anchor, width, height, horizontal).Bounds);
            if (Inline(true) || !shortTie && Inline(false)) continue;
            // A second row is useful only when the text can be moved clear of the ticks.
            double side = horizontal ? 1 : -1;
            // Keep the leader on this side of the grid. A label beyond
            // it can displace the perpendicular room dimension onto an axis.
            if (shortTie) side = -side;
            var reach = Math.Min((to - from) / 2, width / 2 + 0.8 * paper);
            bool SecondRow(double offset, bool avoidGrid)
            {
                if (Place(centre, offset, avoidGrid) || Place(centre - reach, offset, avoidGrid) ||
                    Place(centre + reach, offset, avoidGrid)) return true;
                var shift = width / 2 + paper;
                if (Place(centre - shift, offset, avoidGrid) || Place(centre + shift, offset, avoidGrid)) return true;
                // Between the wall hatch and a perpendicular grid there can
                // be less than a full text width of travel. Try a short step
                // past the tick before falling back to a label over the grid.
                if (through && to - from < width)
                    for (double d = reach + 0.5 * paper; d < shift; d += 0.5 * paper)
                        if (Place(centre - d, offset, avoidGrid) || Place(centre + d, offset, avoidGrid)) return true;
                // In a continuous section both sides of a short segment
                // can be the faces of the same wall. Clear the full hatch.
                if (to - from > width + 2 * paper) return false;
                var outside = (to - from + width) / 2 + paper;
                return Place(centre - outside, offset, avoidGrid) || Place(centre + outside, offset, avoidGrid);
            }
            // Leave room for an opening shelf beside an isolated pair of
            // short spans. Do not tighten a fan of three or more leaders.
            bool pair = corridor && through && i > 0 && i + 1 < widths.Count && to - from < width &&
                from - stations[i - 1] < widths[i - 1] && stations[i + 2] - to > widths[i + 1];
            bool isolated = pair && i > 1 && stations[i - 1] - stations[i - 2] > widths[i - 2];
            var row = side * (height + (isolated ? 0.35 : 1) * paper);
            // If the first head at the turn already sits past its tick,
            // continue alongside it instead of straddling a witness below.
            if (pair && i == 1 && (horizontal ? Labels[0].Anchor.Y : Labels[0].Anchor.X) == axis + row)
            {
                var previous = horizontal ? Labels[0].Anchor.X : Labels[0].Anchor.Y;
                if (previous > from && Place(previous + (widths[0] + width) / 2 + 0.8 * paper, row, true))
                    continue;
            }
            if (SecondRow(row, true) || SecondRow(-row, true)) continue;
            if (through && (SecondRow(row + side * 2 * paper, true) ||
                SecondRow(-row - side * 2 * paper, true))) continue;
            if (through && widths.Count >= 7 && (SecondRow(row + side * 3.5 * paper, true) ||
                SecondRow(-row - side * 3.5 * paper, true))) continue;
            if (pair && (RefitPair(row) || RefitPair(-row))) continue;
            if (shortTie && Inline(false)) continue;
            if (SecondRow(row, false) || SecondRow(-row, false)) continue;
            // A slab opening can occupy the full bay. Only for a section
            // fixed to the faces, try a clear label beyond the opening.
            if (fixedSection && through && witnessCount == 0 && widths.Count >= 3 &&
                (SecondRow(row + side * 6.5 * paper, true) ||
                 SecondRow(-row - side * 6.5 * paper, true))) continue;
            // A recess can leave a narrow strip at the outside tick of a
            // long section. The text extends to one side of its anchor.
            // On that side even a small shift can clear the end of the wall.
            if (fixedSection && through && witnessCount == 0 && widths.Count >= 5)
            {
                bool BesideSection()
                {
                    if (i == 0 && to - from < width)
                        for (int step = 1; step <= 8; step++)
                            for (int k = 0; k <= 9; k++)
                                if (Place(centre - k * paper / 2, side * step * paper / 2, false, 0.18))
                                    return true;
                    // Search in half-millimetre increments only after the
                    // normal rows have failed. Respect other labels, leaders,
                    // grids and the space reserved for an opening.
                    for (int step = 0; step < 15; step++)
                    foreach (var direction in new[] { side, -side })
                    {
                        var offset = direction * (height + (0.4 + step * 0.5) * paper);
                        for (int k = 0; k <= 18; k++)
                        {
                            var delta = k * paper / 2;
                            if (Place(centre - delta, offset, true) ||
                                k > 0 && Place(centre + delta, offset, true)) return true;
                        }
                    }
                    return false;
                }
                if (BesideSection()) continue;
            }
            // On a previously rejected row there can be space for a
            // single short label just outside the regular leader positions.
            if (corner && width <= 7.5 * paper && witnessCount > 0 ||
                recovery && widths.Count <= 4 && to - from < width + paper)
            {
                bool BesideTick()
                {
                    var increment = corner ? 0.25 : 0.5;
                    var steps = corner ? 16 : fixedSection && witnessCount == 0 &&
                        widths.Count == 1 && to - from <= paper + 1e-8 &&
                        (layout.CrowdedEnd(Point(from, axis)) || layout.CrowdedEnd(Point(to, axis))) ? 12 : 10;
                    for (int step = 0; step < steps; step++)
                    foreach (var direction in new[] { side, -side })
                    {
                        var offset = direction * (height + (0.5 + step * increment) * paper);
                        if (corner && to - from > width &&
                            (Place(centre - (width / 2 + 1.3 * paper), offset, true) ||
                             Place(centre + (width / 2 + 1.3 * paper), offset, true))) return true;
                        for (int k = corner ? 1 : 0; k * increment <= 6; k++)
                        {
                            var delta = k * paper * increment;
                            if (Place(centre - delta, offset, true) ||
                                k > 0 && Place(centre + delta, offset, true)) return true;
                        }
                    }
                    return false;
                }
                if (BesideTick()) continue;
            }
            // A short return can share a witness with the next dimension.
            // Centre its leader between the ticks, keeping the whole text
            // clear of the grid and both neighbouring labels.
            if (widths.Count == 1 && witnessCount == 2 && to - from < 2 * paper &&
                layout.NearCorridor(anchor) &&
                (Place(centre, side * (height + 0.4 * paper), true, 0.2) ||
                 Place(centre, -side * (height + 0.4 * paper), true, 0.2))) continue;
            return false;

            // A door dimension can block the second head. Move both to
            // the free side, preserving the order of the two leaders.
            bool RefitPair(double offset)
            {
                var previous = Labels[i - 1];
                var joint = from;
                var origin = Point((stations[i - 1] + joint) / 2, axis);
                var step = 0.5 * paper;
                bool Fits(PlanDimensionText label, PlanPoint start)
                {
                    var box = label.Bounds.Expand(0.3 * paper);
                    return layout.Free(box) && !layout.OverGrid(label.Bounds.Expand(-0.2 * paper)) &&
                        !Labels.Take(i - 1).Any(t => box.Intersects(t.Bounds)) &&
                        layout.LeaderFits(start, label.Anchor);
                }
                for (int k = 0; k <= 10; k++)
                {
                    var right = joint - k * step;
                    var left = right - (width + previous.Width) / 2 - 0.8 * paper;
                    var a = new PlanDimensionText(Point(left, axis + offset), previous.Width, height, horizontal);
                    var b = new PlanDimensionText(Point(right, axis + offset), width, height, horizontal);
                    if (!Fits(a, origin) || !Fits(b, anchor)) continue;
                    if ((horizontal ? previous.Anchor.Y : previous.Anchor.X) != axis)
                        Lines.RemoveAt(Lines.Count - 1);
                    Labels[i - 1] = a;
                    Labels.Add(b);
                    AddLine(origin, a.Anchor);
                    AddLine(anchor, b.Anchor);
                    return true;
                }
                return false;
            }
        }
        return true;
    }
}
