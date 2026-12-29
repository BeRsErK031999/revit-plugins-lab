namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    public sealed partial class OpeningMap
    {
        // A wide family shelf extends behind its elbow. Check both ends of
        // the printed bar after the other marks have found their final places.
        private void SpaceFromAxes(IReadOnlyList<OpeningNote> marks, Choice[] current)
        {
            for (int i = 0; i < current.Length; ++i)
            {
                var old = current[i];
                var note = marks[i];
                if (old.Vertical || old.ThroughGap || note.Half <= 5 * paper) continue;
                var r = old.Route;
                var line = old.Shelf.Expand(-.046 * paper);
                var side = Math.Sign(r.Head.X - r.Bend.X);
                bool Try(double dx, double dy, double elbow)
                {
                    var route = new OpeningLeader(r.End, r.Bend.Shift(elbow, dy), r.Head.Shift(dx, dy));
                    if (side * (route.Head.X - route.Bend.X) < Label(note).Right + .25 * paper) return false;
                    var c = Original(note with { Original = route });
                    var bar = c.Shelf.Expand(-.046 * paper);
                    if (!Clear(c) || AtCut(c) || note.Hole.Expand(.25 * paper).Intersects(bar) ||
                        Crosses(route.End, route.Bend, c.Label.Expand(.18 * paper)) ||
                        !Room(route, new(bar.Right, bar.Top), ink, .205 * paper, new(bar.Left, bar.Bottom))) return false;

                    for (int j = 0; j < current.Length; ++j)
                    {
                        if (j == i) continue;
                        var other = current[j];
                        var cut = marks[j].Hole.Expand(.25 * paper);
                        if (cut.Intersects(bar) || cut.Intersects(c.Label) || Crosses(route.End, route.Bend, cut) ||
                            Touch(c, other, .205 * paper) || c.Label.Expand(.2 * paper).Intersects(other.Label) ||
                            NearNumber(c, other, .35 * paper) || NearNumber(other, c, .35 * paper)) return false;
                    }
                    current[i] = c;
                    return true;
                }

                foreach (var grid in grids)
                {
                    // The grid already includes 0.07 mm on either side.
                    if (!grid.Expand(.135 * paper).Intersects(line)) continue;
                    if (grid.Top - grid.Bottom > grid.Right - grid.Left)
                    {
                        var x = (grid.Left + grid.Right) / 2;
                        if (x >= line.Left && x <= line.Right) continue;
                        if (Try(Math.Sign(r.Head.X - x) * .25 * paper, 0, 0)) break;
                        continue;
                    }

                    // A parallel grid may run through an untagged opening.
                    // Centre the bar between the last visible edge and the
                    // tagged cut. Pull the elbow back to clear the next cut.
                    var axis = (grid.Bottom + grid.Top) / 2;
                    var sign = Math.Sign(r.Head.Y - axis);
                    var y = sign > 0 ? note.Hole.Bottom : note.Hole.Top;
                    if ((y - axis) * sign <= .5 * paper || Math.Abs(y - axis) > 2 * paper) continue;
                    var span = edges.Where(e => Math.Max(e.From.X, e.To.X) >= line.Left &&
                            Math.Min(e.From.X, e.To.X) <= line.Right && Math.Abs(e.From.Y - e.To.Y) < .001 * paper &&
                            (e.From.Y - axis) * sign > 0 && (y - e.From.Y) * sign > .001 * paper)
                        .Select(e => (y - e.From.Y) * sign).DefaultIfEmpty(0).Min();
                    if (span < .5 * paper) continue;
                    if (Try(side * .1 * paper, y - sign * span / 2 - r.Head.Y, -side * .25 * paper)) break;
                }
            }
        }
    }
}
