using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using static Autodesk.Revit.DB.BuiltInCategory;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal enum PlanRole
{
    Room, Apartment, Floor, Door, FireRating, Window, Sill, Grille, Curtain, Panel, Shaft, Cabinet,
    Wall, Opening, SlabOpening, Equipment, Elevation
}

internal sealed record PlanRule(PlanRole Role, string Title, BuiltInCategory Host, BuiltInCategory Tag,
    string Hint = "", string Filter = "")
{
    public bool Applies(bool masonry) => Role switch
    {
        PlanRole.Door or PlanRole.Elevation => true,
        PlanRole.Wall or PlanRole.Opening or PlanRole.SlabOpening or PlanRole.Equipment => masonry,
        _ => !masonry
    };

    public bool Matches(Element element, string filter)
    {
        if (PlanContext.CategoryOf(element) != Host) return false;
        if (element is Wall wall && (wall.WallType.Kind == WallKind.Curtain) != (Role == PlanRole.Curtain)) return false;
        if (Role == PlanRole.FireRating && !PlanRules.HasFireRating(element)) return false;
        if (Role is PlanRole.Opening or PlanRole.SlabOpening && element is FamilyInstance opening)
        {
            bool slab = opening.Host is Floor || opening.Symbol.FamilyName.IndexOf("перекрыт", StringComparison.OrdinalIgnoreCase) >= 0;
            if (slab != (Role == PlanRole.SlabOpening)) return false;
        }
        var name = element is FamilyInstance fi ? fi.Symbol.FamilyName + " " + fi.Name : element.Name;
        return PlanLayout.MatchesFilter(name, filter);
    }
}

internal sealed record TagChoice(PlanRule Rule, ElementType Type, string Filter);

internal sealed record PlanSettings(List<TagChoice> Choices, string ApartmentParameter,
    bool SelectionOnly, bool Grids, bool WallChains, bool PickChain, DimensionType? DimensionType,
    double Offset, double Spacing, ViewPlan? Sample, bool RepeatDimensions, bool EveryFloor, string FacadeFilter,
    bool Details = false, bool Revisions = false, bool EntryNumbers = false,
    bool BelowPartitionCut = false, bool PairSlabOpenings = false, ViewPlan? CorridorSource = null,
    bool CorridorSheets = false);

internal static class PlanRules
{
    private const string DoorFilter = "двер|однопольн|двупольн|door|ДВ-|ДН-|ДПС";
    public const string MasonryDoorFilter = DoorFilter + "|проём|проем|opening";

    public static readonly PlanRule[] All =
    [
        new(PlanRole.Room, "Помещения", OST_Rooms, OST_RoomTags, "номер"),
        new(PlanRole.Apartment, "Квартиры", OST_Rooms, OST_RoomTags, "квартира · (рамка) тип / площади|кварт"),
        new(PlanRole.Floor, "Пол в каждом помещении", OST_Floors, OST_FloorTags, "пол", "пол"),
        new(PlanRole.Floor, "Пол по помещению", OST_Rooms, OST_RoomTags, "пол"),
        new(PlanRole.Door, "Двери и проёмы", OST_Doors, OST_DoorTags, "марка", DoorFilter + "|!проём|!проем|!opening"),
        new(PlanRole.FireRating, "Огнестойкость дверей", OST_Doors, OST_DoorTags, "огнестой|EI", "двер|door|ДПС|пожар"),
        new(PlanRole.Window, "Окна", OST_Windows, OST_WindowTags, "марка типа|маркировка типоразмера", "!подокон|!экран"),
        new(PlanRole.Sill, "Подоконники", OST_Windows, OST_WindowTags, "(без полки) марка", "подокон"),
        new(PlanRole.Grille, "Решётки", OST_GenericModel, OST_GenericModelTags, "модель · (без полки) маркировка типоразмера", "решёт|решет"),
        new(PlanRole.Curtain, "Витражи", OST_Walls, OST_WallTags, "витраж", "витраж|curtain"),
        new(PlanRole.Panel, "Панели витражей", OST_CurtainWallPanels, OST_CurtainWallPanelTags),
        new(PlanRole.Shaft, "Инженерные шахты", OST_GenericModel, OST_GenericModelTags, "шахт", "шахт"),
        new(PlanRole.Shaft, "Шахты по помещению", OST_Rooms, OST_RoomTags, "шахт", "шахт"),
        new(PlanRole.Cabinet, "Пожарные шкафы", OST_SpecialityEquipment, OST_SpecialityEquipmentTags, "", "пожар|шкаф ПК"),
        new(PlanRole.Cabinet, "Шкафы · оборудование", OST_MechanicalEquipment, OST_MechanicalEquipmentTags, "", "пожар|шкаф ПК"),
        new(PlanRole.Cabinet, "Шкафы · обобщённые", OST_GenericModel, OST_GenericModelTags, "", "пожар|шкаф ПК"),
        new(PlanRole.Wall, "Стены и перегородки", OST_Walls, OST_WallTags, "марка", "перегород|шахт|зашив|стен|изоляц"),
        new(PlanRole.Opening, "Отверстия в стенах", OST_GenericModel, OST_GenericModelTags, "отверстие · (с полкой) марка|отверст|проём|проем", "отверст|проём|проем|отв_"),
        new(PlanRole.SlabOpening, "Отверстия в плитах", OST_GenericModel, OST_GenericModelTags, "модель · (с полкой) марка", "отверст|проём|проем|отв_"),
        new(PlanRole.Equipment, "Отверстия · оборудование", OST_MechanicalEquipment, OST_MechanicalEquipmentTags, "", "отверст|проём|проем"),
        new(PlanRole.Elevation, "Отметки уровня", OST_Floors, OST_SpotElevations, "(пск) рамка|рамка", "пол")
    ];

    public static IEnumerable<BuiltInCategory> ModelCategories => All.Select(r => r.Host);

    public static string ParameterText(Element element, string parameter)
    {
        var value = element.LookupParameter(parameter);
        return (value?.AsString() ?? value?.AsValueString() ?? "").Trim();
    }

    public static bool HasFireRating(Element door)
    {
        var type = door.Document.GetElement(door.GetTypeId());
        foreach (var source in new[] { type, door })
        {
            if (source == null) continue;
            var rating = source.get_Parameter(BuiltInParameter.FIRE_RATING)?.AsString();
            if (IsRating(rating)) return true;
            foreach (Parameter p in source.Parameters)
            {
                if (p.Definition.Name.IndexOf("огнестойк", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    IsRating(p.AsString() ?? p.AsValueString())) return true;
            }
        }
        return false;
    }

    private static bool IsRating(string? text) => !string.IsNullOrWhiteSpace(text) &&
        text!.Trim() is not ("-" or "—" or "0" or "Нет" or "нет");

    private static void FilterHighOpenings(PlanContext plan, List<Element> all)
    {
        using var range = plan.View.GetViewRange();
        if (plan.Document.GetElement(range.GetLevelId(PlanViewPlane.CutPlane)) is not Level level) return;
        var cut = level.ProjectElevation + range.GetOffset(PlanViewPlane.CutPlane);
        var skipped = new List<ElementId>();
        foreach (var hole in all.OfType<FamilyInstance>())
        {
            // These families are inserted on the storey datum, even if the
            // void is near the ceiling. Neither the box nor Location.Z gives its sill.
            if (hole.Host is not Wall wall || plan.Document.GetElement(hole.LevelId) is not Level floor ||
                hole.LookupParameter("Смещение от уровня этажа") is not
                    { HasValue: true, StorageType: StorageType.Double } offset) continue;
            if (PlanLayout.AboveBrickPartitionCut(wall.Name, floor.ProjectElevation + offset.AsDouble(), cut))
                skipped.Add(hole.Id);
        }
        if (skipped.Count == 0) return;
        all.RemoveAll(e => skipped.Contains(e.Id));
        plan.Issues.Add($"Выше среза в кирпичных перегородках · без марки по настройке ({skipped.Count}) · ID {string.Join(", ", skipped)}");
    }

    private static void PairSlabOpenings(PlanContext plan, List<Element> all, ElementId type)
    {
        var candidates = all.OfType<FamilyInstance>().Where(h => h.Location is LocationPoint)
            .Select(h => (Hole: h, Box: plan.Bounds(h),
                Mark: h.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString()?.Trim(),
                Note: h.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString(),
                Bounds: h.get_BoundingBox(null)))
            .Where(x => x.Box.HasValue && x.Bounds != null && !string.IsNullOrWhiteSpace(x.Mark))
            .GroupBy(x => (x.Mark, x.Note, x.Hole.LevelId, x.Hole.Host?.Id, x.Hole.Symbol.Id,
                Bottom: Math.Round(x.Bounds.Min.Z * 304.8), Top: Math.Round(x.Bounds.Max.Z * 304.8)));
        var skip = new HashSet<ElementId>();
        foreach (var group in candidates)
        {
            // Only isolated pairs. A row of three or more may need separate
            // callouts. Preserve either member if it was already tagged.
            var items = group.OrderBy(x => Math.Round(x.Box!.Value.Left * 304.8)).ThenBy(x => x.Box!.Value.Bottom).ToList();
            var matches = items.Select(a => items.Where(b => b.Hole.Id != a.Hole.Id &&
                PlanLayout.PairedHoles(a.Box!.Value, b.Box!.Value, plan.Paper)).Take(2).ToList()).ToList();
            for (int i = 0; i < items.Count; i++)
            {
                if (matches[i].Count != 1) continue;
                var other = matches[i][0];
                int j = items.IndexOf(other);
                if (j <= i || matches[j].Count != 1) continue;
                var a = items[i].Hole.Id;
                var b = other.Hole.Id;
                if (plan.Tagged.Contains((b, type))) (a, b) = (b, a);
                if (plan.Tagged.Contains((b, type))) continue;
                skip.Add(b);
                plan.Issues.Add($"Парные отверстия в плите «{other.Mark}» · одна марка на ID {a}, второе отверстие ID {b}.");
            }
        }
        all.RemoveAll(e => skip.Contains(e.Id));
    }

    public static List<Element> Targets(PlanContext plan, TagChoice choice, PlanSettings settings)
    {
        var all = plan.Visible.Where(e => choice.Rule.Matches(e, choice.Filter)).ToList();
        if (choice.Rule.Role == PlanRole.Opening)
        {
            // The view range can also show wall penetrations from the
            // floor below. Slab openings are handled by a separate rule.
            all.RemoveAll(e => e is FamilyInstance { Host: Wall } instance &&
                plan.Document.GetElement(instance.LevelId) is Level level &&
                Math.Abs(level.ProjectElevation - plan.View.GenLevel.ProjectElevation) > 0.5 / 304.8);
        }
        if (choice.Rule.Role == PlanRole.Apartment)
        {
            var rooms = new List<Element>();
            foreach (var group in all.Cast<Room>().GroupBy(r => ParameterText(r, settings.ApartmentParameter)))
            {
                if (string.IsNullOrWhiteSpace(group.Key) || group.Key is "0" or "-" or "—" or "МОП") continue;
                if (settings.SelectionOnly && !group.Any(r => plan.Selection.Contains(r.Id))) continue;
                if (group.Any(r => plan.Tagged.Contains((r.Id, choice.Type.Id))))
                {
                    plan.Existing++;
                    continue;
                }
                rooms.Add(group.Where(r => !settings.SelectionOnly || plan.Selection.Contains(r.Id))
                    .OrderByDescending(r => r.Area).First());
            }
            return rooms;
        }
        if (settings.SelectionOnly) all.RemoveAll(e => !plan.Selection.Contains(e.Id));
        if (choice.Rule.Role == PlanRole.Opening && settings.BelowPartitionCut)
            FilterHighOpenings(plan, all);
        if (choice.Rule.Role == PlanRole.SlabOpening && settings.PairSlabOpenings)
            PairSlabOpenings(plan, all, choice.Type.Id);
        if (choice.Rule.Role == PlanRole.Wall && choice.Type.Name == "(Рамка) Марка типа" &&
            choice.Type.FamilyName == "(Марка) Стена")
        {
            // This tag reads the type mark. Avoid hundreds of empty annotations and regenerations.
            foreach (var group in all.GroupBy(w => w.GetTypeId()).ToList())
            {
                var type = plan.Document.GetElement(group.Key);
                if (PlanLayout.HasWallTypeMark(type.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_MARK)?.AsString())) continue;
                plan.Issues.Add($"Стены «{type.Name}» ({group.Count()}) · марка типа не заполнена или содержит прочерк.");
                all.RemoveAll(w => w.GetTypeId() == group.Key);
            }
        }
        return all;
    }
}
