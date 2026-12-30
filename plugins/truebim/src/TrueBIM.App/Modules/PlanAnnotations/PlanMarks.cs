using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using TrueBIM.App.Modules.BimTools.AutoTags.Services;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed class PlanMarks(PlanContext plan)
{
    private readonly AutoTagPlacementService placement = new();
    private readonly List<(IndependentTag Tag, ElementId Host)> placed = [];
    private readonly List<(IndependentTag Tag, PlanPoint Start, PlanPoint Bend, PlanPoint Head, PlanBox Slot, PlanBox Hole)> shelvesToCheck = [];
    private Document Doc => plan.Document;
    private ViewPlan View => plan.View;

    private sealed record Pending(Element Tag, Element Host, XYZ Anchor, PlanRole Role, string Label,
        PlanRoomFloors.Cover? Cover = null);
    private readonly PlanRoomFloors covers = new(plan);

    public void Place(PlanSettings settings)
    {
        if (settings.Sample != null)
        {
            Repeat(settings.Sample, settings.SelectionOnly);
            CheckValues();
            return;
        }

        // Measure the actual family without its leader. The head can be off centre,
        // and including the leader in the bounding box makes it useless for layout.
        var pending = new List<Pending>();
        var spots = new List<(Floor Floor, ElementType Type, string Label, PlanRoomFloors.Cover? Cover)>();
        ElementType? landingType = null;
        foreach (var choice in settings.Choices)
        {
            plan.Progress?.Invoke(choice.Rule.Title);
            var rule = choice.Rule;
            if (rule.Role == PlanRole.Floor && rule.Host == BuiltInCategory.OST_Floors && covers.HasRooms)
            {
                foreach (var cover in covers.Find(choice, settings, false))
                {
                    if (plan.FloorPositions.Any(m => m.Host == cover.Floor.Id && m.Type == choice.Type.Id &&
                        covers.Belongs(cover.Room, m.Point)))
                    {
                        plan.Existing++;
                        continue;
                    }
                    var label = $"{rule.Title} · помещение {cover.Room.Id}, пол {cover.Floor.Id}";
                    Pending? item = null;
                    if (!plan.TryCreate(label, () =>
                    {
                        var tag = CreateTag(cover.Floor, choice.Type, plan.Project(cover.Anchor), false, TagOrientation.Horizontal);
                        item = new(tag, cover.Floor, cover.Anchor, rule.Role, label, cover);
                    })) continue;
                    pending.Add(item!);
                    plan.Tags++;
                }
                continue;
            }
            if (rule.Role == PlanRole.Elevation && !settings.EveryFloor &&
                covers.CommonRooms(settings.ApartmentParameter).Count != 0)
            {
                foreach (var cover in covers.Find(choice, settings, true))
                {
                    if (plan.SpotPositions.Any(m => m.Host == cover.Floor.Id && covers.Belongs(cover.Room, m.Point)))
                        plan.Existing++;
                    else
                        spots.Add((cover.Floor, choice.Type, $"Отметка МОП · помещение {cover.Room.Id}", cover));
                }
                landingType = choice.Type;
                continue;
            }
            var hosts = PlanRules.Targets(plan, choice, settings);
            if (rule.Role == PlanRole.Elevation && !settings.EveryFloor)
                hosts = OnePerHeight(hosts);
            foreach (var host in hosts)
            {
                bool spot = rule.Role == PlanRole.Elevation;
                if (spot ? plan.Spotted.Contains(host.Id) : plan.Tagged.Contains((host.Id, choice.Type.Id)))
                {
                    plan.Existing++;
                    continue;
                }
                var label = $"{rule.Title} · ID {host.Id}";
                if (spot)
                {
                    spots.Add(((Floor)host, choice.Type, label, null));
                    continue;
                }
                Pending? item = null;
                if (!plan.TryCreate(label, () =>
                {
                    var anchor = Anchor(host, View);
                    var vertical = Vertical(host) && rule.Role is PlanRole.Door or PlanRole.FireRating or PlanRole.Curtain or PlanRole.Window;
                    var tag = CreateTag(host, choice.Type, plan.Project(anchor), false,
                        vertical ? TagOrientation.Vertical : TagOrientation.Horizontal);
                    item = new(tag, host, anchor, rule.Role, label);
                })) continue;
                pending.Add(item!);
                plan.Tagged.Add((host.Id, choice.Type.Id));
                plan.Tags++;
            }
        }
        CheckValues();
        // A fire door has only a narrow strip along its jamb. A level
        // frame can move within the hall, while the two door labels must
        // stay together and opposite the opening.
        bool IsDoor(Pending item) => item.Role is PlanRole.Door or PlanRole.FireRating;
        var doors = pending.Where(IsDoor).OrderBy(i => i.Role).ToList();
        pending.RemoveAll(IsDoor);
        Arrange(doors);
        foreach (var (floor, type, label, cover) in spots)
            if (plan.TryCreate(label, () => PlaceSpot(floor, type, null, cover, settings.WallChains))) plan.Spots++;
        if (landingType != null) LandingSpots(settings, landingType);
        Arrange(pending);
        if (!settings.WallChains && shelvesToCheck.Count > 0) ClearOpeningLines();
        if (settings.EntryNumbers && settings.Choices.FirstOrDefault(c => c.Rule.Role == PlanRole.Door) is { } doorChoice)
            EntryNumbers(doors.Where(i => i.Role == PlanRole.Door && i.Tag.IsValidObject)
                .Select(i => i.Host.Id).ToList(), doorChoice, settings);
    }

    private void EntryNumbers(List<ElementId> created, TagChoice choice, PlanSettings settings)
    {
        var parameter = settings.ApartmentParameter;
        if (string.IsNullOrWhiteSpace(parameter) ||
            Doc.GetElement(View.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId() ?? ElementId.InvalidElementId)
                is not Phase phase) return;
        var type = new FilteredElementCollector(Doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>()
            .Where(t => Math.Abs((t.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() ?? 0) * 304.8 - 2.5) < 0.01)
            .OrderBy(t => t.Name.Length).FirstOrDefault();
        var notes = new FilteredElementCollector(Doc, View.Id).OfClass(typeof(TextNote)).Cast<TextNote>().ToList();
        var entrances = new List<(FamilyInstance Door, XYZ Point, Room Hall, string Label)>();
        foreach (var door in plan.Visible.OfType<FamilyInstance>().Where(d => choice.Rule.Matches(d, choice.Filter)))
        {
            if (door.Location is not LocationPoint location) continue;
            var room = door.get_FromRoom(phase);
            var hall = door.get_ToRoom(phase);
            if (room == null || hall == null) continue;
            if (PlanRoomFloors.Common(room, parameter)) (room, hall) = (hall, room);
            if (!PlanRoomFloors.Common(hall, parameter) || PlanRoomFloors.Common(room, parameter)) continue;
            var number = PlanRules.ParameterText(room, parameter);
            if (number is "" or "0" or "-" or "—" || number.Any(char.IsControl)) continue;
            var label = number.StartsWith("Кв.", StringComparison.OrdinalIgnoreCase) ? number : "Кв." + number;
            entrances.Add((door, location.Point, hall, label));
        }

        // Text notes are not associated with a door. Compare only near an
        // unambiguous entrance and leave the author's text in place.
        var positions = entrances.Select(x => plan.Project(x.Point)).ToList();
        var occupied = new HashSet<ElementId>();
        foreach (var existing in notes.Where(n => n.Text.Trim().StartsWith("Кв.", StringComparison.OrdinalIgnoreCase)))
        {
            var index = plan.Layout.NearestEntrance(plan.Project(existing.Coord), positions);
            if (index < 0) continue;
            var (entry, _, _, expected) = entrances[index];
            if (settings.SelectionOnly && !plan.Selection.Contains(entry.Id)) continue;
            occupied.Add(entry.Id);
            if (!existing.Text.Trim().Equals(expected, StringComparison.OrdinalIgnoreCase))
                plan.Issues.Add($"Проверьте текст {existing.Id} у двери {entry.Id} · на плане «{existing.Text.Trim()}», по помещению «{expected}».");
        }
        if (type == null) return;
        foreach (var (door, location, hall, label) in entrances)
        {
            if (!created.Contains(door.Id) || occupied.Contains(door.Id)) continue;
            TextNote? note = null;
            PlanBox bounds = default;
            if (!plan.TryCreate($"Номер квартиры · дверь {door.Id}", () =>
            {
                var point = plan.Project(location);
                if (notes.Any(n => n.Text.Trim().Equals(label, StringComparison.OrdinalIgnoreCase) &&
                    n.Coord.DistanceTo(location) < 30 * plan.Paper)) return;
                var options = new TextNoteOptions(type.Id) { HorizontalAlignment = HorizontalTextAlignment.Center };
                note = TextNote.Create(Doc, View.Id, location, label, options);
                Doc.Regenerate();
                var box = plan.Bounds(note) ?? throw new InvalidOperationException("Не определена ширина текста.");
                var middle = new PlanPoint((box.Left + box.Right) / 2, (box.Bottom + box.Top) / 2);
                var relative = box.Shift(-middle.X, -middle.Y);
                var target = plan.Layout.FindNear(point, relative, Vertical(door), p => covers.Belongs(hall, p), 15,
                    fine: true) ?? throw new InvalidOperationException("Нет места для подписи со стороны МОП.");
                note.Coord += plan.Point(target, 0) - plan.Point(middle, 0);
                Doc.Regenerate();
                if (plan.Bounds(note) is not { } actual || !plan.Layout.Free(actual))
                    throw new InvalidOperationException("Номер перекрыл оформление.");
                bounds = actual;
            }) || note == null) continue;
            notes.Add(note);
            plan.EntryNotes.Add(note.Id);
            plan.Layout.Reserve(bounds);
            plan.Details++;
        }
    }

    public void ClearOpeningLines()
    {
#if REVIT2022_OR_GREATER
        if (shelvesToCheck.Count == 0) return;
        var routes = new List<(IndependentTag Tag, PlanBox Hole, OpeningLeader Route)>();
        var slots = new HashSet<PlanBox>();
        var segments = new HashSet<(PlanPoint, PlanPoint)>();
        foreach (var (tag, start, bend, head, slot, hole) in shelvesToCheck.Where(s => s.Tag.IsValidObject)
                     .OrderBy(x => RevitElementIds.GetValue(x.Tag.Id)))
        {
            var number = tag.TagText.TrimEnd('-');
            if (!PlanLayout.IsShelfNumber(number)) continue;
            var (point, elbow) = plan.Layout.ClearOpeningLines(start, bend, head, slot, number);
            routes.Add((tag, hole, new(start, bend, head)));
            slots.Add(slot);
            segments.Add((start, bend));
            segments.Add((bend, head));
            if (point == head) continue;
            if (!plan.TryCreate("Полка марки отверстия", () =>
            {
                var z = tag.TagHeadPosition.Z;
                tag.TagHeadPosition = plan.Point(point, z);
                tag.SetLeaderElbow(tag.GetTaggedReferences().Single(), plan.Point(elbow, z));
            })) continue;
            if (point.Y - 0.25 * plan.Paper < slot.Bottom)
            {
                var strip = slot with { Bottom = point.Y - 0.25 * plan.Paper, Top = slot.Bottom };
                slots.Add(strip);
                plan.Layout.Reserve(strip);
            }
            routes[routes.Count - 1] = (tag, hole, new(start, elbow, point));
            segments.Add((start, elbow));
            segments.Add((elbow, point));
            plan.Layout.Leader(start, elbow);
            plan.Layout.Leader(elbow, point);
        }
        if (routes.Count > 0) PlanOpeningGraphics.Arrange(plan, routes, slots, segments);
        foreach (var item in routes)
            if (item.Tag.IsValidObject) plan.NewOpeningShelves[item.Tag.Id] = item.Hole;
#endif
    }

    private bool SingleLineShelf(IndependentTag tag, PlanBox relative) =>
        Doc.GetElement(tag.GetTypeId()) is FamilySymbol { Name: "(С полкой) Марка" } type &&
        type.FamilyName is "(Марка) Отверстие" or "(Марка) Обобщенная модель" &&
        Math.Abs(relative.Bottom / plan.Paper + 6) < 0.01 && Math.Abs(relative.Top / plan.Paper - 6) < 0.01;

    private PlanBox OpeningBox(IndependentTag independent, PlanBox relative, bool compact = false)
    {
        // In some "with shelf" families the invisible vertical reference lines
        // extend well beyond the printed label. Always cover the printed width.
        var half = Math.Max(2.5, independent.TagText.TrimEnd('-').Length * 0.85) * plan.Paper;
        relative = new(Math.Min(relative.Left, -half), relative.Bottom, Math.Max(relative.Right, half), relative.Top);
        // The standard shelf has 12 mm of invisible vertical geometry.
        // Its number prints above the shelf. Keep full bounds for any
        // other family, footprint or multiline label.
        if (SingleLineShelf(independent, relative) && independent.TagText.TrimEnd('-').All(char.IsDigit))
            relative = compact
                ? new(relative.Left, -0.25 * plan.Paper, relative.Right, 3.6 * plan.Paper)
                : new(relative.Left, -1.2 * plan.Paper, relative.Right, 4.2 * plan.Paper);
        return relative;
    }

    private void Arrange(List<Pending> items)
    {
        if (items.Count == 0) return;
        plan.Progress?.Invoke("Проверка габаритов и разноска марок");
        Doc.Regenerate();
        var measured = items.Where(e => e.Tag.IsValidObject)
            .Select(e => (Item: e, Bounds: plan.Bounds(e.Tag))).ToList();
        var rejected = new List<ElementId>();
        var pairs = measured.Where(x => x.Item.Cover != null && x.Bounds != null)
            .ToDictionary(x => x.Item.Cover!.Room.Id);
        var ratings = measured.Where(x => x.Item.Role == PlanRole.FireRating && x.Bounds != null)
            .ToDictionary(x => x.Item.Host.Id);
        var reserved = new Dictionary<ElementId, PlanPoint>();
        // Large apartment frames have few possible locations. Fit them
        // before filling the room with the two smaller symbols.
        var ordered = measured.OrderByDescending(x => x.Item.Role == PlanRole.Apartment)
            .ThenByDescending(x => x.Item.Role == PlanRole.SlabOpening).ToList();
#if REVIT2022_OR_GREATER
        if (ordered.Count > 1 && ordered.All(x => x.Bounds.HasValue && x.Item.Tag is IndependentTag &&
            x.Item.Role is PlanRole.Opening or PlanRole.SlabOpening && plan.Bounds(x.Item.Host).HasValue))
        {
            var shelves = ordered.Select(x =>
            {
                var tag = (IndependentTag)x.Item.Tag;
                var head = plan.Project(tag.TagHeadPosition);
                var label = OpeningBox(tag, x.Bounds!.Value.Shift(-head.X, -head.Y));
                return (plan.Bounds(x.Item.Host)!.Value, label);
            }).ToArray();
            var compact = ordered.Select(x =>
            {
                var tag = (IndependentTag)x.Item.Tag;
                var head = plan.Project(tag.TagHeadPosition);
                return OpeningBox(tag, x.Bounds!.Value.Shift(-head.X, -head.Y), compact: true);
            }).ToArray();
            ordered = plan.Layout.OpeningOrder(shelves, compact).Select(i => ordered[i]).ToList();
        }
#endif
        foreach (var (item, bounds) in ordered)
        {
            var centre = plan.Project(item.Anchor);
            var room = item.Host as Room;
            bool Inside(PlanPoint p) => item.Cover != null ? covers.Contains(item.Cover, p)
                : room == null || p == centre || room.IsPointInRoom(plan.Point(p, item.Anchor.Z));
            bool facade = item.Role is PlanRole.Window or PlanRole.Curtain or PlanRole.Sill;
            bool door = item.Role is PlanRole.Door or PlanRole.FireRating;
            bool NeedsLeader(PlanPoint p) => item.Role is PlanRole.Wall or PlanRole.Opening or PlanRole.SlabOpening ||
                !door &&
                room == null && item.Cover == null &&
                (Math.Abs(p.X - centre.X) + Math.Abs(p.Y - centre.Y)) > (facade ? 21 : 12) * plan.Paper;
            var head = plan.Project(item.Tag is RoomTag t ? t.TagHeadPosition : ((IndependentTag)item.Tag).TagHeadPosition);
            if (!bounds.HasValue)
            {
                plan.Issues.Add($"{item.Label} · Revit не определил границы марки.");
                rejected.Add(item.Tag.Id);
                continue;
            }

            var relative = bounds.Value.Shift(-head.X, -head.Y);
            // These annotation families include a 15 or 10 mm square of
            // invisible control lines. Reserve the actual single line of text.
            if (item.Tag is IndependentTag window && item.Role is PlanRole.Window or PlanRole.Sill &&
                Doc.GetElement(window.GetTypeId()) is FamilySymbol { FamilyName: "(Марка) Окно" } symbol &&
                symbol.Name.StartsWith("(Без полки)", StringComparison.OrdinalIgnoreCase) &&
                !window.TagText.Any(char.IsControl))
            {
                var span = (relative.Right - relative.Left) / plan.Paper;
                var height = (relative.Top - relative.Bottom) / plan.Paper;
                if (Math.Abs(span - height) < 0.01 && (Math.Abs(span - 15) < 0.01 || Math.Abs(span - 10) < 0.01))
                {
                    var width = Math.Max(6, window.TagText.Length * 1.8 + 1);
                    var rotated = window.TagOrientation == TagOrientation.Vertical;
                    relative = PlanBox.Around(default, (rotated ? 4 : width) * plan.Paper,
                        (rotated ? width : 4) * plan.Paper);
                }
            }
            if (item.Tag is IndependentTag independent && item.Role is PlanRole.Opening or PlanRole.SlabOpening)
                relative = OpeningBox(independent, relative);
            var routed = item.Tag is IndependentTag && item.Role is PlanRole.Opening or PlanRole.SlabOpening;
            var start = centre;
            if (routed && plan.Bounds(item.Host) is { } hostBox)
                centre = start = new((hostBox.Left + hostBox.Right) / 2, (hostBox.Bottom + hostBox.Top) / 2);
            Func<PlanPoint, bool>? preferred = null;
            if (facade)
            {
                var orientation = item.Host is FamilyInstance fi ? fi.FacingOrientation : ((Wall)item.Host).Orientation;
                var normal = plan.Project(orientation);
                preferred = p => (p.X - centre.X) * normal.X + (p.Y - centre.Y) * normal.Y > 0;
            }
            if (door && item.Host is FamilyInstance { Location: LocationPoint location } leaf)
            {
                // A swing arc shifts the bounding-box centre towards the open
                // leaf. Measure the label offset from the wall opening instead.
                centre = plan.Project(location.Point);
                var normal = plan.Project(leaf.FacingOrientation);
                preferred = p => (p.X - centre.X) * normal.X + (p.Y - centre.Y) * normal.Y < 0 &&
                    (!covers.HasRooms || covers.InRoom(p));
            }
            PlanPoint? point = null;
            (ElementId Id, PlanPoint Position, PlanBox Bounds)? pairedPosition = null;
            // A room without a closed contour cannot accept an arbitrary
            // head position without a leader. Keep its insertion point.
            if (item.Role == PlanRole.Room && room is { Area: > 0 } && pairs.TryGetValue(room.Id, out var partner))
            {
                var roomCover = partner.Item.Cover!;
                // In a stairwell the room's insertion point can be over a
                // flight of stairs. Keep the number on the landing too.
                if (!covers.Contains(roomCover, centre)) centre = plan.Project(roomCover.Anchor);
                // In a narrow room fit the two symbols together before the
                // number consumes the only possible position of the triangle.
                var floorHead = plan.Project(((IndependentTag)partner.Item.Tag).TagHeadPosition);
                var triangle = partner.Bounds!.Value.Shift(-floorHead.X, -floorHead.Y);
                var step = triangle.Top - relative.Bottom + 1.2 * plan.Paper;
                var pairBounds = new PlanBox(Math.Min(relative.Left, triangle.Left),
                    triangle.Bottom - step * 0.5, Math.Max(relative.Right, triangle.Right), relative.Top + step * 0.5);
                var pair = plan.Layout.FindNear(centre, pairBounds, false, p =>
                    covers.Contains(roomCover, p.Shift(0, step * 0.5)) &&
                    covers.Contains(roomCover, p.Shift(0, -step * 0.5)), 15);
                if (pair.HasValue)
                {
                    point = pair.Value.Shift(0, step * 0.5);
                    var partnerHead = pair.Value.Shift(0, -step * 0.5);
                    pairedPosition = (partner.Item.Tag.Id, partnerHead, triangle.Shift(partnerHead.X, partnerHead.Y));
                }
                else
                {
                    // A long shallow room may fit two symbols side by side.
                    var gap = (relative.Right - triangle.Left + plan.Paper) / 2;
                    var horizontal = new PlanBox(relative.Left - gap, Math.Min(relative.Bottom, triangle.Bottom),
                        triangle.Right + gap, Math.Max(relative.Top, triangle.Top));
                    var row = plan.Layout.FindNear(centre, horizontal, true, p =>
                        covers.Contains(roomCover, p.Shift(-gap, 0)) && covers.Contains(roomCover, p.Shift(gap, 0)), 15);
                    if (row.HasValue)
                    {
                        point = row.Value.Shift(-gap, 0);
                        var second = row.Value.Shift(gap, 0);
                        pairedPosition = (partner.Item.Tag.Id, second, triangle.Shift(second.X, second.Y));
                    }
                    else if (plan.Layout.StaggeredPair(centre, relative, triangle, p => covers.Contains(roomCover, p))
                        is { } staggered)
                    {
                        point = staggered.Number;
                        var second = staggered.Floor;
                        pairedPosition = (partner.Item.Tag.Id, second, triangle.Shift(second.X, second.Y));
                    }
                    else point = plan.Layout.FindNear(centre, relative, false, p => covers.Contains(roomCover, p), 24, fine: true);
                }
            }
            if (item.Role == PlanRole.Door && ratings.TryGetValue(item.Host.Id, out var rating))
            {
                var vertical = Vertical(item.Host);
                var tagHead = plan.Project(((IndependentTag)rating.Item.Tag).TagHeadPosition);
                var text = rating.Bounds!.Value.Shift(-tagHead.X, -tagHead.Y);
                var gap = 0.4 * plan.Paper;
                var dx = vertical ? (relative.Right - text.Left + gap) / 2 : 0;
                var dy = vertical ? 0 : (relative.Top - text.Bottom + gap) / 2;
                var first = relative.Shift(-dx, -dy);
                var second = text.Shift(dx, dy);
                var both = new PlanBox(Math.Min(first.Left, second.Left), Math.Min(first.Bottom, second.Bottom),
                    Math.Max(first.Right, second.Right), Math.Max(first.Top, second.Top));
                var pair = plan.Layout.FindNear(centre, both, vertical, Inside, 14, preferred, false, fine: true);
                if (pair.HasValue)
                {
                    // The door number goes next to the jamb and its fire
                    // rating on the outside of the pair.
                    if ((pair.Value.X - centre.X) * dx + (pair.Value.Y - centre.Y) * dy < 0 &&
                        !relative.Shift(dx, dy).Intersects(text.Shift(-dx, -dy)) &&
                        plan.Layout.Free(relative.Shift(pair.Value.X + dx, pair.Value.Y + dy).Expand(0.2 * plan.Paper)) &&
                        plan.Layout.Free(text.Shift(pair.Value.X - dx, pair.Value.Y - dy).Expand(0.2 * plan.Paper)))
                    {
                        dx = -dx;
                        dy = -dy;
                        second = text.Shift(dx, dy);
                    }
                    point = pair.Value.Shift(-dx, -dy);
                    pairedPosition = (rating.Item.Tag.Id, pair.Value.Shift(dx, dy), second.Shift(pair.Value.X, pair.Value.Y));
                }
            }
            if (reserved.TryGetValue(item.Tag.Id, out var place)) point = place;
            if (item.Cover != null && point == null)
            {
                var below = centre.Shift(0, -9 * plan.Paper);
                if (plan.Layout.Free(relative.Shift(below.X, below.Y).Expand(0.55 * plan.Paper)) && Inside(below))
                    point = below;
            }
            if (point == null && (door || facade))
                point = plan.Layout.FindNear(centre, relative, Vertical(item.Host), p => Inside(p) &&
                    (preferred == null || preferred(p)), door ? 14 : 16, null, false) ??
                    plan.Layout.FindNear(centre, relative, Vertical(item.Host), Inside, door ? 14 : 16, preferred, false);
            if (point == null && (item.Cover != null || room is { Area: > 0 }))
                point = plan.Layout.FindNear(centre, relative, false, Inside, 18, fine: true);
            // A straight leader starting on a witness line has no legal route.
            // Try endpoints inside the opening before extending the shelf.
#if REVIT2022_OR_GREATER
            bool freeEnd = false;
            bool standard = false;
            if (routed && plan.Bounds(item.Host) is { } hole)
            {
                var number = (IndependentTag)item.Tag;
                var compact = OpeningBox(number, bounds.Value.Shift(-head.X, -head.Y), compact: true);
                // Keep the full reservation for a prefixed number during
                // placement. Its actual shelf is measured in the print pass.
                var text = number.TagText.TrimEnd('-');
                standard = compact != relative || text.StartsWith("-", StringComparison.Ordinal) &&
                    PlanLayout.IsShelfNumber(text) && SingleLineShelf(number, relative);
                var shelf = plan.Layout.OpeningRoute(hole, ref relative, compact);
                if (shelf is { } route)
                {
                    if (standard)
                        route = plan.Layout.ClearOpeningGrid(hole, route.Head, route.End,
                            number.TagText.TrimEnd('-'), ref relative);
                    point = route.Head;
                    start = route.End;
                    freeEnd = true;
                }
            }
#endif
            point ??= routed
                ? plan.Layout.FindShelf(centre, relative, start)
                : plan.Layout.Find(centre, relative, Vertical(item.Host), room != null || item.Host is Floor,
                    p => Inside(p) && (!NeedsLeader(p) || plan.Layout.LeaderFits(start, p)),
                    preferred, extended: item.Role == PlanRole.Sill);
            PlanPoint? elbowOverride = null;
#if REVIT2022_OR_GREATER
            // A shelf found by the generic search also needs a free
            // attachment so the print pass can reposition its number.
            if (point != null && standard) freeEnd = true;
            // A conservative dimension box may cover the whole opening.
            // Keep a candidate on a free part of the plan so that the
            // final pass can test it against Revit's actual printed lines.
            if (point == null && standard && item.Tag is IndependentTag provisional &&
                plan.Bounds(item.Host) is { } area &&
                provisional.TagText.TrimEnd('-') is { Length: >= 1 and <= 3 } digits)
            {
                var options = PlanOpeningGraphics.Obstacles(plan, [], []);
                var note = new OpeningNote(area, new(start, start, start), digits,
                    Math.Max(2.5, 0.85 * digits.Length) * plan.Paper);
                var candidates = options.Options(note);
                if (candidates.Count == 0) candidates = options.Options(note, true);
                // A previous new shelf may be the only obstacle. Only
                // these new tags participate in the joint routing pass.
                if (candidates.Count == 0 && shelvesToCheck.Count > 0)
                {
                    var slots = new HashSet<PlanBox>();
                    var segments = new HashSet<(PlanPoint, PlanPoint)>();
                    foreach (var s in shelvesToCheck)
                    {
                        slots.Add(s.Slot);
                        segments.Add((s.Start, s.Bend));
                        segments.Add((s.Bend, s.Head));
                    }
                    options = PlanOpeningGraphics.Obstacles(plan, slots, segments);
                    candidates = options.Options(note);
                    if (candidates.Count == 0) candidates = options.Options(note, true);
                }
                if (candidates.Count > 0)
                {
                    var route = candidates[0].Route;
                    point = route.Head;
                    start = route.End;
                    elbowOverride = route.Bend;
                    freeEnd = true;
                }
            }
#endif
            bool outside = point == null;
            if (outside && room != null)
            {
                if (item.Role == PlanRole.Apartment)
                {
                    foreach (var shift in new[] { -9, 9, -15, 15 })
                    {
                        var possible = centre.Shift(0, plan.Paper * shift);
                        if (!covers.Belongs(room, possible)) continue;
                        var candidate = plan.Layout.Find(possible, relative, false, false, p =>
                            plan.Layout.LeaderFits(possible, p), null, extended: true);
                        if (!candidate.HasValue) continue;
                        start = possible;
                        point = candidate;
                        break;
                    }
                }
                point ??= plan.Layout.Find(centre, relative, false, false, p => plan.Layout.LeaderFits(start, p));
            }
#if REVIT2022_OR_GREATER
            if (outside && item.Cover is { } cover)
            {
                var ends = new Dictionary<PlanPoint, PlanPoint>();
                bool Reach(PlanPoint candidate)
                {
                    if (!covers.Neighbour(cover.Room, candidate)) return false;
                    var dx = candidate.X - centre.X;
                    var dy = candidate.Y - centre.Y;
                    var length = Math.Sqrt(dx * dx + dy * dy);
                    for (double offset = 0; offset < Math.Min(length - 5 * plan.Paper, 13 * plan.Paper); offset += plan.Paper)
                    {
                        var from = centre.Shift(dx * offset / length, dy * offset / length);
                        if (!plan.Layout.LeaderFits(from, candidate) || !covers.Contains(cover, from)) continue;
                        ends[candidate] = from;
                        return true;
                    }
                    return false;
                }
                point = plan.Layout.FindNear(centre, relative, false, Reach, 26, tryCentre: false) ??
                    plan.Layout.Find(centre, relative, false, false, Reach, null, extended: true);
                if (point.HasValue) start = ends[point.Value];
            }
#endif
            if (!point.HasValue)
            {
                plan.Issues.Add($"{item.Label} · нет места без наложения на размеры, марки или геометрию.");
                rejected.Add(item.Tag.Id);
                continue;
            }
            var leader = outside || NeedsLeader(point.Value);
            var bend = routed ? elbowOverride ?? plan.Layout.ShelfBend(start, point.Value, relative.Shift(point.Value.X, point.Value.Y))
                ?? throw new InvalidOperationException("Не найдено положение полки.") : point.Value;
            if (!plan.TryCreate(item.Label, () =>
            {
                var target = plan.Point(point.Value, View.GenLevel.ProjectElevation);
                if (item.Tag is IndependentTag tag)
                {
                    if (leader) tag.HasLeader = true;
                    tag.TagHeadPosition = target;
#if REVIT2022_OR_GREATER
                    if ((item.Cover != null || freeEnd) && leader)
                    {
                        tag.LeaderEndCondition = LeaderEndCondition.Free;
                        tag.SetLeaderEnd(tag.GetTaggedReferences().Single(), plan.Point(start, item.Anchor.Z));
                    }
#endif
                    if (routed && leader)
                    {
                        var elbow = plan.Point(bend, target.Z);
#if REVIT2022_OR_GREATER
                        tag.SetLeaderElbow(tag.GetTaggedReferences().Single(), elbow);
#else
                        tag.LeaderElbow = elbow;
#endif
                    }
                }
                else
                {
                    var roomTag = (RoomTag)item.Tag;
                    if (leader)
                    {
                        roomTag.HasLeader = true;
                        if (start != centre) roomTag.LeaderEnd = plan.Point(start, item.Anchor.Z);
                    }
                    if (leader || point.Value != head) roomTag.TagHeadPosition = target;
                }
            }))
            {
                rejected.Add(item.Tag.Id);
                continue;
            }
            if (!reserved.ContainsKey(item.Tag.Id)) plan.Layout.Reserve(relative.Shift(point.Value.X, point.Value.Y));
            if (pairedPosition is { } paired)
            {
                reserved[paired.Id] = paired.Position;
                plan.Layout.Reserve(paired.Bounds);
            }
            if (leader)
            {
                plan.Layout.Leader(start, bend);
                plan.Layout.Leader(bend, point.Value);
#if REVIT2022_OR_GREATER
                if (freeEnd && standard && plan.Bounds(item.Host) is { } footprint)
                    shelvesToCheck.Add(((IndependentTag)item.Tag, start, bend, point.Value,
                        relative.Shift(point.Value.X, point.Value.Y), footprint));
#endif
            }
        }
        // Flush the new leader geometry before another dimension attempt can
        // roll back a subtransaction. Otherwise the displayed heads can stay
        // at the original insertion points despite TagHeadPosition changing.
        Doc.Regenerate();
        if (rejected.Count == 0) return;
        if (Doc.Delete(rejected).Any(id => !rejected.Contains(id)))
            throw new InvalidOperationException("Снятие пересекающихся марок затронуло бы другие элементы.");
        plan.Tags -= rejected.Count;
    }

    private List<Element> OnePerHeight(List<Element> hosts)
    {
        var levels = new List<(Floor Floor, double Height, double Area)>();
        foreach (var floor in hosts.Cast<Floor>())
        {
            try
            {
                var top = Top(floor, null);
                levels.Add((floor, Math.Round(top.Point.Z * 304.8),
                    floor.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED)?.AsDouble() ?? 0));
            }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Exception ex) { plan.Issues.Add($"Пол {floor.Id} · {ex.Message}"); }
        }
        return levels.GroupBy(l => l.Height)
            .Select(g => (Element)g.OrderByDescending(x => plan.Spotted.Contains(x.Floor.Id))
                .ThenByDescending(x => x.Area).First().Floor).ToList();
    }

    private void CheckValues()
    {
        if (placed.Count == 0) return;
        plan.Progress?.Invoke("Проверка значений новых марок");
        Doc.Regenerate();
        var empty = new List<ElementId>();
        foreach (var (tag, host) in placed)
        {
            if (!tag.IsValidObject) continue;
            var value = tag.TagText;
            if (!string.IsNullOrWhiteSpace(value) && !value.Contains("?")) continue;
            empty.Add(tag.Id);
            plan.Issues.Add($"ID {host} · пустая подпись «{Doc.GetElement(tag.GetTypeId()).Name}». Проверьте параметр марки.");
        }
        if (empty.Count == 0) return;
        var removed = Doc.Delete(empty);
        if (removed.Any(id => !empty.Contains(id)))
            throw new InvalidOperationException("Очистка пустых марок затронула бы другие элементы.");
        plan.Tags -= empty.Count;
    }

    private bool Vertical(Element host)
    {
        var direction = host switch
        {
            FamilyInstance instance => instance.HandOrientation,
            Wall { Location: LocationCurve { Curve: Line line } } => line.Direction,
            _ => XYZ.Zero
        };
        return Math.Abs(direction.DotProduct(View.UpDirection)) > 0.9;
    }

    private XYZ Anchor(Element host, ViewPlan view)
    {
        if (host is Floor floor) return Top(floor, null).Point;
        if (placement.TryGetTagPoint(host, view, out var point, out var reason)) return point;
        throw new InvalidOperationException(reason);
    }

    private Element CreateTag(Element host, ElementType type, PlanPoint point, bool leader, TagOrientation orientation)
    {
        var head = plan.Point(point, View.GenLevel.ProjectElevation);
        if (host is Room room)
        {
            var tag = Doc.Create.NewRoomTag(new LinkElementId(room.Id), new UV(head.X, head.Y), View.Id)
                ?? throw new InvalidOperationException("Не создана марка помещения.");
            tag.ChangeTypeId(type.Id);
            if (leader)
            {
                tag.HasLeader = true;
                tag.TagHeadPosition = head;
            }
            return tag;
        }
        var mark = IndependentTag.Create(Doc, type.Id, View.Id, new Reference(host), leader, orientation, head)
            ?? throw new InvalidOperationException("Revit не создал марку.");
        if (leader) mark.TagHeadPosition = head;
        placed.Add((mark, host.Id));
        return mark;
    }

    // A floor bounding box can span a courtyard, a shaft or several disconnected balconies.
    private (Reference Reference, XYZ Point) Top(Floor floor, PlanPoint? desired)
    {
        var faces = HostObjectUtils.GetTopFaces(floor)
            .Select(r => (Reference: r, Face: floor.GetGeometryObjectFromReference(r) as PlanarFace))
            .Where(item => item.Face != null && item.Face.FaceNormal.Z > 0.99999)
            .OrderByDescending(item => item.Face!.Area);
        foreach (var item in faces)
        {
            var face = item.Face!;
            if (desired.HasValue)
            {
                var point = plan.Point(desired.Value, face.Origin.Z);
                if (face.Project(point)?.Distance < 0.5 / 304.8) return (item.Reference, point);
                continue;
            }
            var bounds = face.GetBoundingBox();
            var center = (bounds.Min + bounds.Max) * 0.5;
            if (face.IsInside(center)) return (item.Reference, face.Evaluate(center));
            var mesh = face.Triangulate();
            if (mesh.NumTriangles == 0) continue;
            var triangle = Enumerable.Range(0, mesh.NumTriangles).Select(mesh.get_Triangle)
                .OrderByDescending(t => (t.get_Vertex(1) - t.get_Vertex(0)).CrossProduct(t.get_Vertex(2) - t.get_Vertex(0)).GetLength()).First();
            return (item.Reference, (triangle.get_Vertex(0) + triangle.get_Vertex(1) + triangle.get_Vertex(2)) / 3);
        }
        throw new InvalidOperationException("В точке нет верхней горизонтальной грани пола.");
    }

    private void LandingSpots(PlanSettings settings, ElementType type)
    {
        LinkedLandings(settings, type);
        foreach (var landing in plan.Visible.OfType<StairsLanding>())
        {
            if (settings.SelectionOnly && !plan.Selection.Contains(landing.Id)) continue;
            if (plan.Spotted.Contains(landing.Id)) { plan.Existing++; continue; }
            if (plan.TryCreate($"Площадка · ID {landing.Id}", () =>
            {
                var geometry = landing.get_Geometry(new Options { ComputeReferences = true });
                var face = geometry.OfType<Solid>().SelectMany(s => s.Faces.OfType<PlanarFace>())
                    .Where(f => f.FaceNormal.Z > 0.99999 && f.Reference != null)
                    .OrderByDescending(f => f.Origin.Z).FirstOrDefault()
                    ?? throw new InvalidOperationException("Нет горизонтальной грани площадки.");
                var bounds = face.GetBoundingBox();
                var centre = face.Evaluate((bounds.Min + bounds.Max) * 0.5);
                // The reference point alone can be on the landing while
                // the numbers extend over the stair treads.
                var frame = LandingFrame(type);
                bool OnLanding(PlanPoint p) => face.Project(plan.Point(p, centre.Z))?.Distance < 0.5 / 304.8;
                var point = plan.Layout.Find(plan.Project(centre), frame, false, true,
                    p => OnLanding(p) && frame.FitsAt(p, OnLanding));
                if (!point.HasValue) throw new InvalidOperationException("Нет места на площадке.");
                CreateSpot(type, face.Reference, plan.Point(point.Value, centre.Z), true, frame);
            })) plan.Spots++;
        }
    }

    private void LinkedLandings(PlanSettings settings, ElementType type)
    {
        // Intermediate landings in the structural model are often floors,
        // midway between two levels. Test them against the local stair room.
        var stairs = covers.CommonRooms(settings.ApartmentParameter)
            .Where(r => PlanLayout.MatchesFilter(r.Name, "лестниц|лестничн|stair")).ToList();
        if (stairs.Count == 0) return;
        var level = View.GenLevel.ProjectElevation;
        var next = new FilteredElementCollector(Doc).OfClass(typeof(Level)).Cast<Level>()
            .Select(l => l.ProjectElevation).Where(z => z > level + 0.5 / 304.8)
            .DefaultIfEmpty(double.PositiveInfinity).Min();
        foreach (var link in plan.Links)
        {
            var linked = link.GetLinkDocument();
            var transform = link.GetTotalTransform();
            var inverse = transform.Inverse;
            foreach (var floor in new FilteredElementCollector(linked).OfClass(typeof(Floor)).Cast<Floor>().ToList())
            {
                if (!PlanLayout.MatchesFilter(floor.Name, "площадк|landing")) continue;
                var box = floor.get_BoundingBox(null);
                if (box == null) continue;
                var z = transform.OfPoint(box.Max).Z;
                if (z <= level + 0.5 / 304.8 || z >= next - 0.5 / 304.8) continue;
                var centre = plan.Project(transform.OfPoint((box.Min + box.Max) * 0.5));
                if (!stairs.Any(r => covers.Belongs(r, centre) &&
                    (!settings.SelectionOnly || plan.Selection.Contains(r.Id) || plan.Selection.Contains(link.Id)))) continue;
                if (plan.Dimensions.OfType<SpotDimension>().Any(s => s.References.Cast<Reference>()
                    .Any(r => r.ElementId == link.Id && r.LinkedElementId == floor.Id)))
                {
                    plan.Existing++;
                    continue;
                }
                if (plan.TryCreate($"Площадка в связи {link.Id} · ID {floor.Id}", () =>
                {
                    foreach (var reference in HostObjectUtils.GetTopFaces(floor))
                    {
                        if (floor.GetGeometryObjectFromReference(reference) is not PlanarFace face ||
                            transform.OfVector(face.FaceNormal).Z < 0.99999) continue;
                        var height = transform.OfPoint(face.Origin).Z;
                        bool Inside(PlanPoint p) => face.Project(inverse.OfPoint(plan.Point(p, height)))?.Distance < 0.5 / 304.8;
                        var frame = LandingFrame(type);
                        var point = plan.Layout.FindNear(centre, frame, false, p => Inside(p) && frame.FitsAt(p, Inside), 12);
                        if (!point.HasValue) continue;
                        CreateSpot(type, reference.CreateLinkReference(link), plan.Point(point.Value, height), true, frame);
                        return;
                    }
                    throw new InvalidOperationException("На верхней грани площадки нет места для отметки.");
                })) plan.Spots++;
            }
        }
    }

    private void PlaceSpot(Floor floor, ElementType type, PlanPoint? desired, PlanRoomFloors.Cover? cover = null,
        bool wallChains = false)
    {
        var top = Top(floor, cover == null ? desired : plan.Project(cover.Anchor));
        var p = top.Point;
        if (!desired.HasValue)
        {
            var face = (PlanarFace)floor.GetGeometryObjectFromReference(top.Reference);
            var frame = LandingFrame(type);
            bool Inside(PlanPoint q) => cover != null ? covers.Contains(cover, q) :
                face.Project(plan.Point(q, top.Point.Z))?.Distance < 0.5 / 304.8;
            var origin = plan.Project(p).Shift(0, -(frame.Top + frame.Bottom) / 2);
            // In a corridor leave the centre strip free for the chain
            // through the entry doors. Keep the whole frame in the room.
            if (wallChains && cover != null && plan.Bounds(cover.Room) is { } room)
            {
                var w = room.Right - room.Left;
                var h = room.Top - room.Bottom;
                if (w > 3 * h && h > 2 * (frame.Top - frame.Bottom))
                    origin = origin.Shift(0, Math.Min(7 * plan.Paper, h / 4));
                else if (h > 3 * w && w > 2 * (frame.Right - frame.Left))
                    origin = origin.Shift(Math.Min(7 * plan.Paper, w / 4), 0);
            }
            var centre = plan.Layout.FindNear(origin, frame, false,
                candidate => Inside(candidate) && (cover == null || frame.FitsAt(candidate, Inside)), 24);
            if (!centre.HasValue) throw new InvalidOperationException("Нет свободного места для отметки на полу.");
            p = plan.Point(centre.Value, top.Point.Z);
        }
        CreateSpot(type, top.Reference, p, !desired.HasValue,
            !desired.HasValue && type.Name == "(ПСК) Рамка" ? LandingFrame(type) : null);
    }

    private PlanBox LandingFrame(ElementType type)
    {
        // The elevation origin is the centre of the printed bottom edge.
        // Revit also includes an invisible control extending down and left.
        var paper = plan.Paper;
        return type.Name == "(ПСК) Рамка"
            ? PlanLayout.ElevationFrame(paper)
            : new(-11 * paper, -5 * paper, 6 * paper, 5 * paper);
    }

    private void CreateSpot(ElementType type, Reference reference, XYZ p, bool checkSpace, PlanBox? landing = null)
    {
        var spot = Doc.Create.NewSpotElevation(View, reference, p, p, p, p, false)
            ?? throw new InvalidOperationException("Не удалось поставить отметку.");
        if (spot.GetTypeId() != type.Id) spot.ChangeTypeId(type.Id);
        Doc.Regenerate();
        if (plan.Bounds(spot) is not { } box)
            throw new InvalidOperationException("Не определены границы отметки.");
        if (landing is { } frame)
        {
            var origin = plan.Project(spot.Origin);
            var extents = box.Shift(-origin.X, -origin.Y);
            if (Math.Abs(extents.Left / plan.Paper + 11) > 0.05 || Math.Abs(extents.Right / plan.Paper - 6) > 0.05 ||
                Math.Abs(extents.Bottom / plan.Paper + 5) > 0.05 || Math.Abs(extents.Top / plan.Paper - 5) > 0.05)
                throw new InvalidOperationException("Проверьте габариты нестандартной отметки на площадке.");
            box = frame.Shift(origin.X, origin.Y);
        }
        if (checkSpace && !plan.Layout.Free(box))
            throw new InvalidOperationException("Границы отметки пересекают оформление или модель.");
        plan.Layout.Reserve(box);
        if (landing.HasValue && type.Name == "(ПСК) Рамка" && Doc.GetElement(reference.ElementId) is Floor)
            plan.NewFloorFrames.Add(spot.Id);
    }

    private void Repeat(ViewPlan source, bool selectionOnly)
    {
        var targets = plan.Visible.Where(e => !selectionOnly || plan.Selection.Contains(e.Id))
            .GroupBy(PlanContext.CategoryOf).ToDictionary(g => g.Key, g => g.ToList());
        var mapped = new Dictionary<ElementId, Element>();
        var sourceMarks = new FilteredElementCollector(Doc, source.Id).WhereElementIsNotElementType()
            .Where(e => e is IndependentTag && PlanContext.CategoryOf(e) != BuiltInCategory.OST_RevisionCloudTags ||
                e is RoomTag || e is SpotDimension && PlanContext.CategoryOf(e) == BuiltInCategory.OST_SpotElevations)
            .ToList();
        if (sourceMarks.Count == 0) plan.Issues.Add("На виде-образце нет поддерживаемых марок.");
        if (source.GenLevel?.Id == View.GenLevel.Id && !selectionOnly && plan.MarkPositions.Count == 0 &&
            sourceMarks.Count > 0 && CopyOnSameLevel(source, sourceMarks)) return;
        foreach (var mark in sourceMarks)
        {
            bool isSpot = mark is SpotDimension;
            bool exists = false;
            if (!plan.TryCreate($"Образец · ID {mark.Id}", () =>
            {
                var (host, point, leader, orientation) = ReadMark(mark);
                if (mark is SpotDimension spot && source.GenLevel?.Id == View.GenLevel.Id &&
                    plan.Dimensions.OfType<SpotDimension>().Any(s => s.GetTypeId() == spot.GetTypeId() &&
                        s.Origin.DistanceTo(spot.Origin) < 0.5 / 304.8 && s.References.Size == 1 &&
                        s.References.get_Item(0).ElementId == host.Id &&
                        s.References.get_Item(0).LinkedElementId == spot.References.get_Item(0).LinkedElementId))
                {
                    exists = true;
                    return;
                }
                if (!mapped.TryGetValue(host.Id, out var target))
                {
                    if (!targets.TryGetValue(PlanContext.CategoryOf(host), out var candidates))
                        throw new InvalidOperationException("Категория отсутствует в области работы.");
                    target = Match(host, source, candidates);
                    if (mapped.Values.Any(other => other.Id == target.Id))
                        throw new InvalidOperationException($"Элемент {target.Id} уже сопоставлен с другим элементом.");
                    mapped.Add(host.Id, target);
                }
                var type = (ElementType)Doc.GetElement(mark.GetTypeId());
                exists = plan.MarkPositions.Any(m => m.Host == target.Id && m.Type == type.Id &&
                    (target is not Floor || Math.Abs(m.Point.X - point.X) + Math.Abs(m.Point.Y - point.Y) < plan.Paper * 2));
                if (exists) return;
                if (isSpot)
                {
                    if (target is not Floor floor) throw new InvalidOperationException("Отметка вне пола, требуется проверка.");
                    PlaceSpot(floor, type, point);
                }
                else CreateTag(target, type, point, leader, orientation);
            })) continue;
            if (exists) plan.Existing++;
            else if (isSpot) plan.Spots++;
            else plan.Tags++;
        }
    }

    // On a clean duplicate, one native copy preserves repeated tags, elbows and stair spots.
    // Revit may silently omit annotations or change references, so compare every host before accepting.
    private bool CopyOnSameLevel(ViewPlan source, List<Element> originals)
    {
        var targetIds = new HashSet<ElementId>(new FilteredElementCollector(Doc, View.Id).WhereElementIsNotElementType().ToElementIds());
        string Signature(Element mark)
        {
            var (host, point, _, _) = ReadMark(mark);
            if (!targetIds.Contains(host.Id)) throw new InvalidOperationException($"Элемент {host.Id} вне вида.");
            return $"{mark.GetTypeId()}:{host.Id}:{Math.Round(point.X, 5)}:{Math.Round(point.Y, 5)}";
        }
        bool copied = plan.TryCreate("Копирование комплектом, переход к поштучной расстановке", () =>
        {
            var expected = originals.Select(Signature).OrderBy(x => x).ToList();
            using var options = new CopyPasteOptions();
            var ids = ElementTransformUtils.CopyElements(source, originals.Select(e => e.Id).ToList(), View, Transform.Identity, options);
            Doc.Regenerate();
            var result = ids.Select(Doc.GetElement).Where(e => e != null).ToList();
            if (result.Count != originals.Count || result.Any(e => e.OwnerViewId != View.Id) ||
                !expected.SequenceEqual(result.Select(Signature).OrderBy(x => x)))
                throw new InvalidOperationException("Состав или привязки копии изменились.");
            foreach (var tag in result.OfType<IndependentTag>()) placed.Add((tag, ReadMark(tag).Host.Id));
        });
        if (!copied) return false;
        plan.Spots += originals.OfType<SpotDimension>().Count();
        plan.Tags += originals.Count(e => e is not SpotDimension);
        return true;
    }

    private (Element Host, PlanPoint Point, bool Leader, TagOrientation Orientation) ReadMark(Element mark)
    {
        switch (mark)
        {
            case RoomTag room when !room.IsTaggingLink && room.Room != null:
                return (room.Room, plan.Project(room.TagHeadPosition), room.HasLeader, TagOrientation.Horizontal);
            case IndependentTag tag:
#if REVIT2022_OR_GREATER
                var ids = tag.GetTaggedLocalElementIds();
                if (ids.Count != 1) break;
                var id = ids.First();
#else
                var id = tag.TaggedLocalElementId;
#endif
                if (Doc.GetElement(id) is Element host)
                    return (host, plan.Project(tag.TagHeadPosition), tag.HasLeader, tag.TagOrientation);
                break;
            case SpotDimension spot when spot.References.Size == 1:
                if (Doc.GetElement(spot.References.get_Item(0)) is Element support)
                    return (support, plan.Project(spot.Origin), false, TagOrientation.Horizontal);
                break;
        }
        throw new InvalidOperationException("Нет однозначной локальной привязки к элементу или полу.");
    }

    private Element Match(Element host, ViewPlan source, List<Element> candidates)
    {
        var same = candidates.FirstOrDefault(e => e.Id == host.Id);
        if (same != null) return same;
        var point = Anchor(host, source);
        bool Coincides(Element e)
        {
            if (e is Room room && room.Location is LocationPoint location)
                return room.IsPointInRoom(new XYZ(point.X, point.Y, location.Point.Z));
            if (e.GetTypeId() != host.GetTypeId()) return false;
            if (e is Floor floor)
                return HostObjectUtils.GetTopFaces(floor).Any(r =>
                    floor.GetGeometryObjectFromReference(r) is PlanarFace face &&
                    face.Project(new XYZ(point.X, point.Y, face.Origin.Z))?.Distance < 0.5 / 304.8);
            var delta = point - Anchor(e, View);
            return Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y) < 20 / 304.8;
        }
        var hits = candidates.Where(Coincides).Take(2).ToList();
        if (hits.Count != 1) throw new InvalidOperationException($"Нет однозначного совпадения для ID {host.Id}.");
        return hits[0];
    }
}
