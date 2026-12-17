using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace TrueBIM.App.Modules.PlanAnnotations;

// A floor element can span several rooms. The room's point must project onto a
// real top face (including its inner loops), even if a link is missing.
internal sealed class PlanRoomFloors(PlanContext plan)
{
    internal sealed record Cover(Room Room, Floor Floor, XYZ Anchor);

    private readonly Dictionary<ElementId, List<PlanarFace>> cache = [];
    private readonly List<Room> rooms = plan.Visible.OfType<Room>().ToList();
    private readonly Dictionary<ElementId, (PlanPoint Centre, double Z, bool Enclosed, PlanBox? Box)> locations = [];
    public bool HasRooms => rooms.Count != 0;

    // Masonry templates commonly hide Rooms. Only the search for shared-area
    // elevations may use those rooms, never the room tags or floor labels.
    private List<Room>? commonRooms;
    public IReadOnlyList<Room> CommonRooms(string field)
    {
        if (commonRooms != null) return commonRooms;
        var view = plan.View;
        var phase = view.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId();
        var crop = view.CropBox;
        commonRooms = new FilteredElementCollector(plan.Document).OfCategory(BuiltInCategory.OST_Rooms)
            .OfType<Room>().Where(room => room.LevelId == view.GenLevel.Id && room.Location is LocationPoint &&
                Common(room, field) && (phase == null || room.get_Parameter(BuiltInParameter.ROOM_PHASE)?.AsElementId() == phase))
            .Where(room =>
            {
                if (!view.CropBoxActive) return true;
                var p = crop.Transform.Inverse.OfPoint(Centre(room));
                return p.X >= crop.Min.X && p.X <= crop.Max.X && p.Y >= crop.Min.Y && p.Y <= crop.Max.Y;
            }).ToList();
        return commonRooms;
    }

    private List<PlanarFace> Faces(Floor floor)
    {
        if (cache.TryGetValue(floor.Id, out var faces)) return faces;
        faces = [];
        try
        {
            foreach (var reference in HostObjectUtils.GetTopFaces(floor))
                if (floor.GetGeometryObjectFromReference(reference) is PlanarFace { FaceNormal.Z: > 0.99999 } face)
                    faces.Add(face);
        }
        catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
        catch (Exception ex) when (floor.IsValidObject)
        {
            plan.Issues.Add($"Покрытие · ID {floor.Id} · {ex.Message}");
        }
        return cache[floor.Id] = faces;
    }

    private static XYZ Centre(Room room) => ((LocationPoint)room.Location).Point;

    public IEnumerable<Cover> Find(TagChoice choice, PlanSettings settings, bool commonOnly)
    {
        var floors = plan.Visible.OfType<Floor>().Where(f => choice.Rule.Matches(f, choice.Filter)).ToList();
        bool Selected(Element e) => plan.Selection.Contains(e.Id);
        foreach (var room in commonOnly ? CommonRooms(settings.ApartmentParameter) : rooms)
        {
            var centre = plan.Project(Centre(room));
            var matches = new List<Cover>();
            foreach (var floor in floors)
            {
                if (settings.SelectionOnly && !Selected(room) && !Selected(floor)) continue;
                foreach (var face in Faces(floor))
                {
                    var p = plan.Point(centre, face.Origin.Z);
                    if (face.Project(p)?.Distance < 0.5 / 304.8)
                        matches.Add(new(room, floor, p));
                }
            }
            // The room point may be over a stair opening. Look for an actual
            // piece of the same storey floor inside the room before giving up.
            if (matches.Count == 0 && room.Area > 0)
            {
                foreach (var floor in floors)
                {
                    if (settings.SelectionOnly && !Selected(room) && !Selected(floor)) continue;
                    foreach (var face in Faces(floor))
                    {
                        if (Math.Abs(face.Origin.Z - plan.View.GenLevel.ProjectElevation) > 500 / 304.8) continue;
                        var mesh = face.Triangulate();
                        var candidate = Enumerable.Range(0, mesh.NumTriangles).Select(mesh.get_Triangle)
                            .Select(t => (t.get_Vertex(0) + t.get_Vertex(1) + t.get_Vertex(2)) / 3)
                            .Where(p => Belongs(room, plan.Project(p)))
                            .OrderBy(p => p.DistanceTo(Centre(room))).FirstOrDefault();
                        if (candidate != null) matches.Add(new(room, floor, candidate));
                    }
                }
            }
            if (matches.Count == 0)
            {
                if (!settings.SelectionOnly || Selected(room))
                    plan.Issues.Add($"{choice.Rule.Title} · помещение {room.Id} · в точке помещения нет подходящего покрытия.");
                continue;
            }
            var ordered = matches.OrderBy(m => Math.Abs(m.Anchor.Z - plan.View.GenLevel.ProjectElevation)).ToList();
            var best = ordered[0];
            if (ordered.Any(m => m.Floor.Id != best.Floor.Id && Math.Abs(m.Anchor.Z - best.Anchor.Z) < 0.5 / 304.8))
            {
                plan.Issues.Add($"{choice.Rule.Title} · помещение {room.Id} · несколько покрытий на одной высоте.");
                continue;
            }
            yield return best;
        }
    }

    public static bool Common(Room room, string apartmentParameter)
    {
        var field = string.IsNullOrWhiteSpace(apartmentParameter) ? "• Группа помещений • Номер" : apartmentParameter;
        return string.Equals(PlanRules.ParameterText(room, field), "МОП", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(PlanRules.ParameterText(room, "• Группа помещений • Номер"), "МОП", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(PlanRules.ParameterText(room, "• Группа помещений • Тип"), "МОП", StringComparison.OrdinalIgnoreCase);
    }

    public bool Contains(Cover cover, PlanPoint point)
    {
        var p = plan.Point(point, cover.Anchor.Z);
        return Faces(cover.Floor).Any(f => f.Project(p)?.Distance < 0.5 / 304.8) && Belongs(cover.Room, point);
    }

    private (PlanPoint Centre, double Z, bool Enclosed, PlanBox? Box) Location(Room room)
    {
        if (locations.TryGetValue(room.Id, out var item)) return item;
        var origin = Centre(room);
        return locations[room.Id] = (plan.Project(origin), origin.Z + 0.1, room.Area > 0, plan.Bounds(room));
    }

    private bool Inside(Room room, PlanPoint point)
    {
        var loc = Location(room);
        if (!loc.Enclosed) return false;
        if (loc.Box is { } box && (point.X < box.Left || point.X > box.Right ||
            point.Y < box.Bottom || point.Y > box.Top)) return false;
        return room.IsPointInRoom(plan.Point(point, loc.Z));
    }

    public bool InRoom(PlanPoint point) => rooms.Any(r => Inside(r, point));

    public bool Neighbour(Room room, PlanPoint point) =>
        rooms.Any(r => r.Id != room.Id && Inside(r, point)) ||
        rooms.Any(r => r.Id != room.Id && !Location(r).Enclosed && Belongs(r, point)) &&
        cache.Values.Any(faces => faces.Any(f => f.Project(plan.Point(point, f.Origin.Z))?.Distance < 0.5 / 304.8));

    public bool Belongs(Room room, PlanPoint point)
    {
        // With a link unloaded a neighbouring room can grow over multiple
        // insertion points. Limit each unbounded room to a small, exclusive
        // area near its own point, even when indexing a previous run.
        double Distance(Room r)
        {
            var a = Location(r).Centre;
            return Math.Pow(point.X - a.X, 2) + Math.Pow(point.Y - a.Y, 2);
        }
        var distance = Distance(room);
        var radius = Math.Pow(12 * plan.Paper, 2);
        if (!Location(room).Enclosed)
            return distance <= radius && !rooms.Any(r => r.Id != room.Id && Distance(r) <= distance);
        if (!Inside(room, point)) return false;
        return !rooms.Any(r => !Location(r).Enclosed && Distance(r) <= radius && Distance(r) <= distance);
    }
}
