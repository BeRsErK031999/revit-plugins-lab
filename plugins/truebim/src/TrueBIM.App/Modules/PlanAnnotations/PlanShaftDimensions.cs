using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    // An opening in a sheet enclosure is often framed by equal masonry
    // ribs. Continue the row up to the face of the concrete at the end.
    private bool ShaftRibs(Run sheet, Station left, Station right)
    {
        if (!wallOpenings.TryGetValue(sheet.Wall.Id, out var holes) || holes.Count != 1) return false;
        var ribs = runs.Where(r => r.Horizontal != sheet.Horizontal && mainWalls.Contains(r.Wall.Id) &&
                sides.ContainsKey(r.Wall.Id) && r.Max - r.Min < FacadeDepth &&
                Math.Min(Math.Abs(r.Min - sheet.Axis), Math.Abs(r.Max - sheet.Axis)) <= sheet.Wall.Width + Tolerance &&
                sides[r.Wall.Id].Left.Station.Value > sheet.Min + Tolerance &&
                sides[r.Wall.Id].Right.Station.Value < sheet.Max - Tolerance)
            .OrderBy(r => r.Axis).ToList();
        if (ribs.Count < 3 || ribs.Any(r => r.Wall.GetTypeId() != ribs[0].Wall.GetTypeId() ||
            Math.Abs(r.Min - ribs[0].Min) > Tolerance || Math.Abs(r.Max - ribs[0].Max) > Tolerance)) return false;
        var faces = ribs.Select(r => sides[r.Wall.Id]).ToList();
        if (!PlanLayout.RibbedOpening(faces.Select(p => (p.Left.Station.Value, p.Right.Station.Value)).ToList(),
            left.Value, right.Value)) return false;

        var contact = supports.Where(s => s.Horizontal == sheet.Horizontal &&
            Math.Abs(s.Station.Value - (s.Normal < 0 ? sheet.Max : sheet.Min)) <= Tolerance &&
            Math.Min(s.High, ribs[0].Max) - Math.Max(s.Low, ribs[0].Min) > Tolerance)
            .OrderBy(s => Math.Min(Math.Abs(s.Station.Value - left.Value),
                Math.Abs(s.Station.Value - right.Value))).FirstOrDefault();
        if (contact == null) return false;
        bool forward = contact.Normal < 0;
        var row = faces.Select(f => forward ? f.Right.Station : f.Left.Station).ToList();
        row.Add(forward ? faces[0].Left.Station : faces.Last().Right.Station);
        row.Add(contact.Station);
        var jamb = forward ? left : right;
        var side = (ribs[0].Min + ribs[0].Max) / 2 > sheet.Axis ? -1 : 1;
        var axis = sheet.Axis + side * (sheet.Wall.Width / 2 + 4 * plan.Paper);
        if (!OpeningRow(sheet, holes[0], jamb.Value, row, axis,
            $"Отверстие и стенки шахты · ID {holes[0].Instance.Id}", jamb, keepSide: true)) return false;
        foreach (var rib in ribs) measuredWalls.Add(rib.Wall.Id);
        return true;
    }

    // Use the outside faces of a closed rectangular shaft next to a
    // lined partition. Internal dividers are not part of its clear gap.
    private void ClosedShafts()
    {
        var walls = runs.Where(r => mainWalls.Contains(r.Wall.Id) && sides.ContainsKey(r.Wall.Id) &&
            !perimeterWalls.Contains(r.Wall.Id) && !withOpenings.Contains(r.Wall.Id)).ToList();
        var linings = runs.Where(r => sides.ContainsKey(r.Wall.Id) && PlanLayout.IsFinishLayer(r.Wall.Name) &&
            PlanLayout.MatchesFilter(r.Wall.Name, "звукоизоляц|акустич|acoustic")).ToList();
        if (linings.Count == 0) return;
        foreach (var front in walls.Where(r => r.Max - r.Min > FacadeDepth))
        {
            var back = walls.FirstOrDefault(r => r.Horizontal == front.Horizontal && r.Axis < front.Axis &&
                front.Axis - r.Axis < FacadeDepth && Math.Abs(r.Min - front.Min) <= Tolerance &&
                Math.Abs(r.Max - front.Max) <= Tolerance && r.Wall.GetTypeId() == front.Wall.GetTypeId());
            if (back == null) continue;
            Run? End(double at) => walls.FirstOrDefault(r => r.Horizontal != front.Horizontal &&
                r.Wall.GetTypeId() == front.Wall.GetTypeId() && Math.Abs(r.Axis - at) <= Tolerance &&
                Math.Abs(r.Min - back.Axis) <= Tolerance && Math.Abs(r.Max - front.Axis) <= Tolerance);
            var first = End(front.Min);
            var last = End(front.Max);
            if (first == null || last == null) continue;
            var a = sides[first.Wall.Id].Left.Station;
            var b = sides[last.Wall.Id].Right.Station;
            var mid = (back.Axis + front.Axis) / 2;
            var adjacent = walls.Where(r => r.Horizontal != front.Horizontal && r.Min < back.Axis &&
                    r.Max > front.Axis && (r.Axis < a.Value || r.Axis > b.Value))
                .OrderBy(r => Math.Min(Math.Abs(r.Axis - a.Value), Math.Abs(r.Axis - b.Value))).FirstOrDefault();
            if (adjacent == null) continue;
            var pair = sides[adjacent.Wall.Id];
            bool low = adjacent.Axis < a.Value;
            var seam = low ? pair.Left.Station : pair.Right.Station;
            var clear = low ? a.Value - pair.Right.Station.Value : pair.Left.Station.Value - b.Value;
            if (clear <= Tolerance || clear >= b.Value - a.Value || !OnFace(pair.Left, mid) || !OnFace(pair.Right, mid))
                continue;
            var lining = linings.FirstOrDefault(r => r.Horizontal == adjacent.Horizontal && r.Min < mid && r.Max > mid &&
                Math.Abs((low ? sides[r.Wall.Id].Right : sides[r.Wall.Id].Left).Station.Value - seam.Value) <= Tolerance);
            if (lining == null) continue;
            var outer = low ? sides[lining.Wall.Id].Left : sides[lining.Wall.Id].Right;
            if (!OnFace(outer, mid)) continue;
            if (Create([a, b, pair.Left.Station, pair.Right.Station, outer.Station], front.Horizontal,
                front.Axis + front.Wall.Width / 2 + 3 * plan.Paper, $"Шахта и слои перегородки · стена {front.Wall.Id}", mid))
            {
                measuredWalls.Add(first.Wall.Id);
                measuredWalls.Add(last.Wall.Id);
                measuredWalls.Add(adjacent.Wall.Id);
            }
        }
    }
}
