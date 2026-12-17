using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using KR.Rebar.Core;

namespace KR.Rebar.Revit2024
{
    // Call only in the Revit API context. Nothing returned holds an API object.
    internal static class SlabReader
    {
        const double AngularTolerance = 1e-8;

        public static SlabSnapshot Read(Floor floor)
        {
            if (floor == null || !floor.IsValidObject)
                throw Invalid("Плита отсутствует или удалена. Выберите перекрытие или фундаментную плиту.");
            if (floor.Document.IsLinked)
                throw Invalid("Выбрана плита в связанной модели. Выберите плиту текущего проекта.");
            if (!RebarHostData.IsValidHost(floor))
                throw Invalid("Плита не принимает арматуру. Проверьте несущий признак и материал плиты.");

            FloorType type = floor.FloorType;
            if (type == null)
                throw Invalid("Не удалось определить тип плиты.");

            // A finish layer must not be mistaken for the outside of structural concrete.
            using (var structure = type.GetCompoundStructure())
            {
                if (structure != null)
                {
                    int layers = 0;
                    for (int i = 0; i < structure.LayerCount; ++i)
                        if (Mm(structure.GetLayerWidth(i)) > SlabGeometry.Epsilon) layers++;
                    if (layers > 1)
                        throw Invalid("В плите несколько слоёв. Выберите отдельную несущую плиту без отделки.");
                }
            }

            try
            {
                var upper = FaceContours(floor, HostObjectUtils.GetTopFaces(floor), true);
                var lower = FaceContours(floor, HostObjectUtils.GetBottomFaces(floor), false);
                var volume = ReadPrismVolume(floor);
                string name = (type.IsFoundationSlab ? "Фундаментная плита" : "Перекрытие") +
                    " · " + ((Element)type).Name;
                return SlabGeometry.Parse(floor.UniqueId, name, upper, lower, volume);
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException ex)
            {
                throw new InvalidOperationException("Revit не вернул грани плиты. Проверьте конструкцию и вырезы.", ex);
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException ex)
            {
                throw new InvalidOperationException("Не удалось проверить тело плиты. Проверьте геометрию в Revit.", ex);
            }
        }

        static PointMm[][] FaceContours(Floor floor, IList<Reference> refs, bool top)
        {
            if (refs == null || refs.Count != 1)
                throw Invalid("Нужны одна верхняя и одна нижняя грань. Проверьте ступени, уклоны и разделённые поверхности.");
            var face = floor.GetGeometryObjectFromReference(refs[0]) as PlanarFace;
            if (face == null || face.IsTwoSided || !Horizontal(face.FaceNormal) ||
                (face.FaceNormal.Z > 0) != top)
                throw Invalid("Плита имеет уклон или неплоскую грань. Выберите горизонтальную плиту.");

            var loops = face.GetEdgesAsCurveLoops();
            if (loops.Count > SlabSnapshot.MaxOpenings + 1)
                throw Invalid("Слишком много проёмов. Предел " + SlabSnapshot.MaxOpenings + ".");
            var result = new List<PointMm[]>();
            foreach (var loop in loops)
            {
                var points = new List<PointMm>();
                XYZ previous = null;
                XYZ first = null;
                foreach (var edge in loop)
                {
                    if (!(edge is Line) || !edge.IsBound)
                        throw Invalid("Найдены дуги или кривые. Нужны прямые стороны плиты и отверстия.");
                    XYZ start = edge.GetEndPoint(0);
                    if (first == null) first = start;
                    if (previous != null && Mm(previous.DistanceTo(start)) > SlabGeometry.Epsilon)
                        throw Invalid("Контур грани разорван. Проверьте вырезы и стыки границы.");
                    points.Add(new PointMm(Mm(start.X), Mm(start.Y), Mm(start.Z)));
                    previous = edge.GetEndPoint(1);
                }
                if (first == null || Mm(previous.DistanceTo(first)) > SlabGeometry.Epsilon)
                    throw Invalid("Контур плиты или проёма не замкнут.");
                result.Add(points.ToArray());
            }
            return result.ToArray();
        }

        static bool Horizontal(XYZ normal)
        {
            return Math.Abs(normal.X) <= AngularTolerance && Math.Abs(normal.Y) <= AngularTolerance;
        }

        static double ReadPrismVolume(Floor floor)
        {
            using (var options = new Options { DetailLevel = ViewDetailLevel.Fine, ComputeReferences = false })
            using (var geo = floor.get_Geometry(options))
            {
                if (geo == null) throw Invalid("У плиты нет доступной геометрии.");
                double? volume = null;
                foreach (GeometryObject part in geo)
                {
                    if (part is GeometryInstance || part is Mesh)
                        throw Invalid("В плите присутствует вложенная или сеточная геометрия. Требуется цельное тело.");
                    var body = part as Solid;
                    if (body == null || body.Faces.Size == 0) continue;
                    if (volume.HasValue)
                        throw Invalid("Плита разделена на несколько тел. Выберите неразрывную однослойную плиту.");
                    int caps = 0;
                    foreach (Face raw in body.Faces)
                    {
                        var side = raw as PlanarFace;
                        if (side == null || side.IsTwoSided)
                            throw Invalid("В теле плиты есть неплоская или вырожденная грань.");
                        if (Horizontal(side.FaceNormal)) caps++;
                        else if (Math.Abs(side.FaceNormal.Z) > AngularTolerance)
                            throw Invalid("Поддерживаются только вертикальные торцы и сквозные отверстия без скосов.");
                    }
                    if (caps != 2)
                        throw Invalid("Обнаружена ниша, уступ или разделённая горизонтальная поверхность.");
                    volume = UnitUtils.ConvertFromInternalUnits(body.Volume, UnitTypeId.CubicMillimeters);
                }
                if (!volume.HasValue) throw Invalid("Не удалось найти твердотельную геометрию плиты.");
                return volume.Value;
            }
        }

        public static List<BarTypeSpec> Types(Document doc)
        {
            var result = new List<BarTypeSpec>();
            using (var collector = new FilteredElementCollector(doc))
            {
                foreach (RebarBarType t in collector.OfClass(typeof(RebarBarType)).WhereElementIsElementType())
                {
                    double d = Mm(t.BarModelDiameter);
                    double bend = Mm(t.StandardBendDiameter);
                    if (d > 0 && !double.IsInfinity(d) && bend >= 0 && !double.IsInfinity(bend))
                        result.Add(new BarTypeSpec(t.UniqueId, ((Element)t).Name, d, bend, t.VersionGuid, Mm(t.BarNominalDiameter)));
                }
            }
            return result.OrderBy(t => t.Diameter).ThenBy(t => t.Name, StringComparer.CurrentCulture)
                .ThenBy(t => t.Key, StringComparer.Ordinal).ToList();
        }

        // Top, bottom, other. A mixed or unspecified cover has no single automatic default.
        public static double?[] Covers(Floor floor)
        {
            double?[] values = new double?[3];
            bool[] mixed = new bool[3];
            using (var host = RebarHostData.GetRebarHostData(floor))
            {
                if (host == null) return values;
                foreach (Reference r in host.GetExposedFaces())
                {
                    var face = floor.GetGeometryObjectFromReference(r) as PlanarFace;
                    if (face == null) continue;
                    int group = Horizontal(face.FaceNormal) ? (face.FaceNormal.Z > 0 ? 0 : 1) : 2;
                    var cover = host.GetCoverType(r);
                    if (cover == null) continue;
                    double current = Mm(cover.CoverDistance);
                    if (values[group].HasValue && Math.Abs(values[group].Value - current) > SlabGeometry.Epsilon)
                        mixed[group] = true;
                    values[group] = current;
                }
            }

            var ids = new[] { BuiltInParameter.CLEAR_COVER_TOP, BuiltInParameter.CLEAR_COVER_BOTTOM,
                              BuiltInParameter.CLEAR_COVER_OTHER };
            for (int i = 0; i < values.Length; ++i)
            {
                if (mixed[i]) values[i] = null;
                else if (!values[i].HasValue)
                {
                    var parameter = floor.get_Parameter(ids[i]);
                    if (parameter == null || !parameter.HasValue || parameter.StorageType != StorageType.ElementId)
                        continue;
                    var cover = floor.Document.GetElement(parameter.AsElementId()) as RebarCoverType;
                    if (cover != null) values[i] = Mm(cover.CoverDistance);
                }
            }
            return values;
        }

        static double Mm(double feet) { return UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters); }
        static InvalidOperationException Invalid(string message) { return new InvalidOperationException(message); }
    }
}
