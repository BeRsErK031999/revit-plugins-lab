namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    // The print exporter reads dimensions and tags. Keep the occupied
    // areas of notes, room labels and view symbols as well.
    private PlanBox[] annotationAreas = [];

    internal void RememberAnnotations() => annotationAreas = occupied.ToArray();

    private (int Start, int End) floorEdges;
    internal void RecordFloorEdges(Action read)
    {
        int start = boundaries.Count;
        read();
        floorEdges = (start, boundaries.Count);
    }

    // A floor outline can follow a low wall hidden under the finished
    // floor. Only in that footprint use the exported edges instead of
    // the floor sketch. Keep family geometry, lines and grids reserved.
    internal sealed class ModelPrint(double scale)
    {
        internal readonly PlanLayout Edges = new(scale);
        internal readonly HashSet<PlanBox> Covered = [];
        internal readonly HashSet<PlanBox> LowWalls = [];
    }

    // One exported annotation in view coordinates. Keep the actual sloping
    // strokes, including the two halves of each diagonal tick.
    public sealed class RowInk(double paper)
    {
        private readonly record struct Stroke(PlanPoint A, PlanPoint B, bool Tick);
        private readonly List<Stroke> lines = [];
        private readonly List<PlanBox> labels = [];
        private readonly List<PlanPoint> anchors = [];
        private PlanBox? bounds;

        private void Include(PlanBox next) => bounds = bounds is { } b
            ? new(Math.Min(b.Left, next.Left), Math.Min(b.Bottom, next.Bottom),
                Math.Max(b.Right, next.Right), Math.Max(b.Top, next.Top))
            : next;

        public void Line(PlanPoint a, PlanPoint b, bool dimension = true)
        {
            double x = Math.Abs(a.X - b.X) / paper, y = Math.Abs(a.Y - b.Y) / paper;
            lines.Add(new(a, b, dimension && x is > 0.1 and < 1.1 && Math.Abs(x - y) < 0.02));
            Include(PlanBox.Span(a, b));
        }

        public void Label(PlanPoint p, double width, double size, bool horizontal)
        {
            double half = width / 2;
            var box = horizontal
                ? new PlanBox(p.X - half, p.Y + 0.2 * size, p.X + half, p.Y + 1.34 * size)
                : new PlanBox(p.X - 1.34 * size, p.Y - half, p.X - 0.2 * size, p.Y + half);
            anchors.Add(p);
            labels.Add(box);
            Include(box);
        }

        private bool Near(RowInk other) => bounds is { } b && other.bounds is { } o &&
            b.Expand(paper).Intersects(o);

        private bool Touch(Stroke a, Stroke b, double extra)
        {
            double gap = (0.1 + (a.Tick ? 0.15 : 0) + (b.Tick ? 0.15 : 0) + extra) * paper;
            return OpeningMap.Close(a.A, a.B, b.A, b.B, gap) ||
                Side(a.A, a.B, b.A) * Side(a.A, a.B, b.B) < 0 &&
                Side(b.A, b.B, a.A) * Side(b.A, b.B, a.B) < 0;
        }

        // A witness must actually cross the printed frame on the way
        // to the row. A tick, shelf or an invisible grip is not a witness.
        public double? WitnessEnd(double station, double axis, PlanBox frame)
        {
            if (station <= frame.Left || station >= frame.Right || axis <= frame.Top) return null;
            foreach (var s in lines)
            {
                if (Math.Abs(s.A.X - station) > 0.01 * paper || Math.Abs(s.B.X - station) > 0.01 * paper ||
                    Math.Max(s.A.Y, s.B.Y) < axis - 0.01 * paper) continue;
                double from = Math.Min(s.A.Y, s.B.Y);
                if (from < frame.Bottom) return from;
            }
            return null;
        }

        internal void OpeningLabel(PlanPoint head, string number)
        {
            var box = ShelfText(number, paper).Shift(head.X, head.Y);
            labels.Add(box);
            anchors.Add(head);
            Include(box);
        }

        internal bool MatchesFrame(PlanBox frame) => lines.Count >= 4 && bounds is { } b &&
            Math.Abs(b.Left - frame.Left) < 0.01 * paper && Math.Abs(b.Right - frame.Right) < 0.01 * paper &&
            Math.Abs(b.Bottom - frame.Bottom) < 0.01 * paper && Math.Abs(b.Top - frame.Top) < 0.01 * paper;

        public static RowInk Frame(double paper, PlanPoint origin)
        {
            var result = new RowInk(paper);
            var box = ElevationFrame(paper).Shift(origin.X, origin.Y);
            result.labels.Add(box);
            result.anchors.Add(origin);
            result.Include(box);
            return result;
        }

        public bool AtTick(RowInk other) => Near(other) &&
            lines.Any(a => other.lines.Any(b => (a.Tick || b.Tick) && Touch(a, b, 0)));

        private bool Middle(Stroke a, Stroke b)
        {
            // A pre-existing crossing in the open part of both spans
            // may slide along the span, never across its ticks.
            bool Inside(double p, double start, double end) =>
                Math.Min(start, end) + 1.25 * paper < p && p < Math.Max(start, end) - 1.25 * paper;
            bool Cross(Stroke x, Stroke y) =>
                Math.Abs(x.A.Y - x.B.Y) < 1e-7 && Math.Abs(y.A.X - y.B.X) < 1e-7 &&
                Inside(y.A.X, x.A.X, x.B.X) && Inside(x.A.Y, y.A.Y, y.B.Y);
            return Cross(a, b) || Cross(b, a);
        }

        public bool ClearOf(RowInk other, double extra = 0.15, RowInk? original = null)
        {
            if (!Near(other)) return true;
            bool Cuts(Stroke s, PlanBox b) => Crosses(s.A, s.B, b.Expand((s.Tick ? 0.25 : 0.1) * paper));
            return !lines.Any(a => other.lines.Any(b => Touch(a, b, extra) &&
                    !(Middle(a, b) && original?.lines.Any(s => Middle(s, b)) == true)) || other.labels.Any(b => Cuts(a, b))) &&
                !labels.Any(a => other.lines.Any(b => Cuts(b, a)) || other.labels.Any(a.Expand(0.1 * paper).Intersects));
        }

        // Revit can suppress the leader of a number placed almost
        // directly under its segment. The shelf must reach the text,
        // not just share a coordinate with a distant dimension line.
        public bool HasShelf(PlanPoint head, bool horizontal)
        {
            double Along(PlanPoint p) => horizontal ? p.X : p.Y;
            double Across(PlanPoint p) => horizontal ? p.Y : p.X;
            bool Level(PlanPoint p) => Math.Abs(Across(p) - Across(head)) < 0.01 * paper;
            return lines.Any(s => !s.Tick && Level(s.A) && Level(s.B) &&
                Math.Min(Along(s.A), Along(s.B)) < Along(head) - 0.5 * paper &&
                Math.Max(Along(s.A), Along(s.B)) > Along(head) + 0.5 * paper);
        }

        // A label beyond a tick needs an unbroken printed line from
        // that tick to the number. Revit may split it at the leader bend.
        public bool ReachesNumber(bool horizontal, double axis, double station, double number)
        {
            double Along(PlanPoint p) => horizontal ? p.X : p.Y;
            bool Level(PlanPoint p) => Math.Abs((horizontal ? p.Y : p.X) - axis) < 0.01 * paper;
            var from = Math.Min(station, number);
            var to = Math.Max(station, number);
            foreach (var span in lines.Where(s => !s.Tick && Level(s.A) && Level(s.B))
                .Select(s => (Start: Math.Min(Along(s.A), Along(s.B)), End: Math.Max(Along(s.A), Along(s.B))))
                .OrderBy(x => x.Start))
            {
                if (span.Start > from + 0.01 * paper) break;
                from = Math.Max(from, span.End);
                if (from >= to - 0.01 * paper) return true;
            }
            return false;
        }

        internal bool ClearsAnnotations(PlanLayout layout) =>
            layout.annotationAreas.All(b => !labels.Any(b.Intersects) &&
                !lines.Any(s => Crosses(s.A, s.B, b.Expand((s.Tick ? 0.25 : 0.1) * paper))));

        internal bool HasNumbers(int count) => lines.Count > 0 && labels.Count == count;

        // A shelf can also hit a number belonging to the very same chain.
        // Keep the gap above its own baseline free of other strokes.
        public bool ClearNumbers()
        {
            for (int i = 0; i < labels.Count; i++)
            {
                var box = labels[i].Expand(0.04 * paper);
                if (lines.Any(s => Crosses(s.A, s.B, box.Expand((s.Tick ? 0.2 : 0.05) * paper)))) return false;
                for (int j = 0; j < i; j++)
                    if (box.Intersects(labels[j])) return false;
            }
            return true;
        }

        internal bool FitsModel(PlanLayout layout, ModelPrint? print = null, double clearance = 0.04) => labels.All(b =>
        {
            var box = b.Expand(clearance * paper);
            if (layout.OverGrid(box) || layout.OverInk(box) || print?.Edges.OverInk(box.Expand(0.1 * paper)) == true)
                return false;
            bool covered = print != null && print.Covered.Any(box.Intersects);
            if (layout.model.Any(m => box.Intersects(m) && (!covered || !print!.LowWalls.Contains(m)))) return false;
            for (int i = 0; i < layout.boundaries.Count; i++)
            {
                if (covered && i >= layout.floorEdges.Start && i < layout.floorEdges.End) continue;
                var s = layout.boundaries[i];
                if (Crosses(s.From, s.To, box)) return false;
            }
            return true;
        });

        // With the axis fixed, keep checking the entire new label and
        // any redrawn strokes. Unchanged witnesses may already cross rows.
        public RowInk ChangesFrom(RowInk original)
        {
            var result = new RowInk(paper);
            foreach (var s in lines)
                if (!original.lines.Contains(s) && !original.lines.Contains(new(s.B, s.A, s.Tick)))
                    result.Line(s.A, s.B, s.Tick);
            for (int i = 0; i < labels.Count; i++)
            {
                if (original.labels.Contains(labels[i])) continue;
                result.labels.Add(labels[i]);
                result.anchors.Add(anchors[i]);
                result.Include(labels[i]);
            }
            return result;
        }

        public RowInk Shift(bool horizontal, double distance, double? shelf = null, double shelfShift = 0)
        {
            var result = new RowInk(paper);
            double Delta(PlanPoint p) => shelf.HasValue &&
                Math.Abs((horizontal ? p.Y : p.X) - shelf.Value) < 0.01 * paper ? shelfShift : distance;
            PlanPoint Move(PlanPoint p) => horizontal ? p.Shift(0, Delta(p)) : p.Shift(Delta(p), 0);
            for (int i = 0; i < labels.Count; i++)
            {
                var d = Delta(anchors[i]);
                var box = labels[i].Shift(horizontal ? 0 : d, horizontal ? d : 0);
                result.anchors.Add(Move(anchors[i]));
                result.labels.Add(box);
                result.Include(box);
            }
            foreach (var s in lines) result.Line(Move(s.A), Move(s.B), s.Tick);
            return result;
        }
    }
}
