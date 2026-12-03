#if REVIT2024_OR_GREATER && NET48
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using static TrueBIM.App.Modules.SlabReinforcement.SlabGeometry;

namespace TrueBIM.App.Modules.SlabReinforcement;

internal static class OpeningPierFrames
{
    private static readonly Guid SchemaId = new("A38F3AC7-F91B-4A01-8DDA-60F90DB59205");
    private static readonly Guid FloorChoiceId = new("FC9FB6A8-3EEE-4546-B2D1-8B116A2F0C1C");
    private const string Host = "SlabUniqueId", Pair = "OpeningPair", DefaultType = "DefaultType";
    private static readonly Guid ByLength = new("6983869e-6c04-47b4-9823-7c33e90575a5");
    private static readonly Guid InstanceLength = new("28a4b6e8-067a-4dec-9956-6f954a30a774");
    private const double Cover = 20 * Mm;

    internal static bool IsMetreType(FamilySymbol type) =>
        type.Family.FamilyPlacementType == FamilyPlacementType.WorkPlaneBased && !type.Family.IsInPlace &&
        type.get_Parameter(ByLength)?.AsInteger() == 1;

    private static List<FamilyInstance> Existing(Floor floor) =>
        SlabReinforcementService.Tagged(floor, SchemaId).OfType<FamilyInstance>().ToList();

    internal static bool HasFrames(Floor floor) => Existing(floor).Count > 0;

    internal static FamilySymbol? PreviousDefault(Floor floor)
    {
        var schema = Schema.Lookup(FloorChoiceId);
        if (schema != null)
        {
            var choice = floor.GetEntity(schema);
            if (choice.IsValid() && floor.Document.GetElement(choice.Get<ElementId>(DefaultType)) is FamilySymbol type)
                return type;
        }
        // Older files only recorded the default type on successfully placed frames.
        var old = Existing(floor).FirstOrDefault();
        return old == null ? null : floor.Document.GetElement(Value(old, DefaultType)) as FamilySymbol;
    }

    private static void RememberFloorChoice(Floor floor, FamilySymbol selected, List<string> warnings)
    {
        var schema = Schema.Lookup(FloorChoiceId);
        if (schema == null)
        {
            using var builder = new SchemaBuilder(FloorChoiceId);
            builder.SetSchemaName("TrueBIMSlabPierFrameChoice");
            builder.AddSimpleField(DefaultType, typeof(ElementId));
            schema = builder.Finish();
        }
        var choice = floor.GetEntity(schema);
        if (choice.IsValid() && choice.Get<ElementId>(DefaultType) == selected.Id) return;
        var doc = floor.Document;
        if (doc.IsWorkshared && WorksharingUtils.GetCheckoutStatus(doc, floor.Id) == CheckoutStatus.OwnedByOtherUser)
        {
            warnings.Add($"Выбор типа каркаса для плиты {floor.Id} не записан: плитой владеет другой пользователь.");
            return;
        }
        var entity = new Entity(schema);
        entity.Set(DefaultType, selected.Id);
        floor.SetEntity(entity);
    }

    private static string Value(FamilyInstance frame, string field) =>
        frame.GetEntity(Schema.Lookup(SchemaId)).Get<string>(field);

    private static void Remember(FamilyInstance frame, Floor floor, string pair, FamilySymbol selected)
    {
        var schema = Schema.Lookup(SchemaId);
        if (schema == null)
        {
            var builder = new SchemaBuilder(SchemaId);
            builder.SetSchemaName("TrueBIMSlabPierFrame");
            foreach (string field in new[] { Host, Pair, DefaultType }) builder.AddSimpleField(field, typeof(string));
            schema = builder.Finish();
        }
        var entity = new Entity(schema);
        entity.Set(Host, floor.UniqueId);
        entity.Set(Pair, pair);
        entity.Set(DefaultType, selected.UniqueId);
        frame.SetEntity(entity);
    }

    internal static int Place(Floor floor, SlabGeometry g, OpeningSettings settings,
        List<(string Source, OpeningPier Pier)> piers, List<string> warnings)
    {
        var doc = floor.Document;
        var old = Existing(floor);
        var reference = HostObjectUtils.GetTopFaces(floor).Single();
        var selected = settings.FrameType;
        var concrete = new Lazy<Solid>(() => SlabBands.CoveredSolid(g, Cover));
        int count = 0;
        foreach (var (source, pier) in piers)
        {
            if (selected == null) throw new InvalidOperationException("Выберите тип каркаса.");
            // A cutter family can form multiple holes. Match the closest previous instance for this pair.
            var previous = old.Where(f => Value(f, Pair) == source && f.Location is LocationPoint)
                .OrderBy(f => g.OnTop(((LocationPoint)f.Location).Point).DistanceTo(pier.Center)).FirstOrDefault();
            if (previous != null) old.Remove(previous);
            var previousId = previous?.Id;
            var symbol = previous != null && previous.Symbol.UniqueId != Value(previous, DefaultType) && IsMetreType(previous.Symbol)
                ? previous.Symbol : selected;
            string location = $"Перешеек {pier.Width / Mm:F1} мм, центр ({g.Coord(pier.Center, g.X) / Mm:F0}, {g.Coord(pier.Center, g.Y) / Mm:F0}) мм";
            using var tx = new SubTransaction(doc);
            tx.Start();
            try
            {
                if (previous != null && (previous.Pinned || previous.GroupId != ElementId.InvalidElementId))
                    throw new InvalidOperationException("Прежний каркас закреплён или входит в группу.");
                if (!IsMetreType(symbol)) throw new InvalidOperationException("Выберите тип каркаса с учётом в погонных метрах.");
                XYZ across = (pier.Second - pier.First).Normalize(), along = g.N.CrossProduct(across);
                if (!symbol.IsActive) { symbol.Activate(); doc.Regenerate(); }
                FamilyInstance frame;
                if (previous != null && previous.Symbol.Id == symbol.Id)
                    frame = previous;
                else
                {
                    if (previous != null) doc.Delete(previous.Id);
                    frame = doc.Create.NewFamilyInstance(reference, pier.Center, along, symbol);
                }
                var geometry = new FrameGeometry(frame, g.N);
                var availableHeight = g.Thickness - 2 * Cover;
                double height = geometry.Span(g.N);
                if (height > availableHeight + Tolerance)
                    throw new ClearanceException($"Высота каркаса {height / Mm:F1} мм. В плите {g.Thickness / Mm:F1} мм при слое 20 мм сверху и снизу доступно {availableHeight / Mm:F1} мм.");
                var origin = ((LocationPoint)frame.Location).Point;
                var direction = geometry.LongAxis;
                double angle = Math.Atan2(g.N.DotProduct(direction.CrossProduct(along)), direction.DotProduct(along));
                if (angle > Math.PI / 2) angle -= Math.PI;
                if (angle < -Math.PI / 2) angle += Math.PI;
                if (Math.Abs(angle) > 1e-8)
                {
                    ElementTransformUtils.RotateElement(doc, frame.Id, Line.CreateUnbound(origin, g.N), angle);
                    geometry = new FrameGeometry(frame, g.N);
                }
                var offset = frame.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM);
                double dz = -g.Thickness + Cover - geometry.Vertices.Min(p => g.Coord(p, g.N));
                if (Math.Abs(dz) > Tolerance && (offset == null || offset.IsReadOnly || !offset.Set(offset.AsDouble() + dz)))
                    throw new InvalidOperationException("У типоразмера недоступно смещение по высоте.");
                double anchor = SlabLayoutRules.OpeningAnchor(geometry.LongDiameter / Mm, settings.Rs, settings.Rbt) * Mm;
                var span = FitLength(frame, g, pier, along, across, anchor, concrete);
                Remember(frame, floor, source, selected);
                tx.Commit();
                count++;
                if (span.Trimmed)
                    warnings.Add($"{location}. Каркас подрезан до {span.Length / Mm:F1} мм. Укорочение концов {(span.Start - span.RequestedStart) / Mm:F1} и {(span.RequestedEnd - span.End) / Mm:F1} мм, защитный слой 20 мм.");
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is Autodesk.Revit.Exceptions.InvalidOperationException ||
                ex is Autodesk.Revit.Exceptions.ArgumentException)
            {
                tx.RollBack();
                if (ex is ClearanceException && previousId != null) doc.Delete(previousId);
                // Rolling back a hosted family can invalidate the native geometry of its floor.
                g = new SlabGeometry(floor, g.X);
                reference = HostObjectUtils.GetTopFaces(floor).Single();
                warnings.Add(location + $" · {symbol.FamilyName} / {symbol.Name}. {ex.Message}" +
                    (previousId != null && ex is not ClearanceException ? " Сохранён прежний каркас." : " Каркас пропущен."));
            }
        }
        foreach (var obsolete in old)
        {
            if (obsolete.Pinned || obsolete.GroupId != ElementId.InvalidElementId)
                warnings.Add($"Каркас {obsolete.Id} закреплён или входит в группу. Проверьте прежний перешеек.");
            else doc.Delete(obsolete.Id);
        }
        if (selected != null && piers.Count > 0) RememberFloorChoice(floor, selected, warnings);
        return count;
    }

    private sealed class ClearanceException(string message) : InvalidOperationException(message) { }

    private static PierFrameSpan FitLength(FamilyInstance frame, SlabGeometry g, OpeningPier pier, XYZ along,
        XYZ across, double anchor, Lazy<Solid> concrete)
    {
        var length = frame.get_Parameter(InstanceLength);
        if (length == null || length.IsReadOnly || length.Definition.GetDataType() != SpecTypeId.Length)
            throw new InvalidOperationException("У экземпляра недоступен параметр «• Сборка • Длина».");
        var span = PierFrameSpan.Anchored(g, pier, along, anchor);
        // A shorter family may redistribute its transverse bars and shift the balanced position.
        // Recheck the regenerated solids before accepting either the full length or a trim.
        for (int attempt = 0; ; attempt++)
        {
            if (Math.Abs(length.AsDouble() - span.Length) > Tolerance && !length.Set(span.Length))
                throw new InvalidOperationException("Revit не принял расчётную длину каркаса.");
            var geometry = new FrameGeometry(frame, g.N);
            if (Math.Abs(geometry.Span(along) - span.Length) > Tolerance)
                throw new InvalidOperationException("Фактическая длина стержней отличается от расчётной длины каркаса.");
            XYZ shift;
            using (var footprint = new PierFrameFootprint(geometry.Solids, g, pier))
                shift = footprint.Center(g, along, span.Middle);
            if (shift.GetLength() > Tolerance)
            {
                ElementTransformUtils.MoveElement(frame.Document, frame.Id, shift);
                geometry = new FrameGeometry(frame, g.N);
            }
            if (geometry.Vertices.Any(p => g.Coord(p, g.N) > -Cover + Tolerance ||
                g.Coord(p, g.N) < -g.Thickness + Cover - Tolerance))
                throw new ClearanceException("Не обеспечен защитный слой по высоте каркаса.");
            using var positioned = new PierFrameFootprint(geometry.Solids, g, pier);
            var gaps = positioned.Gaps(XYZ.Zero);
            if (Math.Abs(gaps.Left - gaps.Right) > Tolerance)
                throw new InvalidOperationException("Привязки семейства не позволяют уравнять зазоры до поверхностей стержней.");
            bool fitsPier = Math.Min(gaps.Left, gaps.Right) >= Cover - 1e-8;
            if (fitsPier && positioned.FitsSlab(g, Cover)) return span;
            if (attempt < 2)
            {
                var shorter = span.Trim(g, pier.Center, along, across, positioned.TransverseRange(g), concrete.Value);
                if (shorter.Length > frame.Document.Application.ShortCurveTolerance && shorter.Length < span.Length - Tolerance)
                {
                    span = shorter;
                    continue;
                }
            }
            if (!fitsPier)
                throw new ClearanceException($"Зазоры до стержней {gaps.Left / Mm:F2} и {gaps.Right / Mm:F2} мм, требуется не менее 20 мм.");
            throw new ClearanceException("Не обеспечен защитный слой каркаса у границы бетона.");
        }
    }

    private sealed class FrameGeometry
    {
        internal List<Solid> Solids { get; } = new();
        internal List<XYZ> Vertices { get; } = new();
        internal XYZ LongAxis { get; }
        internal double LongDiameter { get; }
        internal double Span(XYZ axis) => Vertices.Max(p => p.DotProduct(axis)) - Vertices.Min(p => p.DotProduct(axis));

        internal FrameGeometry(FamilyInstance frame, XYZ normal)
        {
            frame.Document.Regenerate();
            Solids.AddRange(SlabFrames.Solids(frame));
            var cylinders = Solids.SelectMany(s => s.Faces.OfType<CylindricalFace>()).ToList();
            var longitudinal = cylinders.Where(c => Math.Abs(c.Axis.DotProduct(normal)) < .00001)
                .OrderByDescending(c => c.Area / c.get_Radius(0).GetLength()).FirstOrDefault();
            if (longitudinal == null || !cylinders.Any(c => Math.Abs(c.Axis.DotProduct(normal)) > .99999))
                throw new InvalidOperationException("В семействе не определены оси продольных и поперечных стержней плоского каркаса.");
            LongAxis = longitudinal.Axis;
            LongDiameter = 2 * cylinders.Where(c => Math.Abs(c.Axis.DotProduct(LongAxis)) > .99999)
                .Max(c => c.get_Radius(0).GetLength());
            foreach (var solid in Solids)
            foreach (Edge edge in solid.Edges) Vertices.AddRange(edge.Tessellate());
        }

    }
}
#endif
