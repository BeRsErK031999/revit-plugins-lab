using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using System.Globalization;
using static TrueBIM.App.Modules.CurtainWallElevations.CurtainRules;

namespace TrueBIM.App.Modules.CurtainWallElevations;

internal class CurtainConflict : InvalidOperationException
{
    internal CurtainConflict(string message) : base(message) { }
}

internal sealed class CurtainDoorConflict : CurtainConflict
{
    internal CurtainDoorConflict(string message) : base(message) { }
}

internal static class CurtainTransactions
{
    public static bool Local(Exception ex) =>
        ex is not Autodesk.Revit.Exceptions.RegenerationFailedException &&
        ex is not Autodesk.Revit.Exceptions.ModificationForbiddenException &&
        ex is not Autodesk.Revit.Exceptions.ModificationOutsideTransactionException &&
        ex is not CurtainConflict &&
        (ex is InvalidOperationException || ex is ArgumentException ||
         ex is Autodesk.Revit.Exceptions.ArgumentException || ex is Autodesk.Revit.Exceptions.InvalidOperationException);

    public static void Abort(SubTransaction sub)
    {
        if (sub.GetStatus() == TransactionStatus.Started && sub.RollBack() != TransactionStatus.RolledBack)
            throw new CurtainConflict("Не удалось отменить вложенную операцию.");
        if (sub.GetStatus() != TransactionStatus.RolledBack)
            throw new CurtainConflict("Не удалось подтвердить отмену вложенной операции.");
    }

    public static void Trial(Document doc, Action action)
    {
        using var sub = new SubTransaction(doc);
        if (sub.Start() != TransactionStatus.Started) throw new CurtainConflict("Не удалось начать вложенную операцию.");
        try
        {
            action();
            doc.Regenerate();
            if (sub.Commit() != TransactionStatus.Committed)
                throw new CurtainConflict("Вложенная операция не подтверждена.");
        }
        catch (Exception ex) when (Local(ex))
        {
            Abort(sub);
            throw;
        }
    }
}

// One manifest per view. A copied entity or an element removed outside this command invalidates ownership.
internal sealed class CurtainSafety
{
    private static readonly Guid Legacy = new("D6687C30-AC52-4F8F-88E4-0DFDC0F8A9B2");
    private static readonly Guid Current = new("87246AC4-09FA-4DEE-A428-3A3E6A3EEE8F");
    private readonly ViewSection _view;
    private readonly Document _doc;
    private readonly string _source;
    private readonly List<ElementId> _delete = new();
    private readonly Dictionary<ElementId, string> _manual = new();
    private readonly Dictionary<ElementId, string> _placements = new();
    private readonly List<string> _entries = new();
    private readonly List<ElementId> _createdIds = new();
    private readonly string _before;
    private readonly string _crop;
    public List<string> Previous { get; } = new();
    public IEnumerable<Element> Manual => _manual.Keys.Select(_doc.GetElement);
    public HashSet<string> Created { get; } = new(StringComparer.Ordinal);

    internal static bool Tagged(Element e) => new[] { Current, Legacy }.Any(id =>
        Schema.Lookup(id) is Schema s && e.GetEntity(s).IsValid());

    private static string Read(Entity entity, string field) => entity.Get<string>(entity.Schema.GetField(field));
    private static string Manifest(IEnumerable<string> entries) => string.Join("\n", entries.OrderBy(s => s, StringComparer.Ordinal));
    private static string Entry(Element e, string role) => e.UniqueId + "|" + role;

    public CurtainSafety(Document doc, ViewSection view, Wall wall)
    {
        _doc = doc;
        _view = view;
        _source = wall.UniqueId;
        _before = ViewState();
        _crop = CropState();
        var legacy = Schema.Lookup(Legacy);
        var schema = Schema.Lookup(Current);
        var registry = schema == null ? null : view.GetEntity(schema);
        bool hasList = registry?.IsValid() == true;
        var entries = new List<string>();
        var all = new FilteredElementCollector(doc).OwnedByView(view.Id).WhereElementIsNotElementType()
            .Where(e => e is Dimension or TextNote or DetailCurve or IndependentTag).ToList();
        foreach (var e in all)
        {
            var old = legacy == null ? null : e.GetEntity(legacy);
            var own = schema == null ? null : e.GetEntity(schema);
            bool v1 = old?.IsValid() == true;
            bool v2 = own?.IsValid() == true;
            if (!v1 && !v2)
            {
                _manual.Add(e.Id, Snapshot(e));
                continue;
            }

            var tag = v1 ? old! : own!;
            string role = Read(tag, "Role");
            bool valid = v1 ? Read(tag, "ViewUid") == view.UniqueId : Owns(view.UniqueId, Read(tag, "ViewUid"),
                _source, Read(tag, "Source"), e.UniqueId, Read(tag, "Owner"), Read(tag, "Version"));
            if (v1 == v2 || hasList != v2 || !valid ||
                !(e is Dimension or TextNote or DetailCurve) || !KnownRole(role, e is Dimension, e is TextNote, v1))
                throw new CurtainConflict($"Не подтверждено владение элементом {e.Id} ({role}). Проверьте копии.");
            if (e.Pinned || e.GroupId != ElementId.InvalidElementId || (e is Dimension dim && Protected(dim)))
                throw new CurtainConflict($"Элемент {e.Id} ({role}) закреплён, заблокирован или в группе.");
            if (v1 && e is Dimension oldDoor && role.StartsWith(Door,StringComparison.Ordinal) &&
                (oldDoor.References.Size != 2 || oldDoor.References.Cast<Reference>().Any(r =>
                    r.LinkedElementId != ElementId.InvalidElementId || Door + doc.GetElement(r.ElementId)?.UniqueId != role)))
                throw new CurtainConflict($"Проверьте принадлежность прежнего размера двери {e.Id}.");
            if (v2) entries.Add(Entry(e, role));
            Previous.Add(role);
            _delete.Add(e.Id);
        }
        if (hasList && (Read(registry!, "Version") != "2" || Read(registry!, "Source") != _source ||
            Read(registry!, "ViewUid") != view.UniqueId || Read(registry!, "Owner") != view.UniqueId ||
            Manifest(entries) != Read(registry!, "Role")))
            throw new CurtainConflict("Состав аннотаций изменён вручную. Проверьте копии и удалённые элементы.");
        if (Previous.Count > 0 && Previous.Count(r => r == "Марка") != 1)
            throw new CurtainConflict("Не удалось подтвердить исходную марку оформления.");
        foreach (var group in Previous.GroupBy(s => s))
        {
            if (group.Key == CurtainRules.Outline ? group.Count() != 4 :
                !group.Key.EndsWith(Axis,StringComparison.Ordinal) && group.Count() > 1)
                throw new CurtainConflict($"Неоднозначная роль «{group.Key}». Проверьте состав оформления.");
        }
        var owned = new HashSet<ElementId>(_delete);
        foreach (var dim in all.OfType<Dimension>().Where(x => !owned.Contains(x.Id)))
            if (dim.References.Cast<Reference>().Any(r => owned.Contains(r.ElementId)))
                throw new CurtainConflict($"Ручной размер {dim.Id} привязан к линии TrueBIM. Проверьте привязки.");
        foreach (var line in all.OfType<DetailCurve>().Where(x => owned.Contains(x.Id)))
        {
            var role = Previous[_delete.IndexOf(line.Id)];
            if (!hasList && role.EndsWith(Axis, StringComparison.Ordinal) &&
                !all.OfType<Dimension>().Any(dim => owned.Contains(dim.Id) &&
                   dim.References.Cast<Reference>().Any(r => r.ElementId == line.Id)))
                throw new CurtainConflict($"Не подтверждён осевой штрих {line.Id}.");
        }
        foreach (var vp in new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>()
            .Where(x => x.ViewId == view.Id))
            _placements.Add(vp.Id, Placement(vp));
    }

    private static bool Protected(Dimension d) => d.NumberOfSegments == 0 ? d.IsLocked :
        d.AreSegmentsEqual || d.Segments.Cast<DimensionSegment>().Any(s => s.IsLocked);

    public void RemoveOld()
    {
        if (_delete.Count == 0) return;
        var allowed = new HashSet<ElementId>(_delete);
        var deleted = _doc.Delete(_delete);
        if (!allowed.SetEquals(deleted))
            throw new CurtainConflict("При замене изменится состав зависимых элементов. Проверьте ручные привязки.");
        _doc.Regenerate();
    }

    private void Stamp(Element e, string role)
    {
        var schema = Schema.Lookup(Current);
        if (schema == null)
        {
            var builder = new SchemaBuilder(Current);
            builder.SetSchemaName("TrueBIMCurtainOwnershipV2");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            foreach (var name in new[] { "Version", "ViewUid", "Source", "Owner", "Role" })
                builder.AddSimpleField(name, typeof(string));
            schema = builder.Finish();
        }
        var tag = new Entity(schema);
        tag.Set(schema.GetField("Version"), "2");
        tag.Set(schema.GetField("ViewUid"), _view.UniqueId);
        tag.Set(schema.GetField("Source"), _source);
        tag.Set(schema.GetField("Owner"), e.UniqueId);
        tag.Set(schema.GetField("Role"), role);
        e.SetEntity(tag);
    }

    public void Add(Element e, string role)
    {
        try { Stamp(e, role); }
        catch (Exception ex) when (CurtainTransactions.Local(ex))
        { throw new CurtainConflict($"Не удалось записать владельца «{role}». {ex.Message}"); }
        _createdIds.Add(e.Id);
        _entries.Add(Entry(e, role));
        Created.Add(role);
    }

    public void Finish()
    {
        Stamp(_view, Manifest(_entries));
        _doc.Regenerate();
        Verify();
    }

    public void Verify()
    {
        var visible = new HashSet<ElementId>(new FilteredElementCollector(_doc, _view.Id)
            .WhereElementIsNotElementType().ToElementIds());
        foreach (var id in _createdIds)
        {
            var e = _doc.GetElement(id);
            if (e == null || !visible.Contains(id) || e.IsHidden(_view) || e.OwnerViewId != _view.Id || !Tagged(e))
                throw new CurtainConflict($"Не подтверждено оформление {id}. Проверьте видимость и обрезку.");
        }
        if (_before != ViewState()) throw new CurtainConflict("Изменились параметры исходного вида.");
        foreach (var pair in _manual)
        {
            var e = _doc.GetElement(pair.Key);
            if (e is null || pair.Value != Snapshot(e))
                throw new CurtainConflict($"Будет затронут ручной элемент {pair.Key}. Проверьте его связи с оформлением.");
        }
        foreach (var pair in _placements)
            if (_doc.GetElement(pair.Key) is not Viewport vp || _crop != CropState() || pair.Value != Placement(vp))
                throw new CurtainConflict($"Изменится компоновка на листе (видовой экран {pair.Key}). Согласуйте обрезку вручную.");
    }

    private string ViewState() => string.Join("|", _view.UniqueId, _view.Name, _view.GetTypeId(), _view.ViewTemplateId,
        _view.Scale, Point(_view.ViewDirection), Point(_view.RightDirection), Point(_view.Origin), _view.CropBoxActive);
    private string CropState() => Point(_view.CropBox.Min) + Point(_view.CropBox.Max);
    private static string Point(XYZ? p) => p == null ? "-" : FormattableString.Invariant($"{p.X:F7},{p.Y:F7},{p.Z:F7}");
    private static string Placement(Viewport vp)
    {
        var box = vp.GetBoxOutline();
        var label = vp.GetLabelOutline();
        return string.Join("|", vp.UniqueId, vp.SheetId, vp.ViewId, vp.GetTypeId(), vp.Rotation,
            Point(vp.GetBoxCenter()), Point(box.MinimumPoint), Point(box.MaximumPoint),
            Point(label?.MinimumPoint), Point(label?.MaximumPoint));
    }

    private string Snapshot(Element e)
    {
        var data = new List<object?> { e.UniqueId, e.OwnerViewId, e.GetTypeId(), e.IsHidden(_view), e.Pinned };
        if (e is Dimension d)
        {
            data.AddRange(d.References.Cast<Reference>().Select(r => r.ConvertToStableRepresentation(_doc)));
            if (d.Curve is Line axis) data.AddRange(new[] { Point(axis.Origin), Point(axis.Direction) });
            if (d.DimensionType.StyleType == DimensionStyleType.Linear) data.Add(Protected(d));
            data.Add(d.NumberOfSegments);
            if (d.NumberOfSegments == 0)
            {
                data.AddRange(new object?[] { d.Value, d.ValueOverride, d.Prefix, d.Suffix, d.Above, d.Below, d.ValueString });
                if (d.IsTextPositionAdjustable()) data.Add(Point(d.TextPosition));
            }
            else foreach (DimensionSegment s in d.Segments)
            {
                data.AddRange(new object?[] { s.Value, s.ValueOverride, s.Prefix, s.Suffix, s.Above, s.Below, s.ValueString, Point(s.Origin) });
                if (s.IsTextPositionAdjustable()) data.Add(Point(s.TextPosition));
            }
        }
        if (e is TextNote note) data.AddRange(new[] { note.Text, Point(note.Coord), Point(note.BaseDirection) });
        if (e is IndependentTag tag) data.Add(Point(tag.TagHeadPosition));
        if (e is DetailCurve line)
        {
            Curve c = line.GeometryCurve;
            data.Add(line.LineStyle.Id.ToString());
            data.AddRange(c.Tessellate().Select(Point));
        }
        var box = e.get_BoundingBox(_view);
        data.Add(Point(box?.Min));
        data.Add(Point(box?.Max));
        return System.Text.Json.JsonSerializer.Serialize(data.Select(x => Convert.ToString(x, CultureInfo.InvariantCulture)).ToArray());
    }
}
