namespace TrueBIM.App.Modules.PlanAnnotations;

public readonly record struct OpeningLeader(PlanPoint End, PlanPoint Bend, PlanPoint Head);
public readonly record struct OpeningNote(PlanBox Hole, OpeningLeader Original, string Number, double Half)
{
    internal PlanBox? HostBounds { get; init; }
}

public sealed partial class PlanLayout
{
    private readonly HashSet<PlanBox> dimensionLabels = [];
    private readonly List<PlanBox> markedOpenings = [];

    public void MarkedOpening(PlanBox footprint) => markedOpenings.Add(footprint);

    // Keep an extra short tie at least one printed label height from
    // an already tagged cut. The free end can lie anywhere in the cut,
    // so the bounding box of the tag alone is insufficient on repeat.
    public bool FitsBesideMarkedOpening(PlanPoint start, PlanPoint end, double labelHeight) =>
        !markedOpenings.Any(PlanBox.Span(start, end).Expand(labelHeight).Intersects);

    // A trailing separator can be empty, but a leading dash is printed.
    // Keep that character in the measured text and in the reservation.
    internal static bool IsShelfNumber(string number)
    {
        var digits = number.StartsWith("-", StringComparison.Ordinal) ? number.Substring(1) : number;
        return digits.Length is >= 1 and <= 3 && digits.All(char.IsDigit);
    }

    // On repeat, leave a millimetre of paper beside the existing shelf.
    // A rerouted shelf can otherwise open a narrow slot for a new dimension
    // line right beside the end of the rule.
    public static double ExistingShelfHalfWidth(string number, double paper)
    {
        var half = Math.Max(2.5, number.Length * 0.85);
        return (half + (IsShelfNumber(number) ? 1 : 0)) * paper;
    }

    public OpeningMap OpeningObstacles(HashSet<PlanBox> slots, HashSet<(PlanPoint, PlanPoint)> replaced)
    {
        var map = new OpeningMap(paper);
        foreach (var grid in tagGrids) map.Grid(grid.Expand(-0.01 * paper));
        foreach (var box in occupied)
            if (!slots.Contains(box) && !dimensionLabels.Contains(box)) map.Block(box);
        foreach (var box in model) map.Wall(box);
        foreach (var edge in boundaries) map.Edge(edge.From, edge.To);
        map.ProjectedEdges = boundaries.Count;
        foreach (var line in leaders)
            if (!replaced.Contains(line)) map.Stroke(line.From, line.To);
        return map;
    }

    // Only move the number of a new, short dimension if it straddles a
    // parallel grid next to a blocked opening. Keep it on its own side
    // of the dimension line. Neither the line nor its references move.
    public PlanPoint? InsetNumber(PlanPoint p, PlanPoint origin, bool horizontal)
    {
        double offset = horizontal ? p.Y - origin.Y : p.X - origin.X;
        if (Math.Abs(offset) < 4.8 * paper) return null;
        foreach (var g in grids)
        {
            if (horizontal != (g.Right - g.Left > g.Top - g.Bottom)) continue;
            if (horizontal ? p.X < g.Left || p.X > g.Right : p.Y < g.Bottom || p.Y > g.Top) continue;
            var cross = horizontal ? (g.Top + g.Bottom) / 2 : (g.Left + g.Right) / 2;
            var distance = (horizontal ? cross - p.Y : p.X - cross);
            if (distance < 0.6 * paper || distance > 2.8 * paper) continue;
            var shift = (distance + 0.4 * paper) * (horizontal ? 1 : -1);
            if (Math.Abs(offset + shift) < 3.65 * paper || Math.Abs(offset + shift) >= Math.Abs(offset)) continue;
            return horizontal ? p.Shift(0, shift) : p.Shift(shift, 0);
        }
        return null;
    }

    public sealed partial class OpeningMap(double paper)
    {
        private readonly List<PlanBox> grids = [];
        public void Grid(PlanBox grid) { grids.Add(grid); Block(grid); }
        private readonly List<PlanBox> blocks = [];
        private readonly HashSet<PlanBox> dimensionStrokes = [];
        private readonly List<PlanBox> solid = [];
        private readonly List<(PlanPoint From, PlanPoint To)> edges = [];
        internal int ProjectedEdges { get; set; }
        private readonly HashSet<PlanBox> coveredWalls = [];
        private OpeningMap? printed;
        public void CoveredWall(PlanBox box) => coveredWalls.Add(box);
        public void Block(PlanBox box) => blocks.Add(box);
        public void Wall(PlanBox box) => solid.Add(box);
        internal void Edge(PlanPoint a, PlanPoint b) => edges.Add((a, b));

        internal void DimensionStroke(PlanPoint a, PlanPoint b)
        {
            int first = blocks.Count;
            Stroke(a, b);
            // Oblique ticks and short stubs remain hard obstacles.
            if (Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) > 2 * paper && blocks.Count == first + 1)
                dimensionStrokes.Add(blocks[first]);
        }

        // Preserve the slope of oblique text leaders and the width of ticks.
        public void Stroke(PlanPoint a, PlanPoint b)
        {
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            if (Math.Abs(dx) < 1e-7 || Math.Abs(dy) < 1e-7)
            {
                ink.Add((a, b, 0));
                Block(PlanBox.Span(a, b).Expand(0.12 * paper));
                return;
            }
            var tick = Math.Abs(dx) < 1.1 * paper && Math.Abs(dy) < 1.1 * paper;
            ink.Add((a, b, (tick ? 0.15 : 0) * paper));
            var pad = (tick ? 0.28 : 0.14) * paper;
            int n = (int)Math.Ceiling(Math.Min(Math.Abs(dx), Math.Abs(dy)) / (0.18 * paper));
            for (int i = 0; i < n; i++)
                Block(PlanBox.Span(a.Shift(dx * i / n, dy * i / n),
                    a.Shift(dx * (i + 1) / n, dy * (i + 1) / n)).Expand(pad));
        }

        internal void Text(PlanPoint p, double width, double size, bool horizontal)
        {
            var pad = size * 0.18;
            var half = width / 2 - 0.06 * size;
            Block(horizontal
                ? new(p.X - half, p.Y + pad, p.X + half, p.Y + 1.34 * size)
                : new(p.X - 1.34 * size, p.Y - half, p.X - pad, p.Y + half));
        }

        public readonly record struct Choice(OpeningLeader Route, PlanBox Label, PlanBox Shelf, double Cost)
        {
            public bool Vertical { get; init; }
            internal bool ThroughGap { get; init; }
            internal bool AboveCoveredWall { get; init; }
            public bool Conflicts(Choice other)
            {
                var a = Route; var b = other.Route;
                return Label.Intersects(other.Label) || Label.Intersects(other.Shelf) ||
                    Shelf.Intersects(other.Label) || Shelf.Intersects(other.Shelf) ||
                    Crosses(a.End, a.Bend, other.Label) || Crosses(a.End, a.Bend, other.Shelf) ||
                    Crosses(b.End, b.Bend, Label) || Crosses(b.End, b.Bend, Shelf) ||
                    (Side(a.End, a.Bend, b.End) * Side(a.End, a.Bend, b.Bend) < 0 &&
                     Side(b.End, b.Bend, a.End) * Side(b.End, b.Bend, a.Bend) < 0);
            }
        }

        public Choice Original(OpeningNote note)
        {
            var route = note.Original;
            return new(route, Label(note).Shift(route.Head.X, route.Head.Y),
                Shelf(route.Bend, route.Head, note.Half), 0);
        }

        // The family draws a centred bar independently of Revit's elbow.
        // A wide bar can continue behind the elbow over another number.
        private PlanBox Shelf(PlanPoint bend, PlanPoint head, double half) =>
            new PlanBox(Math.Min(bend.X, head.X - half), head.Y,
                Math.Max(bend.X, head.X + half), head.Y).Expand(0.046 * paper);

        private bool NearGrid(PlanPoint a, PlanPoint b)
        {
            foreach (var grid in grids)
                if (Crosses(a, b, grid.Expand(0.04 * paper))) return true;
            return false;
        }

        public bool Clear(Choice c)
        {
            var (tip, bend, _) = c.Route;
            if (!c.ThroughGap || dashed == null)
                return !NearGrid(tip, bend) && !blocks.Any(b => b.Intersects(c.Shelf) ||
                    b.Intersects(c.Label) || Crosses(tip, bend, b));
            if (dashed.Clear(c)) return true;

            // Only a level crossing can use the cap of a measured vertical
            // dash. Keep the full reserve for the shelf, text and other ink.
            return c.Vertical && tip.Y == bend.Y && !dashed.NearGrid(tip, bend) &&
                !dashed.blocks.Any(b => b.Intersects(c.Shelf) || b.Intersects(c.Label)) &&
                !blocks.Any(b => !patterned.Contains(b) && Crosses(tip, bend, b)) &&
                !strokes.Any(s => Crosses(tip, bend, s.Expand((CrossesDash(tip, bend, s) ? .15 - DashPadding : .16) * paper)));
        }

        // 0.075 mm indexed radius less 0.050 mm printed radius and
        // 0.001 mm for rounding. Unmeasured grid extensions keep their margin.
        private const double DashPadding = .075 - .05 - .001;

        private bool CrossesDash(PlanPoint a, PlanPoint b, PlanBox stroke) =>
            stroke.Top - stroke.Bottom >= stroke.Right - stroke.Left &&
            Math.Abs(stroke.Right - stroke.Left - .15 * paper) < .001 * paper &&
            Math.Min(a.X, b.X) < stroke.Left && Math.Max(a.X, b.X) > stroke.Right;

        private PlanBox Label(OpeningNote note)
        {
            var n = note.Number;
            var half = (n.Sum(DigitWidth) + 0.45 * (n.Length - 1) + 0.065) * paper / 2;
            return new(-half, 0.475 * paper, half, 3.09 * paper);
        }

        // Index only the neighbourhood of this opening. A section can
        // cross the entire view, while a shelf uses a few millimetres.
        private sealed class Space
        {
            private readonly Dictionary<long, List<PlanBox>> cells = [];
            private readonly double size;
            private int Index(double v) => (int)Math.Floor(v / size);
            private static long Key(int x, int y) => ((long)x << 32) | (uint)y;
            internal Space(IEnumerable<PlanBox> boxes, double step, PlanBox area)
            {
                size = step;
                foreach (var b in boxes)
                {
                    if (!b.Intersects(area)) continue;
                    for (int i = Index(Math.Max(b.Left, area.Left)); i <= Index(Math.Min(b.Right, area.Right)); i++)
                        for (int j = Index(Math.Max(b.Bottom, area.Bottom)); j <= Index(Math.Min(b.Top, area.Top)); j++)
                        {
                            var k = Key(i, j);
                            if (!cells.TryGetValue(k, out var values)) cells.Add(k, values = []);
                            values.Add(b);
                        }
                }
            }

            internal bool Free(PlanBox target)
            {
                for (int i = Index(target.Left); i <= Index(target.Right); i++)
                    for (int j = Index(target.Bottom); j <= Index(target.Top); j++)
                    {
                        if (!cells.TryGetValue(Key(i, j), out var values)) continue;
                        foreach (var b in values) if (target.Intersects(b)) return false;
                    }
                return true;
            }

            internal bool Free(PlanPoint a, PlanPoint b)
            {
                int count = 1 + (int)(Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y)) / size);
                var p = a;
                for (int k = 1; k <= count; k++)
                {
                    var q = a.Shift((b.X - a.X) * k / count, (b.Y - a.Y) * k / count);
                    for (int i = Index(Math.Min(p.X, q.X)); i <= Index(Math.Max(p.X, q.X)); i++)
                        for (int j = Index(Math.Min(p.Y, q.Y)); j <= Index(Math.Max(p.Y, q.Y)); j++)
                        {
                            if (!cells.TryGetValue(Key(i, j), out var values)) continue;
                            foreach (var box in values) if (Crosses(a, b, box)) return false;
                        }
                    p = q;
                }
                return true;
            }
        }

        internal List<Choice> Options(OpeningNote note, bool fine = false, bool allowCrossing = false,
            bool wideEnds = false, IReadOnlyList<PlanBox>? avoid = null, bool keepNear = false)
        {
            var hole = note.Hole;
            var centre = new PlanPoint((hole.Left + hole.Right) / 2, (hole.Bottom + hole.Top) / 2);
            var prior = note.Original;
            var area = hole.Expand(38 * paper);
            var space = new Space(blocks, 4 * paper, area);
            var strokes = allowCrossing
                ? new Space(blocks.Where(b => !dimensionStrokes.Contains(b)), 4 * paper, area)
                : space;
            var walls = new Space(solid, 4 * paper, area);
            var localEdges = edges.Where(e => Crosses(e.From, e.To, area)).ToList();
            // Use the visible footprint, never the family's invisible controls.
            // A grid can run between the centre and the near edge.
            var ends = new List<PlanPoint> { prior.End };
            ends.AddRange(OpeningEnds(hole, centre));
            foreach (var e in OpeningEnds(hole, centre).Skip(1))
                ends.Add(centre.Shift((e.X - centre.X) * 1.21, (e.Y - centre.Y) * 1.21));
            ends = ends.Distinct().Where(p => space.Free(p, p)).ToList();
            if (fine)
            {
                // Include corners when the centre line would hit a neighbouring opening.
                double[] offsets = avoid == null ? [-0.38, 0, 0.38] : [-0.38, 0, 0.38, -0.49, 0.49];
                foreach (var sx in new[] { -0.49, 0.49 })
                    foreach (var sy in offsets)
                    {
                        var p = centre.Shift(sx * (hole.Right - hole.Left), sy * (hole.Top - hole.Bottom));
                        if (space.Free(p, p)) ends.Add(p);
                    }
            }
            var result = new List<Choice>();
            if (ends.Count == 0) return result;
            var text = Label(note);
            var rule = PlanBox.Around(default, 2 * note.Half, 0.18 * paper);
            double Distance(PlanPoint a, PlanPoint b) =>
                Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)) / paper;
            // Start at half-millimetre spacing on paper. In narrow places
            // also sample the strips immediately above and below each grid.
            var step = (fine ? 0.25 : 0.5) * paper;
            var range = fine ? 92 : 36;
            // Keep alternatives on opposite sides of the host. Even when
            // the label fits, its elbow can trap the adjacent opening.
            var seen = new Dictionary<(int X, int Y, int Side, int Turn), Choice>();
            var rays = new Dictionary<PlanPoint, List<PlanPoint>>();
            double[] lengths = fine ? [3.5, 2.85, 4.5, 6, 8, 10, 13, 16, 20] : [3.5, 2.85, 5, 7];
            // A wide family bar can extend behind a shorter Revit elbow.
            if (wideEnds && avoid != null && note.Half > 5 * paper) lengths = [2.1, .. lengths];
            bool Available(PlanBox box)
            {
                if (!walls.Free(box) || !space.Free(box)) return false;
                foreach (var e in localEdges) if (Crosses(e.From, e.To, box)) return false;
                return true;
            }
            void TryHead(PlanPoint h)
            {
                if (keepNear && Distance(prior.Head, h) * paper > note.Half) return;
                var label = text.Shift(h.X, h.Y);
                if (!Available(label with { Top = label.Top + 0.09 * paper })) return;
                var margin = label.Expand(0.31 * paper);
                if (localEdges.Any(e => Crosses(e.From, e.To, margin))) return;
                bool tight = !walls.Free(margin);
                // The top of the printed number may be just below the
                // centreline of a thick cut edge. Keep its ink off the edge.
                if (tight && !grids.Any(g => g.Left < h.X && h.X < g.Right && Math.Abs(g.Top - h.Y) < 0.06 * paper))
                {
                    var padded = label with { Top = label.Top + 0.29 * paper, Bottom = label.Bottom - 0.28 * paper };
                    if (!walls.Free(padded)) return;
                }
                bool overWall = !Available(rule.Shift(h.X, h.Y));
                if (!fine && (overWall || tight)) return;
                double cost = (tight ? 50 : 0) + (overWall ? 6 : 0) + Distance(centre, h) + 0.55 * Distance(prior.Head, h);
                for (int side = -1; side <= 1; side += 2)
                    foreach (var length in lengths)
                    {
                        // Revit joins the leader outside the printed text.
                        // An elbow inside this margin reverses the short leg.
                        if (length * paper < text.Right + 0.3 * paper) continue;
                        var b = h.Shift(side * length * paper, 0);
                        var shelf = Shelf(b, h, note.Half);
                        if (!strokes.Free(shelf)) continue;
                        if (!rays.TryGetValue(b, out var options))
                        {
                            rays[b] = options = [];
                            foreach (var e in ends)
                                if (strokes.Free(e, b) && !NearGrid(e, b) &&
                                    (avoid == null || !avoid.Any(h => Crosses(e, b, h)))) options.Add(e);
                        }
                        foreach (var a in options)
                        {
                            var back = (b.X - a.X) * side;
                            if (back > Math.Abs(b.Y - a.Y) || Crosses(a, b, label)) continue;
                            var run = Distance(a, b);
                            if (run < 0.8) continue;
                            var total = cost + (a == prior.End ? 0 : 4) + run * 0.25 + Math.Abs(length - 3.5) + Math.Max(0, back / paper);
                            // A bend near the end of a wide shelf lets the
                            // leader go around another shelf stacked above it.
                            var turn = wideEnds && length * paper >= 0.75 * note.Half ? 2 * side : side;
                            var key = ((int)Math.Round((h.X - centre.X) / (fine ? paper * 0.1 : paper)), (int)Math.Round((h.Y - centre.Y) / (fine ? paper * 0.1 : paper)), turn,
                                Math.Sign(b.Y - centre.Y) * 10 + (fine ? Math.Sign(a.Y - centre.Y) : 0));
                            if (!seen.TryGetValue(key, out var old) || total < old.Cost)
                                seen[key] = new(new(a, b, h), label, shelf, total);
                            if (!fine) break;
                        }
                    }
            }
            TryHead(prior.Head);
            if (fine)
            {
                foreach (var wall in solid.Where(b => b.Intersects(area) && b.Right - b.Left > 6 * paper && Math.Abs(b.Bottom - centre.Y) < 8 * paper).Select(b => b.Bottom).Distinct())
                    foreach (double dy in new[] { 3.5, 3.8, 4.1 })
                        for (int k = -range; k <= range; k++) TryHead(new PlanPoint(centre.X + k * step, wall - dy * paper));
                foreach (var block in grids.Where(b => b.Intersects(area) && b.Right - b.Left > 6 * paper && Math.Abs(b.Top - centre.Y) < 25 * paper).Distinct())
                    foreach (double y in new[] { block.Top + 0.047 * paper, block.Top + 0.08 * paper, block.Top + 0.29 * paper, block.Bottom - 0.08 * paper, block.Bottom - 3.15 * paper })
                        for (int k = -range * 2; k <= range * 2; k++) TryHead(new PlanPoint(centre.X + k * step / 2, y));
            }
            for (int i = -range; i <= range; i++)
                for (int k = -range; k <= range; k++) TryHead(centre.Shift(i * step, k * step));
            return seen.Values.OrderBy(c => c.Cost).ToList();
        }

        // Centrelines can miss while the two strokes touch. Only try to
        // change such pairs after the dimension and grid constraints hold.
        public bool Touch(Choice first, Choice second) => Touch(first, second, 0.12 * paper);

        private bool Touch(Choice first, Choice second, double gap)
        {
            var a = first.Route;
            var b = second.Route;
            if (first.Conflicts(second) ||
                first.Shelf.Expand(Math.Max(0.04 * paper, gap - 0.092 * paper)).Intersects(second.Shelf) ||
                Crosses(a.End, a.Bend, second.Shelf.Expand(Math.Max(0.08 * paper, gap - 0.046 * paper))) ||
                Crosses(b.End, b.Bend, first.Shelf.Expand(Math.Max(0.08 * paper, gap - 0.046 * paper)))) return true;
            return Close(a.End, a.Bend, b.End, b.Bend, gap);
        }

        public bool Touching(IReadOnlyList<Choice> routes, int index)
        {
            for (int j = 0; j < routes.Count; j++)
                if (j != index && Touch(routes[index], routes[j])) return true;
            return false;
        }

        // A leader may cross a wall on its way out of the opening. The
        // printed number itself must never sit in a cut or on a tread.
        // A projected family box can include invisible geometry near
        // the corners of a digit. Keep it as a soft limit there, but
        // allow half the printed cut line at every actual 2D stroke.
        internal bool LabelClear(Choice c) => !AtCut(c, -0.25);

        private bool AtCut(Choice c, double envelopeMargin = 0.29)
        {
            var room = c.Label.Expand(0.31 * paper);
            var field = c.AboveCoveredWall && printed != null ? printed : this;
            return field.solid.Any(c.Label.Expand(envelopeMargin * paper).Intersects) ||
                field.edges.Any(e => Crosses(e.From, e.To, room));
        }

        private void Separate(IReadOnlyList<OpeningNote> marks, Choice[] current)
        {
            bool Meets(int i, Choice c)
            {
                for (int j = 0; j < current.Length; j++)
                    if (i != j && Touch(c, current[j])) return true;
                return false;
            }

            // Keep the existing route if the number only needs to slide
            // along the shelf to clear a thick cut edge.
            // A neighbour shifted later in the list can free a slot for an earlier tag.
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < current.Length; i++)
                {
                    var old = current[i];
                    var route = old.Route;
                    var mark = marks[i] with { Original = route };
                    var atEdge = AtCut(old);
                    if (atEdge)
                    {
                        bool Shift(double offset)
                        {
                            var head = route.Head.Shift(offset * paper, 0);
                            // A wide symbolic bar may extend behind its elbow.
                            // Retain the clearance to the printed number then.
                            if (Math.Abs(head.X - route.Bend.X) < Math.Min(mark.Half, 2.5 * paper) + 0.2 * paper) return false;
                            var trial = Original(mark with { Original = route with { Head = head } });
                            if (AtCut(trial) || !Clear(trial) || Meets(i, trial)) return false;
                            current[i] = trial;
                            return true;
                        }
                        if (Shift(-0.4) || Shift(0.4) || Shift(-0.8) || Shift(0.8) ||
                            Shift(-0.12) || Shift(0.12)) continue;
                    }
                    if (!Meets(i, old))
                    {
                        // A tread parallel to the shelf cannot be cleared
                        // by sliding along it. Look in the gaps above and
                        // below, keeping the other tags where they are.
                        if (atEdge && !LabelClear(old))
                        {
                            foreach (var fine in new[] { false, true })
                            {
                                var option = Options(mark, fine).FirstOrDefault(c => !Meets(i, c));
                                if (option == default) continue;
                                current[i] = option;
                                break;
                            }
                        }
                        continue;
                    }
                    // Two leaders may touch near a corner of one opening.
                    // Keep both numbers in place if another attachment fits.
                    var centre = new PlanPoint((mark.Hole.Left + mark.Hole.Right) / 2,
                        (mark.Hole.Bottom + mark.Hole.Top) / 2);
                    bool Reattach(PlanPoint p)
                    {
                        var dx = p.X - route.Bend.X;
                        var dy = p.Y - route.Bend.Y;
                        if (dx * dx + dy * dy < 0.64 * paper * paper || Crosses(p, route.Bend, old.Label)) return false;
                        var trial = Original(mark with { Original = route with { End = p } });
                        if (!Clear(trial) || Meets(i, trial)) return false;
                        current[i] = trial;
                        return true;
                    }
                    if (OpeningEnds(mark.Hole, centre).Any(Reattach)) continue;
                    foreach (var fine in new[] { false, true })
                    {
                        var best = Options(mark, fine).FirstOrDefault(c => !Meets(i, c) && !AtCut(c) && Clear(c));
                        if (best == default) continue;
                        current[i] = best;
                        break;
                    }
                }
        }

        public Choice[] Solve(IReadOnlyList<OpeningNote> marks)
        {
            var saved = marks.Select(Original).ToArray();
            var current = saved.ToArray();
            var blocked = Enumerable.Range(0, marks.Count).Where(i => !Clear(saved[i])).ToArray();
            var options = new Dictionary<int, List<Choice>>();
            var active = new HashSet<int>();
            var fine = new HashSet<int>();
            PlanBox? retryArea = null;
            List<Choice> Get(int i)
            {
                if (!options.TryGetValue(i, out var choices))
                    options[i] = choices = retryArea is not { } area ? Options(marks[i]) :
                        marks[i].Half > 5 * paper && area.Intersects(marks[i].Hole)
                            ? Options(marks[i], true, wideEnds: true) : [];
                return choices;
            }
            // Limit the depth and the total work when several shelves
            // compete for a slot. Try the most constrained routes first.
            int budget;
            bool Fit(int i, int depth, bool checkInk = false)
            {
                if (--budget < 0) return false;
                bool Clash(Choice a, Choice b) => checkInk ? Touch(a, b) : a.Conflicts(b);
                active.Add(i);
                try
                {
                    var choices = Get(i);
                    var alternatives = new List<(Choice C, int[] Conflicts)>();
                    foreach (var c in choices)
                    {
                        bool rejected = false;
                        foreach (var j in active)
                            if (j != i && Clash(current[j], c)) { rejected = true; break; }
                        if (rejected) continue;
                        var conflicts = new List<int>();
                        for (int j = 0; j < marks.Count; j++)
                        {
                            if (j == i || current[j] == default || active.Contains(j)) continue;
                            if (Clash(current[j], c)) conflicts.Add(j);
                        }
                        if (conflicts.Count == 0)
                        {
                            if (retryArea.HasValue && (!Clear(c) || !LabelClear(c))) continue;
                            current[i] = c;
                            return true;
                        }
                        if (depth > 0 && conflicts.Count <= (retryArea.HasValue ? 1 : 3))
                            alternatives.Add((c, conflicts.ToArray()));
                    }
                    var before = current.ToArray();
                    foreach (var pair in alternatives.OrderBy(t => t.Conflicts.Length).ThenBy(t => t.C.Cost).Take(900))
                    {
                        if (budget <= 0) break;
                        if (retryArea.HasValue && (!Clear(pair.C) || !LabelClear(pair.C))) continue;
                        current[i] = pair.C;
                        foreach (var k in pair.Conflicts) current[k] = default;
                        if (pair.Conflicts.All(k => Fit(k, depth - 1, checkInk))) return true;
                        Array.Copy(before, current, marks.Count);
                    }
                    return false;
                }
                finally { active.Remove(i); }
            }

            foreach (var i in blocked) current[i] = default;
            var order = blocked.OrderBy(i => Get(i).Count).ToArray();
            foreach (var i in order)
            {
                budget = 25;
                if (Fit(i, 1)) continue;
                options[i] = Options(marks[i], true);
                fine.Add(i);
                foreach (var k in Enumerable.Range(0, marks.Count).Where(k => k != i && current[k] != default && options[i].Any(v => v.Conflicts(current[k]))))
                    if (fine.Add(k)) options[k] = Options(marks[k], true);
                budget = 500;
                if (Fit(i, 2)) continue;
                // A vertical stack of inserts may need a previously
                // placed, unblocked shelf to move as well.
                budget = 2200;
                if (Fit(i, 3)) continue;
                current[i] = saved[i];
            }
            // If a cluster cannot be resolved, leave its original marks
            // intact. A replacement must never displace a retained shelf.
            bool changed;
            do
            {
                changed = false;
                for (int i = 0; i < current.Length; i++)
                {
                    if (current[i] == saved[i]) continue;
                    for (int j = 0; j < current.Length; j++)
                        if (i != j && current[i].Conflicts(current[j]))
                        {
                            current[i] = saved[i];
                            changed = true;
                            break;
                        }
                }
            } while (changed);
            Separate(marks, current);
            // A group of closely spaced holes may have no single free shelf.
            // Move neighbours together, checking stroke widths on each branch.
            for (int i = 0; i < current.Length; i++)
            {
                if (!Touching(current, i) && LabelClear(current[i])) continue;
                if (fine.Add(i)) options[i] = Options(marks[i], true);
                budget = 1200;
                Fit(i, 3, checkInk: true);
            }
            Widen(marks, current);
            SeparateLiningNumbers(marks, current);
            SpreadNumbers(marks, current);
            for (int i = 0; i < current.Length; ++i)
                if (!Clear(current[i]) || !LabelClear(current[i]) || Touching(current, i))
                {
                    TryVertical(marks[i], current, i);
                    if (!Clear(current[i]) && dimensionStrokes.Count > 0)
                        ProtectText(marks[i], current, i);
                }
            // Only revisit a failed wide shelf. The nearest bend at a
            // given position can trap the leader of the next number,
            // even though the two labels would fit one over the other.
            for (int i = 0; i < current.Length; ++i)
            {
                if (marks[i].Half <= 5 * paper || Clear(current[i])) continue;
                retryArea = marks[i].Hole.Expand(14 * paper);
                options.Clear();
                budget = 220;
                if (!Fit(i, 1, checkInk: true)) TryCoveredWall(marks, current, i);
            }
            TryGridGaps(marks, current);
            SeparateStackedNumbers(marks, current);
            WidenNumberGaps(marks, current);
            AvoidOtherOpenings(marks, current);
            ResolveCorners(marks, current);
            SpaceFromAxes(marks, current);
            return current;
        }

        // Only a leader can pass between the printed strokes. Keep the
        // whole axis for numbers and its unmeasured extensions for all ink.
        private readonly HashSet<PlanBox> patterned = [];
        private readonly HashSet<PlanBox> strokes = [];
        private OpeningMap? dashed;

        public void GridDashes(PlanPoint start, PlanPoint end, IReadOnlyList<PlanBox> dashes)
        {
            if (dashes.Count == 0) return;
            var span = PlanBox.Span(start, end);
            var vertical = span.Right - span.Left < span.Top - span.Bottom;
            foreach (var grid in grids)
            {
                if (!grid.Intersects(span) || vertical != (grid.Right - grid.Left < grid.Top - grid.Bottom)) continue;
                if (Math.Abs(vertical ? (grid.Left + grid.Right) / 2 - start.X :
                    (grid.Top + grid.Bottom) / 2 - start.Y) > 0.001 * paper) continue;
                patterned.Add(grid);
                strokes.UnionWith(dashes);
                if (vertical)
                {
                    if (span.Bottom > grid.Bottom) strokes.Add(grid with { Top = span.Bottom });
                    if (span.Top < grid.Top) strokes.Add(grid with { Bottom = span.Top });
                }
                else
                {
                    if (span.Left > grid.Left) strokes.Add(grid with { Right = span.Left });
                    if (span.Right < grid.Right) strokes.Add(grid with { Left = span.Right });
                }
            }
        }

        private OpeningMap GridGapMap()
        {
            if (dashed != null) return dashed;
            dashed = new OpeningMap(paper);
            dashed.grids.AddRange(grids.Where(g => !patterned.Contains(g)));
            dashed.blocks.AddRange(blocks.Where(b => !patterned.Contains(b)));
            dashed.blocks.AddRange(strokes.Select(b => b.Expand(0.16 * paper)));
            dashed.solid.AddRange(solid);
            dashed.edges.AddRange(edges);
            return dashed;
        }

        // Try the gaps only after the searches on the same side of each
        // grid have failed. A shelf in a crowded bay may need one neighbour
        // to turn as well. Keep both changes only when both routes fit.
        private void TryGridGaps(IReadOnlyList<OpeningNote> marks, Choice[] current)
        {
            if (patterned.Count == 0) return;
            for (int i = 0; i < current.Length; i++)
            {
                var old = current[i];
                var route = old.Route;
                if (old.Vertical || !patterned.Any(g => g.Intersects(old.Shelf) ||
                    Crosses(route.End, route.Bend, g.Expand(0.04 * paper)))) continue;
                var field = GridGapMap();
                var mark = marks[i] with { Original = route };
                var alternatives = new Dictionary<int, List<Choice>>();
                bool Valid(Choice c) => !grids.Any(c.Label.Intersects) && !AtCut(c) &&
                    !Crosses(c.Route.End, c.Route.Bend, c.Label.Expand(0.18 * paper));
                bool Fits(Choice c)
                {
                    if (!Valid(c)) return false;
                    int neighbour = -1;
                    for (int j = 0; j < current.Length; j++)
                    {
                        if (i == j || !Touch(c, current[j], 0.21 * paper)) continue;
                        if (neighbour >= 0 || c.Vertical || current[j].Vertical) return false;
                        neighbour = j;
                    }
                    if (neighbour < 0) return true;
                    if (!alternatives.TryGetValue(neighbour, out var variants)) alternatives[neighbour] = variants = [];
                    variants.Add(c);
                    return false;
                }
                var best = field.Clear(old) && Fits(old) ? old :
                    field.Options(mark).Concat(field.VerticalOptions(mark)).FirstOrDefault(Fits);
                if (best == default) best = field.Options(mark, true, wideEnds: true).FirstOrDefault(Fits);
                if (best != default)
                {
                    current[i] = best with { ThroughGap = true };
                    continue;
                }
                foreach (var pair in alternatives.Take(3))
                {
                    int j = pair.Key;
                    var other = marks[j] with { Original = current[j].Route };
                    var fixedTags = current.Where((_, k) => k != i && k != j).ToList();
                    var options = field.Options(other, true, wideEnds: true)
                        .Where(c => Valid(c) && !fixedTags.Any(t => Touch(c, t, 0.21 * paper))).ToList();
                    foreach (var choice in pair.Value.OrderBy(c => c.Cost).Take(120))
                    {
                        var neighbour = options.FirstOrDefault(c => !Touch(c, choice, 0.21 * paper));
                        if (neighbour == default) continue;
                        current[i] = choice with { ThroughGap = true };
                        current[j] = neighbour with { ThroughGap = true };
                        break;
                    }
                    if (current[i] != old) break;
                }
            }
        }

        // A low wall hidden below a floor can leave three obstacles in the
        // plan index: its footprint and the two adjoining floor edges. Only
        // relax the projected edges. Every stroke exported by Revit remains.
        private void TryCoveredWall(IReadOnlyList<OpeningNote> marks, Choice[] current, int index)
        {
            var mark = marks[index];
            var area = mark.Hole.Expand(38 * paper);
            if (!coveredWalls.Any(area.Intersects)) return;
            if (printed == null)
            {
                printed = new OpeningMap(paper);
                printed.grids.AddRange(grids);
                printed.blocks.AddRange(blocks);
                printed.solid.AddRange(solid.Where(b => !coveredWalls.Contains(b)));
                printed.edges.AddRange(edges.Where((e, i) => i >= ProjectedEdges ||
                    !coveredWalls.Any(w => AlongWall(e.From, e.To, w))));
            }
            var neighbours = current.Where((_, j) => j != index).ToList();
            var openings = marks.Where((m, j) => j != index && area.Intersects(m.Hole))
                .Select(m => m.Hole.Expand(0.25 * paper)).ToList();
            var choices = printed.Options(mark, true, wideEnds: true);
            // A nearly vertical leader can disappear into a partition edge.
            // Prefer a distinct slope that also avoids the other openings.
            foreach (var c in choices.OrderBy(c =>
            {
                var (end, bend, _) = c.Route;
                return Math.Abs(end.X - bend.X) < 0.22 * Math.Abs(end.Y - bend.Y);
            }))
            {
                if (openings.Any(b => Crosses(c.Route.End, c.Route.Bend, b)) ||
                    Crosses(c.Route.End, c.Route.Bend, c.Label.Expand(0.21 * paper)) ||
                    neighbours.Any(other => Touch(c, other, 0.21 * paper)) ||
                    printed.AtCut(c) || !Clear(c)) continue;
                current[index] = c with { AboveCoveredWall = true };
                return;
            }
        }

        private bool AlongWall(PlanPoint a, PlanPoint b, PlanBox wall)
        {
            var span = PlanBox.Span(a, b);
            var tolerance = 0.001 * paper;
            var join = Math.Min(wall.Right - wall.Left, wall.Top - wall.Bottom) / 2 + tolerance;
            return span.Top - span.Bottom < tolerance && span.Left >= wall.Left - join && span.Right <= wall.Right + join &&
                       (Math.Abs(a.Y - wall.Bottom) < tolerance || Math.Abs(a.Y - wall.Top) < tolerance) ||
                   span.Right - span.Left < tolerance && span.Bottom >= wall.Bottom - join && span.Top <= wall.Top + join &&
                       (Math.Abs(a.X - wall.Left) < tolerance || Math.Abs(a.X - wall.Right) < tolerance);
        }

        // In a closed bay a leader may have to cross a dimension line.
        // Keep all text, ticks, grids and neighbouring tags clear. The
        // crossing remains visible to Clear and is reported for review.
        private void ProtectText(OpeningNote mark, Choice[] current, int index)
        {
            var area = mark.Hole.Expand(39 * paper);
            var local = dimensionStrokes.Where(area.Intersects).ToList();
            if (local.Count == 0) return;
            foreach (var fine in new[] { false, true })
            foreach (var c in Options(mark, fine, allowCrossing: true))
            {
                var (a, b, _) = c.Route;
                int count = 0;
                foreach (var line in local)
                {
                    bool shelf = line.Intersects(c.Shelf);
                    bool leg = Crosses(a, b, line);
                    if (!shelf && !leg) continue;
                    bool horizontal = line.Right - line.Left > line.Top - line.Bottom;
                    bool parallel = horizontal ? Math.Abs(a.Y - b.Y) < Math.Abs(a.X - b.X) * 0.6
                        : Math.Abs(a.X - b.X) < Math.Abs(a.Y - b.Y) * 0.6;
                    if (++count > 1 || shelf && horizontal || leg && parallel || shelf && leg)
                    {
                        count = 2;
                        break;
                    }
                }
                if (count > 1 || current.Where((_, j) => j != index).Any(other => Touch(c, other, 0.21 * paper))) continue;
                current[index] = c;
                return;
            }
        }

        // A narrow bay between two axes may fit only a vertical shelf.
        // Rotate the local drawing, reusing the same horizontal search
        // and preserving the exact host footprint and fixed neighbours.
        private void TryVertical(OpeningNote mark, Choice[] current, int index)
        {
            foreach (var trial in VerticalOptions(mark with { Original = current[index].Route }))
            {
                if (current.Where((_, j) => j != index).Any(other => Touch(trial, other, 0.21 * paper)) ||
                    !Clear(trial) || AtCut(trial)) continue;
                current[index] = trial;
                return;
            }
        }

        private IEnumerable<Choice> VerticalOptions(OpeningNote mark, IReadOnlyList<PlanBox>? avoid = null, bool keepNear = false)
        {
            static PlanPoint Turn(PlanPoint p) => new(p.Y, -p.X);
            static PlanPoint Back(PlanPoint p) => new(-p.Y, p.X);
            static PlanBox Rotate(PlanBox b) => new(b.Bottom, -b.Right, b.Top, -b.Left);
            static PlanBox Restore(PlanBox b) => new(-b.Top, b.Left, -b.Bottom, b.Right);
            var area = mark.Hole.Expand(39 * paper);
            var rotated = new OpeningMap(paper);
            foreach (var b in blocks) if (b.Intersects(area)) rotated.Block(Rotate(b));
            foreach (var g in grids) if (g.Intersects(area)) rotated.grids.Add(Rotate(g));
            foreach (var b in solid) if (b.Intersects(area)) rotated.Wall(Rotate(b));
            foreach (var e in edges)
                if (Crosses(e.From, e.To, area)) rotated.Edge(Turn(e.From), Turn(e.To));
            var r = mark.Original;
            var note = mark with { Hole = Rotate(mark.Hole), Original = new(Turn(r.End), Turn(r.Bend), Turn(r.Head)) };
            var cuts = avoid?.Select(Rotate).ToList();
            foreach (var fine in new[] { false, true })
            foreach (var c in rotated.Options(note, fine, avoid: cuts, keepNear: keepNear))
            {
                var a = c.Route;
                yield return new Choice(new(Back(a.End), Back(a.Bend), Back(a.Head)),
                    Restore(c.Label), Restore(c.Shelf), c.Cost) { Vertical = true };
            }
        }
    }
}
