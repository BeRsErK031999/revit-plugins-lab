using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    // At a return, the sheet and the masonry may be slightly staggered.
    // The masonry must reach both the sheet and the facing concrete.
    public static bool SheetRecess(PlanBox sheet, PlanBox end, double concrete, double normal,
        double low, double high)
    {
        const double t = 0.5 / 304.8;
        var edge = Math.Abs(sheet.Left - end.Right) <= t ? sheet.Left :
            Math.Abs(sheet.Right - end.Left) <= t ? sheet.Right : double.NaN;
        if (!(edge >= low - t && edge <= high + t) ||
            Math.Min(high, sheet.Right) - Math.Max(low, sheet.Left) <= t ||
            Math.Min(end.Top, sheet.Top) - Math.Max(end.Bottom, sheet.Bottom) <= t) return false;
        return normal < 0 && Math.Abs(end.Top - concrete) <= t && sheet.Top < concrete - t ||
               normal > 0 && Math.Abs(end.Bottom - concrete) <= t && sheet.Bottom > concrete + t;
    }
}

internal sealed partial class PlanDimensions
{
    // An individually adjustable opening at the edge of a repeated bay
    // can move independently of the adjacent column. Use its own plane
    // only when the two walls repeat together on another level.
    private Station RecessDatum(Run host, Run partition, WallOpening hole, Station edge,
        Station datum, Station opposite, double axis)
    {
        if (datum == edge || hole.InLining || !byWall[partition.Wall.Id].Any(f =>
                f.Horizontal == partition.Horizontal && f.Station.Value > partition.Min + partition.Wall.Width &&
                f.Station.Value < partition.Max - partition.Wall.Width && OnFace(f, partition.Axis)) ||
            hole.Instance.GroupId != ElementId.InvalidElementId ||
            host.Wall.GroupId != partition.Wall.GroupId ||
            Doc.GetElement(host.Wall.GroupId) is not Group group || group.GroupType.Groups.Size < 2 ||
            existing.Contains(Key(new[] { datum.Reference, sides[partition.Wall.Id].Left.Station.Reference,
                sides[partition.Wall.Id].Right.Station.Reference })) ||
            wallOpenings[host.Wall.Id].Count(o => Math.Abs(o.Min - edge.Value) < Tolerance ||
                Math.Abs(o.Max - edge.Value) < Tolerance) != 1) return datum;
        if (!group.GroupType.Groups.Cast<Group>().Any(copy => copy.Id != group.Id && Repeats(copy))) return datum;
        return OpeningPlane(hole.Instance, edge.Value, opposite, host.Horizontal, axis) is { } plane
            ? new Station(edge.Value, plane) : datum;

        bool Repeats(Group copy)
        {
            var members = copy.GetMemberIds().Select(id => Doc.GetElement(id)).OfType<Wall>().ToList();
            return Matches(host.Wall) && Matches(partition.Wall);

            bool Matches(Wall wall) => wall.get_BoundingBox(null) is { } box &&
                members.Any(w => w.LevelId != wall.LevelId && w.GetTypeId() == wall.GetTypeId() &&
                    w.get_BoundingBox(null) is { } other &&
                    PlanLayout.StackedFloors(Projection(box), box.Max.Z, Projection(other), other.Max.Z));
        }
        static PlanBox Projection(BoundingBoxXYZ b) => new(b.Min.X, b.Min.Y, b.Max.X, b.Max.Y);
    }

    // The thin return and the jamb wall make an L. The dimension passes
    // through the solid pier between the corner and the first opening.
    private void ReturnPanels()
    {
        if (settings.SelectionOnly || supports.Count == 0) return;
        var panels = runs.Where(r => sides.ContainsKey(r.Wall.Id) && mainWalls.Contains(r.Wall.Id) &&
            !perimeterWalls.Contains(r.Wall.Id) && r.Wall.Width < 100 / 304.8 &&
            r.Max - r.Min > FacadeDepth).ToList();
        foreach (var jamb in panels.Where(r => withOpenings.Contains(r.Wall.Id) && !measuredWalls.Contains(r.Wall.Id)))
        foreach (var panel in panels.Where(r => r.Horizontal != jamb.Horizontal &&
            r.Wall.GetTypeId() == jamb.Wall.GetTypeId() && !withOpenings.Contains(r.Wall.Id) &&
            (Coincident(r.Min, jamb.Axis) || Coincident(r.Max, jamb.Axis)) &&
            (Coincident(jamb.Min, r.Axis) || Coincident(jamb.Max, r.Axis))))
        {
            var sign = panel.Min < jamb.Axis - Tolerance ? -1 : 1;
            var dir = panel.Axis < (jamb.Min + jamb.Max) / 2 ? 1 : -1;
            var start = OuterFace(panel, dir).Station.Value;
            var stop = byWall[jamb.Wall.Id].Where(f => f.Horizontal == jamb.Horizontal &&
                    (f.Station.Value - start) * dir > Tolerance && OnFace(f, jamb.Axis))
                .OrderBy(f => (f.Station.Value - start) * dir).FirstOrDefault();
            if (stop == null) continue;
            var support = supports.Where(s => s.Horizontal == panel.Horizontal && s.Normal * sign < 0 &&
                Coincident(s.Station.Value, RunEnd(panel, sign)) &&
                s.Low < panel.Axis && s.High > panel.Axis).Take(2).ToList();
            if (support.Count != 1) continue;
            var datum = support[0];
            var pair = sides[jamb.Wall.Id];
            var sections = Enumerable.Range(1, 23).Select(i => start + (stop.Station.Value - start) * i / 24)
                .Where(x => x > datum.Low && x < datum.High && OnFace(pair.Left, x) && OnFace(pair.Right, x)).ToList();
            if (sections.Count == 0) continue;
            var axis = (start + stop.Station.Value) / 2;
            var row = new[] { datum.Station, pair.Left.Station, pair.Right.Station };
            var label = $"Перегородка у поворота от КР · стена {jamb.Wall.Id}";
            var outer = OuterFace(panel, -dir).Station.Value;
            if (TrySection(row, panel.Horizontal, axis, label, sections) ||
                Create(row, panel.Horizontal, outer - dir * 6 * plan.Paper, label, outer, keepSide: true))
                measuredWalls.Add(jamb.Wall.Id);
        }
    }

    private void SheetDepths()
    {
        if (settings.SelectionOnly || supports.Count == 0) return;
        var partitions = runs.Where(r => mainWalls.Contains(r.Wall.Id) && sides.ContainsKey(r.Wall.Id) &&
            r.Max - r.Min < FacadeDepth && !perimeterWalls.Contains(r.Wall.Id)).ToList();
        foreach (var sheet in runs.Where(r => sides.ContainsKey(r.Wall.Id) &&
            r.Max - r.Min > FacadeDepth && PlanLayout.IsSheetFacing(r.Wall.Name, r.Wall.Width * 304.8)))
        {
            var pair = sides[sheet.Wall.Id];
            var band = new PlanBox(sheet.Min, pair.Left.Station.Value, sheet.Max, pair.Right.Station.Value);
            foreach (var end in partitions.Where(r => r.Horizontal != sheet.Horizontal))
            {
                var walls = sides[end.Wall.Id];
                // At a T joint the location curve ends on the centre of
                // the other wall. Use the actual cut faces at both ends.
                var ends = byWall[end.Wall.Id].Where(f => f.Horizontal == end.Horizontal && OnFace(f, end.Axis))
                    .Select(f => f.Station.Value).ToList();
                if (ends.Count != 2) continue;
                var box = new PlanBox(walls.Left.Station.Value, ends.Min(), walls.Right.Station.Value, ends.Max());
                var contact = supports.Where(s => s.Horizontal != sheet.Horizontal &&
                    PlanLayout.SheetRecess(band, box, s.Station.Value, s.Normal, s.Low, s.High)).Take(2).ToList();
                if (contact.Count != 1) continue;
                var datum = contact[0];
                var face = datum.Normal > 0 ? pair.Right : pair.Left;
                var low = Math.Max(datum.Low, sheet.Min);
                var high = Math.Min(datum.High, sheet.Max);
                var options = Enumerable.Range(1, 39).Select(i => low + (high - low) * i / 40)
                    .Where(x => OnFace(face, x)).ToList();
                if (options.Count == 0) continue;
                // At a door jamb only the short solid pier can carry its
                // thickness. Reserve it before the less constrained sheet.
                foreach (var jamb in runs.Where(r => r.Horizontal == sheet.Horizontal &&
                    r.Wall.GetTypeId() == end.Wall.GetTypeId() && withOpenings.Contains(r.Wall.Id) &&
                    !measuredWalls.Contains(r.Wall.Id) && sides.ContainsKey(r.Wall.Id) &&
                    (Coincident(r.Min, end.Axis) || Coincident(r.Max, end.Axis)) &&
                    (Coincident(r.Axis, end.Min) || Coincident(r.Axis, end.Max))))
                {
                    var faces = sides[jamb.Wall.Id];
                    var dir = Coincident(jamb.Min, end.Axis) ? 1 : -1;
                    var start = OuterFace(end, dir).Station.Value;
                    var distance = byWall[jamb.Wall.Id].Where(f => f.Horizontal == jamb.Horizontal &&
                            OnFace(f, jamb.Axis)).Select(f => (f.Station.Value - start) * dir)
                        .Where(x => x > Tolerance).DefaultIfEmpty(0).Min();
                    if (distance <= Tolerance || distance > FacadeDepth) continue;
                    var solid = Enumerable.Range(1, 16).Select(i => start + dir * distance * i / 17)
                        .Where(x => OnFace(faces.Left, x) && OnFace(faces.Right, x)).ToList();
                    if (solid.Count > 0 && TrySection([faces.Left.Station, faces.Right.Station], !jamb.Horizontal,
                        start + dir * distance / 5, $"Толщина простенка у зашивки · стена {jamb.Wall.Id}", solid))
                        measuredWalls.Add(jamb.Wall.Id);
                }
                var axis = end.Axis < sheet.Min ? low + (high - low) / 10 : high - (high - low) / 10;
                Create([face.Station, datum.Station], !sheet.Horizontal, axis,
                    $"Глубина зашивки от КР · стена {sheet.Wall.Id}", axis, sections: options, fixedSection: true);
            }
        }
    }
}
