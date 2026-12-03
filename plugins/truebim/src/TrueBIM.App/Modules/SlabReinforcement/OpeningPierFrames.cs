#if REVIT2024_OR_GREATER && NET48
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using static TrueBIM.App.Modules.SlabReinforcement.SlabGeometry;

namespace TrueBIM.App.Modules.SlabReinforcement;

internal static class OpeningPierFrames
{
    private static readonly Guid SchemaId = new("A38F3AC7-F91B-4A01-8DDA-60F90DB59205");
    private const string Host = "SlabUniqueId", Pair = "OpeningPair", DefaultType = "DefaultType";

    private static List<FamilyInstance> Existing(Floor floor) =>
        SlabReinforcementService.Tagged(floor, SchemaId).OfType<FamilyInstance>().ToList();

    internal static bool HasFrames(Floor floor) => Existing(floor).Count > 0;

    internal static FamilySymbol? PreviousDefault(Floor floor)
    {
        var old = Existing(floor).FirstOrDefault();
        return old == null ? null : floor.Document.GetElement(Value(old, DefaultType)) as FamilySymbol;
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

    internal static int Place(Floor floor, SlabGeometry g, FamilySymbol? selected, double cover,
        List<(string Source, OpeningPier Pier)> piers, List<string> warnings)
    {
        var doc = floor.Document;
        var old = Existing(floor);
        var reference = HostObjectUtils.GetTopFaces(floor).Single();
        Solid? concrete = null;
        int count = 0;
        foreach (var (source, pier) in piers)
        {
            if (selected == null) throw new InvalidOperationException("Выберите тип каркаса.");
            // A cutter family can form multiple holes. Match the closest previous instance for this pair.
            var previous = old.Where(f => Value(f, Pair) == source && f.Location is LocationPoint)
                .OrderBy(f => g.OnTop(((LocationPoint)f.Location).Point).DistanceTo(pier.Center)).FirstOrDefault();
            if (previous != null) old.Remove(previous);
            var symbol = previous != null && previous.Symbol.UniqueId != Value(previous, DefaultType) ? previous.Symbol : selected;
            string location = $"Перешеек {pier.Width / Mm:F1} мм, центр ({g.Coord(pier.Center, g.X) / Mm:F0}, {g.Coord(pier.Center, g.Y) / Mm:F0}) мм";
            using var tx = new SubTransaction(doc);
            tx.Start();
            try
            {
                if (previous != null && (previous.Pinned || previous.GroupId != ElementId.InvalidElementId))
                    throw new InvalidOperationException("Прежний каркас закреплён или входит в группу.");
                if (g.Thickness <= 2 * cover) throw new InvalidOperationException("По толщине плиты нет места для каркаса с заданным защитным слоем.");
                // Allow only the numerical tolerance in the test volume so faces resting exactly at cover are included.
                double clearance = Math.Max(0, cover - Tolerance);
                concrete ??= SlabBands.CoveredSolid(g, clearance, -g.Thickness + clearance, g.Thickness - 2 * clearance);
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
                double dz = -g.Thickness + cover - geometry.Vertices.Min(p => g.Coord(p, g.N));
                if (Math.Abs(dz) > Tolerance && (offset == null || offset.IsReadOnly || !offset.Set(offset.AsDouble() + dz)))
                    throw new InvalidOperationException("У типоразмера недоступно смещение по высоте.");
                XYZ shift = across * (pier.Center.DotProduct(across) - geometry.Middle(across)) +
                    along * (pier.Center.DotProduct(along) - geometry.Middle(along));
                if (shift.GetLength() > Tolerance) ElementTransformUtils.MoveElement(doc, frame.Id, shift);
                geometry = new FrameGeometry(frame, g.N);
                if (Math.Abs(geometry.Middle(across) - pier.Center.DotProduct(across)) > Tolerance ||
                    Math.Abs(geometry.Middle(along) - pier.Center.DotProduct(along)) > Tolerance)
                    throw new InvalidOperationException("Привязки семейства сместили оси поперечных стержней.");
                foreach (var solid in geometry.Solids)
                {
                    using var outside = BooleanOperationsUtils.ExecuteBooleanOperation(solid, concrete, BooleanOperationsType.Difference);
                    if (outside.Volume > 1e-8) throw new InvalidOperationException("Геометрия выбранного типа выходит за защитный слой.");
                }
                Remember(frame, floor, source, selected);
                tx.Commit();
                count++;
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is Autodesk.Revit.Exceptions.InvalidOperationException ||
                ex is Autodesk.Revit.Exceptions.ArgumentException)
            {
                tx.RollBack();
                warnings.Add(location + $" · {symbol.FamilyName} / {symbol.Name}. {ex.Message}" +
                    (previous == null ? "" : " Сохранён прежний каркас."));
            }
        }
        foreach (var obsolete in old)
        {
            if (obsolete.Pinned || obsolete.GroupId != ElementId.InvalidElementId)
                warnings.Add($"Каркас {obsolete.Id} закреплён или входит в группу. Проверьте прежний перешеек.");
            else doc.Delete(obsolete.Id);
        }
        return count;
    }

    private sealed class FrameGeometry
    {
        internal List<Solid> Solids { get; } = new();
        internal List<XYZ> Vertices { get; } = new();
        private readonly List<XYZ> transverse = new();
        internal XYZ LongAxis { get; }
        internal double Middle(XYZ axis) =>
            (transverse.Min(p => p.DotProduct(axis)) + transverse.Max(p => p.DotProduct(axis))) / 2;

        internal FrameGeometry(FamilyInstance frame, XYZ normal)
        {
            frame.Document.Regenerate();
            Solids.AddRange(SlabFrames.Solids(frame));
            var cylinders = Solids.SelectMany(s => s.Faces.OfType<CylindricalFace>()).ToList();
            transverse.AddRange(cylinders.Where(c => Math.Abs(c.Axis.DotProduct(normal)) > .99999).Select(c => c.Origin));
            var longitudinal = cylinders.Where(c => Math.Abs(c.Axis.DotProduct(normal)) < .00001)
                .OrderByDescending(c => c.Area / c.get_Radius(0).GetLength()).FirstOrDefault();
            if (transverse.Count == 0 || longitudinal == null)
                throw new InvalidOperationException("В семействе не определены оси продольных и поперечных стержней плоского каркаса.");
            LongAxis = longitudinal.Axis;
            foreach (var solid in Solids)
            foreach (Edge edge in solid.Edges) Vertices.AddRange(edge.Tessellate());
        }

    }
}
#endif
