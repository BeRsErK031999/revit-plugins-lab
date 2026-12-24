#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using KR.Rebar.Slabs.OpeningReview;
using static KR.Rebar.Revit2024.OpeningReview.SlabGeometry;

namespace KR.Rebar.Revit2024.OpeningReview;

internal sealed record PierFramePlacement(XYZ Start, XYZ End, string TypeName, string Action,
    double LengthMm, double WidthMm, double HeightMm);

internal sealed class PierFrameReview
{
    internal int Added { get; set; }
    internal int Updated { get; set; }
    internal int Removed { get; set; }
    internal int Kept { get; set; }
    internal List<PierFramePlacement> Items { get; } = new();
    internal Dictionary<string, string> Expected { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, (PierFramePlacement Shape, XYZ Normal)> Geometry { get; } = new(StringComparer.Ordinal);

    internal void Verify(Floor floor) => OpeningPierFrames.Verify(floor, this);
}

internal static class OpeningPierFrames
{
    // Never claim frames or defaults belonging to the original TrueBIM command.
    private static readonly Guid TrueBimSchema = new("A38F3AC7-F91B-4A01-8DDA-60F90DB59205");
    private static readonly Guid SchemaId = new("528db619-6d65-41ae-9240-0b303e40660a");
    private static readonly Guid FloorChoiceId = new("90e1a7ad-669b-43e9-9d6f-64e76184a044");
#if KR_REBAR_INTEGRATION_PROBE
    private static readonly Guid ApplicationId = new("67b22c86-b1c6-44bd-8348-a946704f2d59");
#else
    private static readonly Guid ApplicationId = new("33a29403-6fbc-4a92-a616-bd7c48db46ab");
#endif
    private const string Host = "SlabUniqueId", Pair = "OpeningPair", DefaultType = "DefaultType",
        Identity = "FrameUniqueId", State = "Placement", ActualType = "ActualType", Roster = "FrameRoster";
    private static readonly Guid ByLength = new("6983869e-6c04-47b4-9823-7c33e90575a5");
    private static readonly Guid InstanceLength = new("28a4b6e8-067a-4dec-9956-6f954a30a774");
    private const double Cover = 20 * Mm;

    internal static bool IsMetreType(FamilySymbol type) =>
        type.Family.FamilyPlacementType == FamilyPlacementType.WorkPlaneBased && !type.Family.IsInPlace &&
        type.get_Parameter(ByLength) is { StorageType: StorageType.Integer } mode && mode.AsInteger() == 1;

    private static Schema? Metadata(bool floor, bool create)
    {
        Guid id = floor ? FloorChoiceId : SchemaId;
        string name = floor ? "KRRebarPierFrameChoiceV1" : "KRRebarPierFrameV1";
        var schema = Schema.Lookup(id);
        if (schema == null && create)
        {
            using var builder = new SchemaBuilder(id);
            builder.SetSchemaName(name);
            builder.SetApplicationGUID(ApplicationId);
            builder.SetVendorId("KRBR");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Application);
            if (floor)
            {
                builder.AddSimpleField(DefaultType, typeof(ElementId));
                builder.AddSimpleField(Host, typeof(string));
                builder.AddSimpleField(Roster, typeof(string));
            }
            else foreach (string field in new[] { Host, Pair, DefaultType, Identity, State, ActualType })
                builder.AddSimpleField(field, typeof(string));
            schema = builder.Finish();
        }
        if (schema != null && (schema.SchemaName != name || schema.ApplicationGUID != ApplicationId ||
            schema.WriteAccessLevel != AccessLevel.Application || !schema.ReadAccessGranted() || !schema.WriteAccessGranted()))
            throw new InvalidOperationException("Конфликт меток каркасов KR.Rebar. Проверьте регистрацию надстройки.");
        return schema;
    }

    private static void CheckEditable(Element e)
    {
        if (e.Pinned || e.GroupId != ElementId.InvalidElementId || e.AssemblyInstanceId != ElementId.InvalidElementId)
            throw new InvalidOperationException($"Элемент {e.Id} закреплён или входит в группу или сборку. Замена отменена.");
        if (!e.Document.IsWorkshared) return;
        if (WorksharingUtils.GetCheckoutStatus(e.Document, e.Id) == CheckoutStatus.OwnedByOtherUser ||
            WorksharingUtils.GetModelUpdatesStatus(e.Document, e.Id) is ModelUpdatesStatus.DeletedInCentral or ModelUpdatesStatus.UpdatedInCentral)
            throw new InvalidOperationException($"Проверьте доступ и актуальность элемента {e.Id} в общей модели.");
    }

    // A type swap is the only supported manual change. Position, length and editable
    // instance data must still match. Changes of family definitions are verified by fit.
    private static string PlacementState(FamilyInstance item)
    {
        var key = new StringBuilder();
        void Number(double v) => key.Append(Math.Round(v, 7).ToString("R", CultureInfo.InvariantCulture)).Append(',');
        void Point(XYZ p) { Number(p.X); Number(p.Y); Number(p.Z); }
        using var tr = item.GetTransform();
        Point(tr.Origin); Point(tr.BasisX); Point(tr.BasisY); Point(tr.BasisZ);
        foreach (var parameter in item.Parameters.Cast<Parameter>().Where(p => !p.IsReadOnly)
            .OrderBy(p => p.Id.NumericValue()))
        {
            // The type id itself is tracked separately for approved manual type changes.
            long id = parameter.Id.NumericValue();
            if (id == (long)BuiltInParameter.ELEM_TYPE_PARAM || id == (long)BuiltInParameter.ELEM_FAMILY_PARAM ||
                id == (long)BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM) continue;
            key.Append('|').Append(id).Append('=');
            switch (parameter.StorageType)
            {
                case StorageType.String:
                    string value = parameter.AsString() ?? "";
                    key.Append(value.Length).Append(':').Append(value);
                    break;
                case StorageType.Double: Number(parameter.AsDouble()); break;
                case StorageType.Integer: key.Append(parameter.AsInteger()); break;
                case StorageType.ElementId: key.Append(parameter.AsElementId().NumericValue()); break;
            }
        }
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(key.ToString())));
    }

    private static string RosterHash(IEnumerable<string> ids)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("|", ids.OrderBy(s => s, StringComparer.Ordinal)))));
    }

    private static List<FamilyInstance> Existing(Floor floor)
    {
        var result = new List<FamilyInstance>();
        var own = Metadata(false, false);
        foreach (var schema in new[] { Schema.Lookup(TrueBimSchema), own })
        {
            if (schema == null) continue;
            using var collector = new FilteredElementCollector(floor.Document);
            using var filter = new ExtensibleStorageFilter(schema.GUID);
            foreach (var e in collector.WherePasses(filter))
            {
                using var tag = e.GetEntity(schema);
                var frame = e as FamilyInstance;
                bool onFloor = frame?.Host?.Id == floor.Id;
                bool belongs = tag.IsValid() && tag.Get<string>(Host) == floor.UniqueId;
                if (!onFloor && !belongs) continue;
                if (schema.GUID == TrueBimSchema)
                    throw new InvalidOperationException($"На плите {floor.Id} есть каркас TrueBIM {e.Id}. Проверьте его исходной командой. Обрамление KR.Rebar не продублировано.");
                if (!belongs || !onFloor || frame == null || frame.Location is not LocationPoint ||
                    tag.Get<string>(Identity) != e.UniqueId || string.IsNullOrEmpty(tag.Get<string>(Pair)))
                    throw new InvalidOperationException($"Каркас {e.Id} скопирован или потерял привязку к плите. Проверьте его вручную.");
                CheckEditable(frame);
                if (PlacementState(frame) != tag.Get<string>(State))
                    throw new InvalidOperationException($"Есть ручные правки каркаса {e.Id}. Проверьте положение, длину и параметры.");
                result.Add(frame);
            }
        }
        var choices = Metadata(true, false);
        using var master = choices == null ? null : floor.GetEntity(choices);
        if (master != null && master.IsValid())
        {
            if (master.Get<string>(Host) != floor.UniqueId ||
                master.Get<string>(Roster) != RosterHash(result.Select(f => f.UniqueId)))
                throw new InvalidOperationException($"На плите {floor.Id} изменился состав каркасов перешейков. Проверьте копии и удалённые вручную экземпляры.");
        }
        else if (result.Count > 0) throw new InvalidOperationException($"На плите {floor.Id} потеряна метка каркасов.");
        return result;
    }

    internal static bool HasFrames(Floor floor) => Existing(floor).Count > 0;

    internal static FamilySymbol? PreviousDefault(Floor floor)
    {
        var schema = Metadata(true, false);
        var old = Existing(floor);
        if (schema != null)
        {
            using var choice = floor.GetEntity(schema);
            if (choice.IsValid() && floor.Document.GetElement(choice.Get<ElementId>(DefaultType)) is FamilySymbol type && IsMetreType(type))
                return type;
        }
        return old.Count == 0 ? null : floor.Document.GetElement(Value(old[0], DefaultType)) as FamilySymbol;
    }

    private static void RememberFloorChoice(Floor floor, FamilySymbol? selected, IEnumerable<string> ids)
    {
        var schema = Metadata(true, true)!;
        using var choice = floor.GetEntity(schema);
        var id = selected?.Id ?? (choice.IsValid() ? choice.Get<ElementId>(DefaultType) : ElementId.InvalidElementId);
        string roster = RosterHash(ids);
        if (choice.IsValid() && choice.Get<ElementId>(DefaultType) == id && choice.Get<string>(Roster) == roster) return;
        CheckEditable(floor);
        using var entity = new Entity(schema);
        entity.Set(DefaultType, id);
        entity.Set(Host, floor.UniqueId);
        entity.Set(Roster, roster);
        floor.SetEntity(entity);
    }

    private static string Value(FamilyInstance frame, string field)
    {
        using var entity = frame.GetEntity(Schema.Lookup(SchemaId));
        return entity.Get<string>(field);
    }

    private static bool Remember(FamilyInstance frame, Floor floor, string pair, FamilySymbol selected)
    {
        var schema = Metadata(false, true)!;
        string stamp = PlacementState(frame);
        using var prior = frame.GetEntity(schema);
        if (prior.IsValid() && prior.Get<string>(State) == stamp && prior.Get<string>(DefaultType) == selected.UniqueId &&
            prior.Get<string>(ActualType) == frame.Symbol.UniqueId && prior.Get<string>(Pair) == pair) return false;
        using var entity = new Entity(schema);
        entity.Set(Host, floor.UniqueId);
        entity.Set(Pair, pair);
        entity.Set(DefaultType, selected.UniqueId);
        entity.Set(ActualType, frame.Symbol.UniqueId);
        entity.Set(Identity, frame.UniqueId);
        entity.Set(State, stamp);
        frame.SetEntity(entity);
        return true;
    }

    internal static void Verify(Floor floor, PierFrameReview review)
    {
        var frames = Existing(floor);
        if (frames.Count != review.Expected.Count || frames.Any(item =>
            !review.Expected.TryGetValue(item.UniqueId, out var stamp) ||
            stamp != item.Symbol.UniqueId + "|" + Value(item, State)))
            throw new InvalidOperationException("Состав или привязки каркасов изменились после записи. Операция отменена.");
        foreach (var frame in frames)
        {
            if (!review.Geometry.TryGetValue(frame.UniqueId, out var target)) continue;
            var geometry = new FrameGeometry(frame, target.Normal, false);
            var expected = target.Shape;
            var along = (expected.End - expected.Start).Normalize();
            var actual = geometry.Placement(target.Normal, along, frame.Symbol, expected.Action);
            if (Math.Abs(geometry.LongAxis.DotProduct(along)) < .99999 ||
                actual.Start.DistanceTo(expected.Start) > Tolerance || actual.End.DistanceTo(expected.End) > Tolerance ||
                Math.Abs(actual.WidthMm - expected.WidthMm) * Mm > Tolerance ||
                Math.Abs(actual.HeightMm - expected.HeightMm) * Mm > Tolerance)
                throw new InvalidOperationException($"Revit изменил габариты или положение каркаса {frame.Id} после записи.");
        }
    }

    private sealed class ProtectionException(string message) : InvalidOperationException(message) { }

    private static void DeleteChecked(FamilyInstance frame)
    {
        var doc = frame.Document;
        var ids = new HashSet<ElementId>();
        void Include(FamilyInstance own)
        {
            if (!ids.Add(own.Id)) return;
            CheckEditable(own);
            foreach (var child in own.GetSubComponentIds())
            {
                if (doc.GetElement(child) is not FamilyInstance nested || nested.SuperComponent?.Id != own.Id)
                    throw new ProtectionException($"Не удалось подтвердить принадлежность вложенного элемента {child}.");
                Include(nested);
            }
        }
        Include(frame);
        var id = frame.Id;
        var erased = doc.Delete(id);
        if (!ids.SetEquals(erased))
            throw new ProtectionException($"Замена каркаса {id} затрагивает зависимые элементы. Проверьте марки и размеры.");
    }

    private static List<FamilyInstance> OtherFrames(Floor floor, IEnumerable<FamilyInstance> old)
    {
        var known = new HashSet<ElementId>(old.Select(e => e.Id));
        using var box = floor.get_BoundingBox(null);
        using var bounds = new Outline(box.Min, box.Max);
        using var near = new BoundingBoxIntersectsFilter(bounds);
        using var collector = new FilteredElementCollector(floor.Document);
        var candidates = collector.OfClass(typeof(FamilyInstance)).WherePasses(near)
            .Cast<FamilyInstance>().Where(f => !known.Contains(f.Id) && f.SuperComponent == null);
        var types = new Dictionary<ElementId, bool>();
        var result = new List<FamilyInstance>();
        foreach (var item in candidates)
        {
            if (!types.TryGetValue(item.GetTypeId(), out bool isFrame))
                types.Add(item.GetTypeId(), isFrame = IsMetreType(item.Symbol));
            if (isFrame && item.get_Parameter(InstanceLength) != null) result.Add(item);
        }
        return result;
    }

    private static bool Overlap(PierFramePlacement first, PierFramePlacement second, XYZ normal)
    {
        var along = (first.End - first.Start).Normalize();
        if (Math.Abs(along.DotProduct((second.End - second.Start).Normalize())) < .99999) return false;
        var delta = (first.Start + first.End - second.Start - second.End) / 2;
        return Math.Abs(delta.DotProduct(normal)) < (first.HeightMm + second.HeightMm) * Mm / 2 - Tolerance &&
            Math.Abs(delta.DotProduct(normal.CrossProduct(along))) < (first.WidthMm + second.WidthMm) * Mm / 2 - Tolerance &&
            Math.Abs(delta.DotProduct(along)) < (first.LengthMm + second.LengthMm) * Mm / 2 - Tolerance;
    }

    private static void CheckOverlap(PierFramePlacement proposed, XYZ normal, List<FamilyInstance> others,
        Dictionary<ElementId, PierFramePlacement> cache, List<PierFramePlacement> placed)
    {
        if (placed.Any(item => Overlap(proposed, item, normal)))
            throw new ProtectionException("Параллельные каркасы перешейков накладываются друг на друга. Требуется решение конструктора.");
        // Only inspect the expensive family geometry when its bounding box meets this span.
        var pad = new XYZ(1,1,1) * ((proposed.WidthMm + proposed.HeightMm) * Mm / 2);
        var a = proposed.Start;
        var b = proposed.End;
        using var bounds = new Outline(new XYZ(Math.Min(a.X,b.X),Math.Min(a.Y,b.Y),Math.Min(a.Z,b.Z)) - pad,
            new XYZ(Math.Max(a.X,b.X),Math.Max(a.Y,b.Y),Math.Max(a.Z,b.Z)) + pad);
        foreach (var other in others)
        {
            using var box = other.get_BoundingBox(null);
            if (box == null) continue;
            using var obstacle = new Outline(box.Min, box.Max);
            if (!bounds.Intersects(obstacle, Tolerance)) continue;
            if (!cache.TryGetValue(other.Id, out var item))
            {
                var data = new FrameGeometry(other, normal, false);
                item = data.Placement(normal, data.LongAxis, other.Symbol, "Ручной каркас");
                cache.Add(other.Id, item);
            }
            if (Overlap(proposed, item, normal))
                throw new ProtectionException($"Каркас пересекает существующий погонный каркас {other.Id}. Проверьте его вручную.");
        }
    }

    internal static int Place(Floor floor, SlabGeometry g, OpeningSettings settings,
        List<(string Source, OpeningPier Pier)> piers, List<string> warnings, PierFrameReview? review = null)
    {
        review ??= new PierFrameReview();
        var doc = floor.Document;
        CheckEditable(floor);
        var old = Existing(floor);
        var others = piers.Count == 0 ? new List<FamilyInstance>() : OtherFrames(floor, old);
        var cache = new Dictionary<ElementId, PierFramePlacement>();
        var reference = HostObjectUtils.GetTopFaces(floor).Single();
        var selected = settings.FrameType;
        var concrete = new Lazy<Solid>(() => SlabBands.CoveredSolid(g, Cover));
        var index = old.ToLookup(frame => Value(frame, Pair), StringComparer.Ordinal);
        var remaining = new HashSet<ElementId>(old.Select(e => e.Id));
        int count = 0;
        try
        {
            foreach (var (source, pier) in piers)
            {
                if (selected == null || !IsMetreType(selected))
                    throw new InvalidOperationException("Выберите тип каркаса с учётом в погонных метрах.");
                // A cutter family can form several holes. Do not assign one prior frame twice.
                var previous = index[source].Where(f => f.IsValidObject && remaining.Contains(f.Id))
                    .OrderBy(f => g.OnTop(((LocationPoint)f.Location).Point).DistanceTo(pier.Center)).FirstOrDefault();
                var previousId = previous?.Id;
                if (previous != null) remaining.Remove(previous.Id);
                var symbol = previous != null && previous.Symbol.UniqueId != Value(previous, DefaultType) && IsMetreType(previous.Symbol)
                    ? previous.Symbol : selected;
                bool reuse = previous != null && previous.Symbol.Id == symbol.Id;
                string location = $"Перешеек {pier.Width / Mm:F1} мм, центр ({g.Coord(pier.Center, g.X) / Mm:F0}, {g.Coord(pier.Center, g.Y) / Mm:F0}) мм";
                string typeName = $"{symbol.FamilyName} / {symbol.Name}";
                using var tx = new SubTransaction(doc);
                if (tx.Start() != TransactionStatus.Started) throw new InvalidOperationException("Не удалось начать размещение каркаса.");
                try
                {
                    XYZ across = (pier.Second - pier.First).Normalize(), along = g.N.CrossProduct(across);
                    if (!symbol.IsActive) { symbol.Activate(); doc.Regenerate(); }
                    FamilyInstance frame;
                    if (reuse) frame = previous!;
                    else
                    {
                        if (previous != null) DeleteChecked(previous);
                        frame = doc.Create.NewFamilyInstance(reference, pier.Center, along, symbol)
                            ?? throw new InvalidOperationException("Revit не создал каркас.");
                    }
                    var geometry = new FrameGeometry(frame, g.N);
                    double height = geometry.Span(g.N);
                    if (height > g.Thickness + Tolerance)
                        throw new ClearanceException($"Высота каркаса {height / Mm:F1} мм превышает толщину плиты {g.Thickness / Mm:F1} мм.");
                    var origin = ((LocationPoint)frame.Location).Point;
                    var direction = geometry.LongAxis;
                    double angle = Math.Atan2(g.N.DotProduct(direction.CrossProduct(along)), direction.DotProduct(along));
                    if (angle > Math.PI / 2) angle -= Math.PI;
                    if (angle < -Math.PI / 2) angle += Math.PI;
                    if (Math.Abs(angle) > 1e-8)
                    {
                        using var rotation = Line.CreateUnbound(origin, g.N);
                        ElementTransformUtils.RotateElement(doc, frame.Id, rotation, angle);
                        geometry = new FrameGeometry(frame, g.N);
                    }
                    var offset = frame.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM);
                    double dz = -(g.Thickness + height) / 2 - geometry.Vertices.Min(p => g.Coord(p, g.N));
                    if (Math.Abs(dz) > Tolerance && (offset == null || offset.IsReadOnly || !offset.Set(offset.AsDouble() + dz)))
                        throw new InvalidOperationException("У типоразмера недоступно смещение по высоте.");
                    double anchor = SlabLayoutRules.OpeningAnchor(geometry.LongDiameter / Mm, settings.Rs, settings.Rbt) * Mm;
                    if (!(settings.MinExtension >= 0 && settings.MinExtension <= 10000000))
                        throw new InvalidOperationException("Неверный минимальный вылет каркаса.");
                    double required = settings.MinExtension * Mm;
                    var span = FitLength(frame, g, pier, along, across, Math.Max(anchor, required), concrete, out var final);
                    if (required > 0 && span.Trimmed)
                    {
                        var minimum = PierFrameSpan.Anchored(g, pier, along, required);
                        if (span.Start > minimum.Start + Tolerance || span.End < minimum.End - Tolerance)
                            throw new InvalidOperationException($"{location}. Не обеспечен вылет {settings.MinExtension:0.##} мм с обоих концов каркаса. Запись отменена.");
                    }
                    bool changed = Remember(frame, floor, source, selected);
                    var placement = final.Placement(g.N, along, symbol, !reuse ? "Создать" : changed ? "Обновить" : "Сохранить");
                    CheckOverlap(placement, g.N, others, cache, review.Items);
                    if (tx.Commit() != TransactionStatus.Committed)
                        throw new ProtectionException("Отменено изменение каркаса перешейка.");
                    review.Expected.Add(frame.UniqueId, frame.Symbol.UniqueId + "|" + Value(frame, State));
                    review.Geometry.Add(frame.UniqueId, (placement, g.N));
                    review.Items.Add(placement);
                    if (!reuse) { review.Added++; if (previousId != null) review.Removed++; }
                    else if (changed) review.Updated++;
                    else review.Kept++;
                    count++;
                    if (span.Trimmed)
                        warnings.Add($"{location}. Каркас подрезан до {span.Length / Mm:F1} мм. Укорочение концов {(span.Start - span.RequestedStart) / Mm:F1} и {(span.RequestedEnd - span.End) / Mm:F1} мм, защитный слой 20 мм.");
                }
                catch (Exception ex) when (ex is not ProtectionException && ex is not Autodesk.Revit.Exceptions.RegenerationFailedException &&
                    (ex is InvalidOperationException || ex is Autodesk.Revit.Exceptions.InvalidOperationException ||
                    ex is Autodesk.Revit.Exceptions.ArgumentException))
                {
                    if (tx.GetStatus() != TransactionStatus.Started || tx.RollBack() != TransactionStatus.RolledBack) throw;
                    if (settings.MinExtension > 0)
                        throw new InvalidOperationException(location + ". Не выполнены условия для обязательного каркаса. " + ex.Message, ex);
                    if (previousId != null)
                    {
                        var restored = doc.GetElement(previousId) as FamilyInstance
                            ?? throw new ProtectionException("Не удалось восстановить исходный каркас.");
                        if (ex is ClearanceException)
                        {
                            DeleteChecked(restored);
                            review.Removed++;
                        }
                        else
                        {
                            review.Expected.Add(restored.UniqueId, restored.Symbol.UniqueId + "|" + Value(restored, State));
                            review.Kept++;
                        }
                    }
                    // Rollback invalidates native host geometry. Reacquire before processing the next opening.
                    g = new SlabGeometry(floor, g.X);
                    reference = HostObjectUtils.GetTopFaces(floor).Single();
                    warnings.Add(location + $" · {typeName}. {ex.Message}" +
                        (previousId != null && ex is not ClearanceException ? " Сохранён прежний каркас." : " Каркас пропущен."));
                }
            }
            foreach (var id in remaining)
            {
                var obsolete = doc.GetElement(id) as FamilyInstance ?? throw new ProtectionException($"Не найден исходный каркас {id}.");
                DeleteChecked(obsolete);
                review.Removed++;
            }
            if (piers.Count > 0 || old.Count > 0) RememberFloorChoice(floor, selected, review.Expected.Keys);
            return count;
        }
        finally { if (concrete.IsValueCreated) concrete.Value.Dispose(); }
    }

    private sealed class ClearanceException(string message) : InvalidOperationException(message) { }

    private static PierFrameSpan FitLength(FamilyInstance frame, SlabGeometry g, OpeningPier pier, XYZ along,
        XYZ across, double anchor, Lazy<Solid> concrete, out FrameGeometry final)
    {
        var length = frame.get_Parameter(InstanceLength);
        if (length == null || length.IsReadOnly || !SlabApi.IsLength(length.Definition))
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
            if (geometry.Vertices.Any(p => g.Coord(p, g.N) > Tolerance ||
                g.Coord(p, g.N) < -g.Thickness - Tolerance))
                throw new ClearanceException("Стержни каркаса выходят за верхнюю или нижнюю грань плиты.");
            using var positioned = new PierFrameFootprint(geometry.Solids, g, pier);
            var gaps = positioned.Gaps(XYZ.Zero);
            if (Math.Abs(gaps.Left - gaps.Right) > Tolerance)
                throw new InvalidOperationException("Привязки семейства не позволяют уравнять зазоры до поверхностей стержней.");
            bool fitsPier = Math.Min(gaps.Left, gaps.Right) >= Cover - 1e-8;
            if (fitsPier && positioned.FitsSlab(g, Cover))
            {
                if (Math.Abs(geometry.LongAxis.DotProduct(along)) < .99999 ||
                    Math.Abs(geometry.Span(along) - span.Length) > Tolerance ||
                    Math.Abs(length.AsDouble() - span.Length) > Tolerance)
                    throw new InvalidOperationException("Привязки изменили направление или длину погонного каркаса.");
                final = geometry;
                return span;
            }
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

        internal PierFramePlacement Placement(XYZ normal, XYZ along, FamilySymbol symbol, string action)
        {
            XYZ across = normal.CrossProduct(along);
            double Midpoint(XYZ axis) =>
                (Vertices.Min(v => v.DotProduct(axis)) + Vertices.Max(v => v.DotProduct(axis))) / 2;
            XYZ center = along * Midpoint(along) + across * Midpoint(across) + normal * Midpoint(normal);
            double length = Span(along);
            XYZ half = along * (length / 2);
            return new(center - half, center + half, symbol.FamilyName + " · " + symbol.Name, action,
                length / Mm, Span(across) / Mm, Span(normal) / Mm);
        }

        internal FrameGeometry(FamilyInstance frame, XYZ normal, bool regenerate = true)
        {
            if (regenerate) frame.Document.Regenerate();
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
