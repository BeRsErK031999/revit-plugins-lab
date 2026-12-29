using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    // At 1:100 the gap below a lining can be too narrow for the
    // number, the rule and both stroke margins on the same side.
    public bool TightLining(double start, double end, double face, double opposite) =>
        grids.Any(g =>
        {
            if (g.Right - g.Left <= g.Top - g.Bottom || g.Left >= end || g.Right <= start) return false;
            var axis = (g.Top + g.Bottom) / 2;
            return (axis - face) * (axis - opposite) < 0 && Math.Abs(axis - face) <= 3.45 * paper;
        });

    // At the fold, leave the short transverse dimension and its tick
    // outside the return. When the regular section would almost touch
    // that tick, leave space for the two-digit thickness as well.
    public static double FoldSection(double distance, double paper)
    {
        var regular = 10.5 * paper;
        return regular - distance >= 1.5 * paper ? regular : distance + 4.5 * paper;
    }

    // A witness extending down past the opening would block both shelves.
    internal bool AboveShelves { get; set; }
}

internal sealed partial class PlanDimensions
{
    // A row of openings in the lining opposite a door may be squeezed
    // between the cut and a parallel grid. Use the clear end of the bay
    // for the shelves and the door end for the depth dimension.
    private sealed record OpeningBay(Run Jamb, Run Side, Run Lining, int Direction);
    private readonly List<OpeningBay> openingBays = [];

    private void IndexOpeningBays()
    {
        if (settings.SelectionOnly || !checkShelves || supports.Count == 0) return;
        foreach (var sheet in runs.Where(r => r.Horizontal && sides.ContainsKey(r.Wall.Id) &&
            wallOpenings.ContainsKey(r.Wall.Id) && PlanLayout.IsSheetFacing(r.Wall.Name, r.Wall.Width * 304.8)))
        {
            foreach (var jamb in runs.Where(r => !r.Horizontal && mainWalls.Contains(r.Wall.Id) &&
                sides.ContainsKey(r.Wall.Id) && r.Wall.Width <= plan.Paper &&
                (Coincident(r.Axis, sheet.Max) || Coincident(r.Axis, sheet.Min)) &&
                Math.Min(Math.Abs(r.Min - sheet.Axis), Math.Abs(r.Max - sheet.Axis)) <= sheet.Wall.Width + Tolerance))
            {
                var direction = Coincident(jamb.Axis, sheet.Max) ? 1 : -1;
                var origin = Math.Abs(jamb.Min - sheet.Axis) < Math.Abs(jamb.Max - sheet.Axis) ? jamb.Max : jamb.Min;
                var side = runs.Where(r => r.Horizontal && r.Wall.GetTypeId() == jamb.Wall.GetTypeId() &&
                    sides.ContainsKey(r.Wall.Id) && Coincident(r.Axis, origin) &&
                    Coincident(RunEnd(r, direction), jamb.Axis)).Take(2).ToList();
                if (side.Count != 1 || !plan.Layout.TightLining(sheet.Min, sheet.Max,
                    OuterFace(sheet, Math.Sign(origin - sheet.Axis)).Station.Value, origin)) continue;
                var faces = PlanLayout.DistinctStations(byWall[jamb.Wall.Id].Where(f =>
                    !f.Horizontal && OnFace(f, jamb.Axis)), f => f.Station.Value);
                if (faces.Count != 4 || faces[1].Face.FaceNormal.DotProduct(View.UpDirection) < 0.99999 ||
                    faces[2].Face.FaceNormal.DotProduct(View.UpDirection) > -0.99999) continue;
                openingBays.Add(new(jamb, side[0], sheet, direction));
            }
        }
    }
}
