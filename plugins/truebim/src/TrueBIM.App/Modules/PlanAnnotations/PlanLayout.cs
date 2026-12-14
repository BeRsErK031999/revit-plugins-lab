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

    public static PlanBox Around(PlanPoint center, double width, double height) =>
        new(center.X - width / 2, center.Y - height / 2, center.X + width / 2, center.Y + height / 2);
}

public sealed class PlanLayout(double paper)
{
    private readonly List<PlanBox> occupied = [];

    public void Reserve(PlanBox box) => occupied.Add(box);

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
        foreach (var offset in Candidates(onHost))
        {
            var point = origin.Shift((vertical ? offset.Y : offset.X) * paper,
                (vertical ? offset.X : offset.Y) * paper);
            var box = PlanBox.Around(point, (width + 1) * paper, (height + 1) * paper);
            if (!occupied.Any(box.Intersects) && allowed(point)) return point;
        }
        return null;
    }

    private static IEnumerable<PlanPoint> Candidates(bool onHost)
    {
        if (onHost) yield return new(0, 0);
        foreach (var distance in new[] { 6, 10, 15, 21, 28 })
        {
            foreach (var sign in new[] { 1, -1 })
            {
                yield return new(0, sign * distance);
                yield return new(distance, sign * distance);
                yield return new(-distance, sign * distance);
                yield return new(sign * distance, 0);
            }
        }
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
