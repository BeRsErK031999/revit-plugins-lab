using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    // Work along the jamb, independently of the position of its axis
    // across the wall. Only one end may meet the sill.
    public static int SillEnd(double min, double max, double low, double high)
    {
        const double tolerance = 0.5 / 304.8;
        bool Meets(double x) => x >= low - tolerance && x <= high + tolerance;
        return Meets(min) == Meets(max) ? 0 : Meets(max) ? 1 : -1;
    }

    // Both doors can keep their regular rows if there is one row
    // spacing on the room side of each finished wall face.
    public static bool TightDoorPair(double jamb, double opposite, int side, double spacing)
    {
        const double tolerance = 0.5 / 304.8;
        var clear = (opposite - jamb) * side;
        return clear > tolerance && clear < 2 * spacing - tolerance;
    }
}

internal sealed partial class PlanDimensions
{
    private readonly Dictionary<ElementId, int> sillDoorSides = [];
    private readonly HashSet<ElementId> afterSillDoors = [];
    private readonly List<Action> afterSillSections = [];

    // The jamb opposite a sill can have a short return at the door.
    // Keep this section on both faces of the return before the opening
    // shelves occupy the only space for the two numbers.
    private void SillReturns()
    {
        foreach (var jamb in runs.Where(r => afterSillDoors.Contains(r.Wall.Id)))
        foreach (var run in runs.Where(r => r.Horizontal != jamb.Horizontal &&
            mainWalls.Contains(r.Wall.Id) && sides.ContainsKey(r.Wall.Id) &&
            !measuredWalls.Contains(r.Wall.Id) && r.Max - r.Min < FacadeDepth &&
            jamb.Axis >= r.Min - Tolerance && jamb.Axis <= r.Max + Tolerance &&
            Math.Min(Math.Abs(jamb.Min - r.Axis), Math.Abs(jamb.Max - r.Axis)) <= r.Wall.Width + Tolerance))
        {
            var pair = sides[run.Wall.Id];
            var horizontal = !run.Horizontal;
            var cross = jamb.Axis;
            var opposite = OppositeReturn(run, cross, jamb);
            if (opposite == null) continue;
            // The joined solid can extend beyond the end of the wall's
            // location curve. Test the actual trimmed faces on both sides.
            var sections = new[] { 0, 0.25, -0.25, 0.5, -0.5, 0.75, -0.75, 1, -1 }
                .Select(d => cross + d * plan.Paper)
                .Where(x => OnFace(pair.Left, x) && OnFace(pair.Right, x) &&
                    !plan.Layout.OverGrid(PlanBox.Span(plan.Project(At(pair.Left.Station.Value, x, horizontal)),
                        plan.Project(At(pair.Right.Station.Value, x, horizontal))).Expand(0.18 * plan.Paper)))
                .ToList();
            if (sections.Count == 0) continue;
            int before = plan.Issues.Count;
            if (Create([pair.Left.Station, pair.Right.Station, opposite], horizontal, cross,
                $"Глубина у проёма · стена {run.Wall.Id}", cross, sections: sections, fixedSection: true))
                measuredWalls.Add(run.Wall.Id);
            else plan.Issues.RemoveRange(before, plan.Issues.Count - before);
        }
    }

    // Two close parallel doorways share a narrow room. One jamb meets
    // the end of a sill and starts on a short return at the shaft.
    // The opposite door can use the outside of its wall instead.
    private void IndexSillDoors()
    {
        if (settings.SelectionOnly || supports.Count == 0) return;
        var walls = runs.Where(r => mainWalls.Contains(r.Wall.Id) && sides.ContainsKey(r.Wall.Id)).ToList();
        bool HasDoor(Run r)
        {
            var axis = r.Horizontal ? View.RightDirection : View.UpDirection;
            var cut = PlanLayout.DistinctStations(byWall[r.Wall.Id].Where(f =>
                f.Horizontal == r.Horizontal && OnFace(f, r.Axis)), f => f.Station.Value);
            return cut.Count == 4 && cut[1].Face.FaceNormal.DotProduct(axis) > 0.99999 &&
                cut[2].Face.FaceNormal.DotProduct(axis) < -0.99999;
        }
        var doors = walls.Where(r => r.Max - r.Min <= 2 * FacadeDepth &&
            !corridorCuts.Contains(r.Wall.Id) && !wallOpenings.ContainsKey(r.Wall.Id) && HasDoor(r)).ToList();
        foreach (var sill in plan.Visible.OfType<FamilyInstance>().Where(f =>
            PlanContext.CategoryOf(f) == BuiltInCategory.OST_Windows &&
            PlanLayout.MatchesFilter(f.Symbol.FamilyName, "подокон")))
        {
            if (sill.get_BoundingBox(null) is not { } box || box.Max.Z < View.GenLevel.ProjectElevation - Tolerance ||
                box.Min.Z > cutHeight || plan.Bounds(sill) is not { } bounds) continue;
            foreach (var jamb in doors)
            {
                var low = jamb.Horizontal ? bounds.Left : bounds.Bottom;
                var high = jamb.Horizontal ? bounds.Right : bounds.Top;
                var start = jamb.Horizontal ? bounds.Bottom : bounds.Left;
                var end = jamb.Horizontal ? bounds.Top : bounds.Right;
                if (end - start < FacadeDepth || high - low >= FacadeDepth) continue;
                var sign = PlanLayout.SillEnd(jamb.Min, jamb.Max, low, high);
                if (sign == 0) continue;
                var side = (start + end) / 2 > jamb.Axis ? -1 : 1;
                var pair = sides[jamb.Wall.Id];
                var tip = side < 0 ? start : end;
                if (tip < pair.Left.Station.Value - Tolerance || tip > pair.Right.Station.Value + Tolerance) continue;
                if (!walls.Any(r => r.Horizontal != jamb.Horizontal && r.Max - r.Min < FacadeDepth &&
                    Coincident(OuterFace(r, sign).Station.Value, RunEnd(jamb, -sign)) &&
                    Coincident(RunEnd(r, side), OuterFace(jamb, side).Station.Value))) continue;
                var neighbours = doors.Where(r => r.Horizontal == jamb.Horizontal &&
                    (r.Axis - jamb.Axis) * side > Tolerance && Math.Abs(r.Axis - jamb.Axis) < 2 * Offset &&
                    Math.Min(jamb.Max, r.Max) - Math.Max(jamb.Min, r.Min) > FacadeDepth).ToList();
                if (neighbours.Count != 1 || !PlanLayout.TightDoorPair(
                    OuterFace(jamb, side).Station.Value, OuterFace(neighbours[0], -side).Station.Value, side, Step)) continue;
                sillDoorSides[jamb.Wall.Id] = side;
                afterSillDoors.Add(neighbours[0].Wall.Id);
            }
        }
    }
}
