using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using TrueBIM.App.Modules.BimTools.AutoTags.Services;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed class PlanMarks(PlanContext plan)
{
    private readonly AutoTagPlacementService placement = new();
    private readonly List<(IndependentTag Tag, ElementId Host)> placed = [];
    private Document Doc => plan.Document;
    private ViewPlan View => plan.View;

    private sealed record Pending(Element Tag, Element Host, XYZ Anchor, PlanRole Role, string Label);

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
        var spots = new List<(Floor Floor, ElementType Type, string Label)>();
        foreach (var choice in settings.Choices)
        {
            plan.Progress?.Invoke(choice.Rule.Title);
            var rule = choice.Rule;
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
                    spots.Add(((Floor)host, choice.Type, label));
                    continue;
                }
                Pending? item = null;
                if (!plan.TryCreate(label, () =>
                {
                    var anchor = Anchor(host, View);
                    var vertical = Vertical(host) && rule.Role is PlanRole.Door or PlanRole.Curtain or PlanRole.Window;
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
        Arrange(pending);
        foreach (var (floor, type, label) in spots)
            if (plan.TryCreate(label, () => PlaceSpot(floor, type, null))) plan.Spots++;
    }

    private void Arrange(List<Pending> items)
    {
        if (items.Count == 0) return;
        plan.Progress?.Invoke("Проверка габаритов и разноска марок");
        Doc.Regenerate();
        var measured = items.Where(e => e.Tag.IsValidObject)
            .Select(e => (Item: e, Bounds: plan.Bounds(e.Tag))).ToList();
        var rejected = new List<ElementId>();
        foreach (var (item, bounds) in measured)
        {
            var centre = plan.Project(item.Anchor);
            var room = item.Host as Room;
            bool Inside(PlanPoint p) => room == null || p == centre || room.IsPointInRoom(plan.Point(p, item.Anchor.Z));
            bool NeedsLeader(PlanPoint p) => !Inside(p) ||
                item.Role is PlanRole.Wall or PlanRole.Opening or PlanRole.SlabOpening ||
                room == null && (Math.Abs(p.X - centre.X) + Math.Abs(p.Y - centre.Y)) > 12 * plan.Paper;
            var head = plan.Project(item.Tag is RoomTag t ? t.TagHeadPosition : ((IndependentTag)item.Tag).TagHeadPosition);
            if (!bounds.HasValue)
            {
                plan.Issues.Add($"{item.Label} · Revit не определил границы марки.");
                rejected.Add(item.Tag.Id);
                continue;
            }

            var relative = bounds.Value.Shift(-head.X, -head.Y);
            if (item.Tag is IndependentTag independent && item.Role is PlanRole.Opening or PlanRole.SlabOpening)
            {
                // In some "with shelf" families the invisible vertical reference lines
                // extend well beyond the printed label. Always cover the printed width.
                var half = Math.Max(2.5, independent.TagText.TrimEnd('-').Length * 0.85) * plan.Paper;
                relative = new(Math.Min(relative.Left, -half), relative.Bottom, Math.Max(relative.Right, half), relative.Top);
            }
            var routed = item.Tag is IndependentTag && item.Role is PlanRole.Opening or PlanRole.SlabOpening;
            var start = centre;
            if (routed && plan.Bounds(item.Host) is { } hostBox)
                start = new((hostBox.Left + hostBox.Right) / 2, (hostBox.Bottom + hostBox.Top) / 2);
            PlanPoint Elbow(PlanPoint p) => !routed ? p :
                p.Shift(start.X < p.X ? relative.Left - plan.Paper : relative.Right + plan.Paper, 0);
            bool Allowed(PlanPoint p)
            {
                if (!NeedsLeader(p)) return true;
                var bend = Elbow(p);
                return plan.Layout.LeaderFits(start, bend) && plan.Layout.LeaderFits(bend, p);
            }
            var point = plan.Layout.Find(centre, relative, Vertical(item.Host), room != null || item.Host is Floor,
                p => Inside(p) && Allowed(p));
            if (point == null && room != null)
                point = plan.Layout.Find(centre, relative, false, false, Allowed);
            if (!point.HasValue)
            {
                plan.Issues.Add($"{item.Label} · нет места без наложения на размеры, марки или геометрию.");
                rejected.Add(item.Tag.Id);
                continue;
            }
            var leader = NeedsLeader(point.Value);
            if (!plan.TryCreate(item.Label, () =>
            {
                var target = plan.Point(point.Value, View.GenLevel.ProjectElevation);
                if (item.Tag is IndependentTag tag)
                {
                    if (leader) tag.HasLeader = true;
                    tag.TagHeadPosition = target;
                    if (routed && leader)
                    {
                        var elbow = plan.Point(Elbow(point.Value), target.Z);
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
                    if (leader) roomTag.HasLeader = true;
                    if (leader || point.Value != head) roomTag.TagHeadPosition = target;
                }
            }))
            {
                rejected.Add(item.Tag.Id);
                continue;
            }
            plan.Layout.Reserve(relative.Shift(point.Value.X, point.Value.Y));
            if (leader)
            {
                var bend = Elbow(point.Value);
                plan.Layout.Leader(start, bend);
                plan.Layout.Leader(bend, point.Value);
            }
        }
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

    private void PlaceSpot(Floor floor, ElementType type, PlanPoint? desired)
    {
        var top = Top(floor, desired);
        var p = top.Point;
        if (!desired.HasValue)
        {
            var face = (PlanarFace)floor.GetGeometryObjectFromReference(top.Reference);
            var centre = plan.Layout.Find(plan.Project(p), 22, 10, false, true,
                candidate => face.Project(plan.Point(candidate, top.Point.Z))?.Distance < 0.5 / 304.8);
            if (!centre.HasValue) throw new InvalidOperationException("Нет свободного места для отметки на полу.");
            p = plan.Point(centre.Value, top.Point.Z);
        }
        var spot = Doc.Create.NewSpotElevation(View, top.Reference, p, p, p, p, false)
            ?? throw new InvalidOperationException("Не удалось поставить отметку.");
        if (spot.GetTypeId() != type.Id) spot.ChangeTypeId(type.Id);
        Doc.Regenerate();
        if (plan.Bounds(spot) is not { } box || !desired.HasValue && !plan.Layout.Free(box))
            throw new InvalidOperationException("Границы отметки пересекают оформление или модель.");
        plan.Layout.Reserve(box);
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
