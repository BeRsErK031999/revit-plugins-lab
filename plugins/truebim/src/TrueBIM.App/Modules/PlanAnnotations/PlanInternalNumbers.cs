namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    // Dimension.TextPosition is the centre of the text shelf, not the
    // centre of the printed digits. The 2D exporter reports the shelf,
    // the actual advance of the glyphs and the height of the font.
    public sealed class InternalNumbers(PlanLayout layout, double paper)
    {
        private readonly List<(long Row, PlanPoint A, PlanPoint B)> strokes = [];
        private readonly List<(long Row, PlanPoint Point, PlanBox Box)> numbers = [];
        private readonly List<(PlanBox Box, PlanBox Leader)> changes = [];

        internal void Reserve()
        {
            foreach (var (box, leader) in changes)
            {
                layout.ReserveNumber(box.Expand(0.35 * paper));
                layout.Dimension(leader.Expand(0.18 * paper));
            }
        }

        public void Stroke(long row, PlanPoint a, PlanPoint b) => strokes.Add((row, a, b));

        public void Text(long row, PlanPoint p, double width, double size, bool horizontal)
        {
            double half = width / 2;
            var box = horizontal
                ? new PlanBox(p.X - half, p.Y + 0.2 * size, p.X + half, p.Y + 1.34 * size)
                : new PlanBox(p.X - 1.34 * size, p.Y - half, p.X - 0.2 * size, p.Y + half);
            numbers.Add((row, p, box));
        }

        public PlanPoint? Refit(long row, PlanPoint origin, PlanPoint anchor, bool horizontal, double length)
        {
            double Along(PlanPoint p) => horizontal ? p.X : p.Y;
            double Across(PlanPoint p) => horizontal ? p.Y : p.X;
            double Distance(PlanPoint p) => Math.Abs(p.X - anchor.X) + Math.Abs(p.Y - anchor.Y);
            int index = numbers.FindIndex(n => n.Row == row && Distance(n.Point) < 0.1 * paper);
            if (index < 0) return null;
            var old = numbers[index].Box;
            var ink = old.Expand(0.04 * paper);
            if (!strokes.Any(s => s.Row != row && Crosses(s.A, s.B, ink))) return null;

            // Limit the search to this neighbourhood. Include strokes from
            // this very row too, except the old shelf which moves with us.
            var area = old.Expand(12 * paper);
            var nearby = strokes.Where(s => Crosses(s.A, s.B, area) &&
                !(s.Row == row && Math.Abs(Across(s.A) - Across(anchor)) < 0.01 * paper &&
                  Math.Abs(Across(s.B) - Across(anchor)) < 0.01 * paper &&
                  Math.Abs(Along(s.A) + Along(s.B) - 2 * Along(anchor)) <= paper)).ToList();
            double half = (horizontal ? old.Right - old.Left : old.Top - old.Bottom) / 2;
            double side = Along(anchor) - Along(origin);
            bool inside = Math.Abs(side) < length / 2;
            for (int step = 1; step <= 40; step++)
            for (int across = 0; across <= Math.Min(24, step); across++)
            foreach (int i in new[] { 1, -1 })
            foreach (int j in new[] { 1, -1 })
            {
                if (across == 0 && j < 0 || across == step && i < 0) continue;
                double du = i * (step - across) * 0.25 * paper, dv = j * across * 0.25 * paper;
                double along = side + du;
                // Keep an inline number between its ticks and an outside
                // number beyond the original end, on the same side.
                if (inside && length > 2 * half && Math.Abs(along) + half > length / 2 ||
                    !inside && along * Math.Sign(side) < length / 2 + half + 0.1 * paper) continue;
                var point = anchor.Shift(horizontal ? du : dv, horizontal ? dv : du);
                var box = old.Shift(point.X - anchor.X, point.Y - anchor.Y);
                var test = box.Expand(0.14 * paper);
                if (nearby.Any(s => Crosses(s.A, s.B, test)) ||
                    layout.GridClearance?.HitsGrid(test) == true || layout.tagGrids.Any(test.Intersects) ||
                    layout.model.Any(test.Intersects) || layout.OverInk(test) ||
                    layout.boundaries.Any(s => Crosses(s.From, s.To, test)) ||
                    layout.leaders.Any(s => Crosses(s.From, s.To, test)) ||
                    layout.occupied.Any(b => !layout.dimensionLabels.Contains(b) && b.Intersects(test))) continue;
                var shelf = PlanBox.Around(point, horizontal ? 2 * half : 0, horizontal ? 0 : 2 * half)
                    .Expand(0.12 * paper);
                if (numbers.Where((_, k) => k != index).Any(n => test.Intersects(n.Box) ||
                    shelf.Intersects(n.Box) || Crosses(origin, point, n.Box.Expand(0.12 * paper)))) continue;
                numbers[index] = (row, point, box);
                changes.Add((box, PlanBox.Span(origin, point)));
                Stroke(row, origin, point);
                Stroke(row, new(shelf.Left, shelf.Bottom), new(shelf.Right, shelf.Top));
                return point;
            }
            return null;
        }
    }
}
