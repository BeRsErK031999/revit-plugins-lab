using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using TrueBIM.App.Services;
using System.Globalization;
using RvtRoom = Autodesk.Revit.DB.Architecture.Room;

namespace TrueBIM.App.Modules.Acoustics;

internal sealed class ModelReader
{
    private const double M = .3048;
    private readonly Layout layout = new();
    private readonly List<(Emitter Device, XY Point, double Height)> machines = new();
    private readonly Action<string> progress;
    private Study S => layout.Study;
    private static string Id(ElementId id) => RevitElementIds.GetValue(id).ToString(CultureInfo.InvariantCulture);
    private static XY Point(XYZ v) => new(v.X * M, v.Y * M);
    public ModelReader(Action<string> progress) => this.progress = progress;

    public Layout Scan(Document doc, Library library)
    {
        S.Project = doc.Title; S.Library = library;
        Visit(doc, Transform.Identity, "M", new HashSet<Document>());
        S.Notes.Insert(0, $"Помещений в расчёте {S.Rooms.Count}. Без площади {layout.ZeroAreaRooms}. " +
            "Если число отличается, сравните загруженные связи, стадию и границы помещений.");
        layout.ResolveFinishes(progress);
        int count = 0;
        foreach (var machine in machines)
        {
            if (count++ % 40 == 0) progress($"Оборудование · {count} из {machines.Count}");
            var rooms = S.Rooms.Where(z => Layout.Contains(z, machine.Point, machine.Height)).Take(2).ToList();
            var e = machine.Device;
            if (rooms.Count == 1) e.Zone = rooms[0].Key;
            else
            {
                e.On = false;
                S.Notes.Add($"Нет однозначной комнаты · {e.Name} [{e.Id}]. Назначьте вручную и включите.");
            }
            S.Sources.Add(e);
        }
        return layout;
    }

    private void Visit(Document doc, Transform tr, string prefix, HashSet<Document> ancestors)
    {
        if (!ancestors.Add(doc)) { S.ModelIssues.Add("Цикл связей · " + prefix); return; }
        string Key(ElementId id) => prefix + ":" + Id(id);
        var phase = doc.Phases.Size > 0 ? doc.Phases.get_Item(doc.Phases.Size - 1) : null;
        S.Notes.Add($"{prefix} · {doc.Title} · последняя стадия {phase?.Name}");
        var cats = new[] { BuiltInCategory.OST_Rooms,BuiltInCategory.OST_Walls,BuiltInCategory.OST_Floors,
            BuiltInCategory.OST_Doors,BuiltInCategory.OST_Windows,BuiltInCategory.OST_MechanicalEquipment,
            BuiltInCategory.OST_DuctTerminal,BuiltInCategory.OST_PlumbingFixtures,BuiltInCategory.OST_ElectricalEquipment,
            BuiltInCategory.OST_RvtLinks,BuiltInCategory.OST_ShaftOpening,BuiltInCategory.OST_FloorOpening };
        using var calculator = new SpatialElementGeometryCalculator(doc);
        using var collector = new FilteredElementCollector(doc);
        var elements = collector.WherePasses(new ElementMulticategoryFilter(cats)).WhereElementIsNotElementType().ToElements();
        var library = new Dictionary<string, Barrier>();
        int index = 0;
        foreach (var e in elements)
        {
            if (index++ % 20 == 0) progress($"{doc.Title} · {index} из {elements.Count}");
            try
            {
                if (e.DesignOption != null && !e.DesignOption.IsPrimary) continue;
                if (e is RvtRoom rm && phase != null && rm.get_Parameter(BuiltInParameter.ROOM_PHASE)?.AsElementId() != phase.Id) continue;
                if (e is not RvtRoom && phase != null && e.HasPhases() &&
                    e.GetPhaseStatus(phase.Id) is ElementOnPhaseStatus.Demolished or ElementOnPhaseStatus.Temporary or ElementOnPhaseStatus.Past) continue;
                if (e is RevitLinkInstance link)
                {
                    if (link.GetLinkDocument() is Document linked)
                        Visit(linked, tr.Multiply(link.GetTotalTransform()), prefix + "/" + Id(link.Id), ancestors);
                    else S.ModelIssues.Add($"Связь не загружена · {link.Name} [{Key(e.Id)}].");
                }
                else if (e is RvtRoom room)
                {
                    if (room.Area <= 0)
                    {
                        layout.ZeroAreaRooms++;
                        S.Notes.Add($"Нет площади · {room.Name} [{Key(room.Id)}] · проверьте размещение, границы и связи.");
                        continue;
                    }
                    var zone = ReadRoom(room, calculator, tr, prefix);
                    if (zone.Footprint.Count == 0) S.ModelIssues.Add("Нет горизонтального основания " + zone.Label);
                    S.Rooms.Add(zone);
                }
                else if (e is Wall || e is Floor)
                {
                    string type = Id(e.GetTypeId());
                    if (!library.TryGetValue(type, out var spec))
                    {
                        spec = ReadType((HostObjAttributes)doc.GetElement(e.GetTypeId()));
                        library[type] = spec;
                    }
                    var host = new Barrier { Id = Key(e.Id), Name = spec.Name, Material = spec.Material, Mm = spec.Mm, Layers = spec.Layers, Curtain = spec.Curtain };
                    if (e is Wall wall)
                    {
                        host.Width = wall.Width * M;
                        host.FinishOnly = !host.Curtain && (host.Width < .045 || host.Name.IndexOf("отделк", StringComparison.OrdinalIgnoreCase) >= 0);
                        var box = wall.get_BoundingBox(null);
                        if (box != null && !host.FinishOnly && wall.Location is LocationCurve loc)
                        {
                            host.Z = tr.OfPoint(box.Max).Z * M;
                            host.Bottom = tr.OfPoint(box.Min).Z * M;
                            var pts = loc.Curve.Tessellate().Select(v => Point(tr.OfPoint(v))).ToArray();
                            for (int k = 1; k < pts.Length; k++)
                                host.Axis.Add(new Side { A = pts[k - 1], B = pts[k], Wall = host.Id });
                        }
                        layout.Walls.Add(host.Id, host);
                    }
                    else
                    {
                        // A finish-only floor cannot stand in for the missing structural model.
                        string caption = host.Name.ToLowerInvariant();
                        host.FinishOnly = IsFloorFinish(caption, host.Mm);
                        var faces = HostObjectUtils.GetTopFaces((Floor)e).Select(x => e.GetGeometryObjectFromReference(x)).OfType<PlanarFace>()
                            .Where(x => x.FaceNormal.Z > .9999).ToArray();
                        if (faces.Length == 0) { S.ModelIssues.Add("Наклонная плита, проверьте сечение " + host.Id); continue; }
                        host.Z = tr.OfPoint(faces[0].Origin).Z * M;
                        foreach (var f in faces) host.Face.AddRange(Triangles(f, tr));
                        layout.Floors.Add(host);
                    }
                }
                else if (e is FamilyInstance || e is Opening)
                {
                    var bb = e.get_BoundingBox(null);
                    if (bb == null) { S.ModelIssues.Add("Нет габарита " + Key(e.Id)); continue; }
                    var center = tr.OfPoint((bb.Min + bb.Max) * .5);
                    var cat = (BuiltInCategory)RevitElementIds.GetValue(e.Category.Id);
                    if (e is Opening || cat == BuiltInCategory.OST_Doors || cat == BuiltInCategory.OST_Windows)
                    {
                        Element? host = e is Opening op ? op.Host : ((FamilyInstance)e).Host;
                        var symbol = (e as FamilyInstance)?.Symbol;
                        double Param(BuiltInParameter bip, double fallback)
                        {
                            double? x = e.get_Parameter(bip)?.AsDouble() ?? symbol?.get_Parameter(bip)?.AsDouble();
                            return (x > 0 ? x.Value : fallback) * M;
                        }
                        var size = bb.Max - bb.Min;
                        layout.Openings.Add(new Aperture
                        {
                            Id = Key(e.Id),
                            Host = host == null ? "" : Key(host.Id),
                            Center = Point(center),
                            Z = center.Z * M,
                            Width = e is Opening ? size.X * M : Param(BuiltInParameter.FAMILY_WIDTH_PARAM, Math.Max(size.X, size.Y)),
                            Height = e is Opening ? size.Y * M : Param(BuiltInParameter.FAMILY_HEIGHT_PARAM, size.Z),
                            Kind = e is Opening ? "Открытый проём" : cat == BuiltInCategory.OST_Doors ? "Дверь" : "Окно"
                        });
                    }
                    else if (e is FamilyInstance f)
                    {
                        var xyz = tr.OfPoint((f.Location as LocationPoint)?.Point ?? (bb.Min + bb.Max) * .5);
                        var model = f.Symbol?.get_Parameter(BuiltInParameter.ALL_MODEL_MODEL)?.AsString();
                        string name = $"{f.Symbol?.FamilyName} · {f.Name} {model}";
                        string code = Library.Match(S.Library.Devices, name, x => x.Match, x => x.Model);
                        machines.Add((new Emitter { Name = name, Id = Key(e.Id), Device = code, X = xyz.X * M, Y = xyz.Y * M, Z = xyz.Z * M }, Point(xyz), xyz.Z * M));
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { S.ModelIssues.Add($"Пропуск {Key(e.Id)} · {ex.Message}"); }
        }
        ancestors.Remove(doc);
    }

    private static bool IsFloorFinish(string name, double mm)
    {
        return name.StartsWith("пол ") || name.StartsWith("пол_") || name.StartsWith("(полы ") ||
            name.StartsWith("(подшивка)") || name.StartsWith("(покрытие)") || name.Contains("отделк") ||
            name.Contains("чистый пол") || name.Contains("стяжк") && mm < 100;
    }

    private Barrier ReadType(HostObjAttributes type)
    {
        var b = new Barrier { Name = type.Name };
        if (type is WallType w && w.Kind == WallKind.Curtain)
        { b.Material = "Витраж"; b.Curtain = true; b.Mm = w.Width * 304.8; return b; }
        using var str = type.GetCompoundStructure();
        if (str == null) return b;
        var layers = str.GetLayers().Where(x => x.Width > .00001).ToList();
        string MaterialName(CompoundStructureLayer layer) => type.Document.GetElement(layer.MaterialId)?.Name ?? "по категории";
        b.Layers = string.Join(" + ", layers.Select(l => MaterialName(l) + " " + Spectrum.F(l.Width * 304.8) + " мм"));
        var core = layers.OrderByDescending(x => x.Function == MaterialFunctionAssignment.Structure).ThenByDescending(l => l.Width).FirstOrDefault();
        if (core == null) return b;
        b.Mm = core.Width * 304.8;
        var label = MaterialName(core) + " " + type.Name;
        b.Material = Library.Match(S.Library.Materials, label, x => x.Match, x => x.Name);
        if (b.Material == "Железобетон" && new[] { "кладка", "блок", "камень", "стяжк", "пенобетон", "керамзитобетон" }
                .Any(x => label.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0))
            b.Material = "";
        if (layers.Count > 1)
        {
            b.Layers += ". Расчёт по основному слою. Для системы задайте протокол.";
            if (b.Material == "" || b.Material == "ГКЛ" || layers.Count(x => x.Function == MaterialFunctionAssignment.Structure) > 1) b.Material = "Многослойная";
        }
        return b;
    }

    private static IEnumerable<Tri> Triangles(Face face, Transform tr)
    {
        using var mesh = face.Triangulate();
        for (int i = 0; i < mesh.NumTriangles; i++)
        {
            var t = mesh.get_Triangle(i);
            XY P(int n) => Point(tr.OfPoint(t.get_Vertex(n)));
            var q = new Tri(P(0), P(1), P(2));
            if (Tri.Area(q.Points()) > 1e-10) yield return q;
        }
    }

    private static Zone ReadRoom(RvtRoom room, SpatialElementGeometryCalculator calc, Transform tr, string prefix)
    {
        var z = new Zone
        {
            Key = prefix + ":" + Id(room.Id),
            Name = room.Number + " " + room.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString(),
            Level = room.Level?.Name ?? "",
            Area = room.Area * M * M
        };
        using var g = calc.CalculateSpatialElementGeometry(room);
        var solid = g.GetGeometry();
        z.Volume = solid.Volume * M * M * M;
        var bb = room.get_BoundingBox(null) ?? throw new FormatException("Нет габарита помещения.");
        z.Base = tr.OfPoint(bb.Min).Z * M;
        z.Height = tr.OfPoint(bb.Max).Z * M - z.Base;
        foreach (Face face in solid.Faces)
            if (face is PlanarFace f && f.FaceNormal.Z < -.9999) z.Footprint.AddRange(Triangles(f, tr));
        if (Math.Abs(z.Footprint.Sum(t => Tri.Area(t.Points())) - z.Area) > Math.Max(.05, .01 * z.Area))
            z.Info = "Площадь горизонтального основания расходится с площадью помещения.";
        if (Math.Abs(z.Height - 8 * M) < .001 || !AreaVolumeSettings.GetAreaVolumeSettings(room.Document).ComputeVolumes)
            z.Info += " Расчётный объём по границам Revit. Сверьте высоту по разрезу и объём по ОВ.";
        using var opts = new SpatialElementBoundaryOptions { SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Finish };
        foreach (var loop in room.GetBoundarySegments(opts) ?? new List<IList<BoundarySegment>>())
        {
            var points = new List<XY>();
            foreach (var segment in loop)
            {
                string key = prefix + ":" + Id(segment.ElementId);
                if (segment.LinkElementId != ElementId.InvalidElementId)
                    key = prefix + "/" + Id(segment.ElementId) + ":" + Id(segment.LinkElementId);
                var poly = segment.GetCurve().Tessellate().Select(x => Point(tr.OfPoint(x))).ToList();
                for (int i = 0; i + 1 < poly.Count; i++)
                {
                    points.Add(poly[i]);
                    z.Sides.Add(new Side { Wall = key, A = poly[i], B = poly[i + 1] });
                }
            }
            if (points.Count >= 3) z.Loops.Add(points);
        }
        return z;
    }
}
