using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using KR.Rebar.Core;
using NativeBar = Autodesk.Revit.DB.Structure.Rebar;

namespace KR.Rebar.Revit2024
{
    internal static partial class RebarWriter
    {
        // Numerical tolerance for comparing the planned and returned centreline.
        // This is not a structural design or construction tolerance.
        private const double CheckMm = 0.01;

        private static double Mm(double feet)
        {
            return UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters);
        }

        private static double Internal(double mm)
        {
            return UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);
        }

        private static XYZ World(SlabSnapshot slab, PointMm p)
        {
            PointMm w = slab.ToWorld(p);
            return new XYZ(Internal(w.X), Internal(w.Y), Internal(w.Z));
        }

        private static bool IsSingle(NativeBar bar, Floor floor)
        {
            return bar.GetHostId() == floor.Id && bar.IsRebarShapeDriven() &&
                   bar.LayoutRule == RebarLayoutRule.Single && bar.Quantity == 1 &&
                   bar.NumberOfBarPositions == 1 && bar.DoesBarExistAtPosition(0) &&
                   bar.GetCouplerId(0) == ElementId.InvalidElementId &&
                   bar.GetCouplerId(1) == ElementId.InvalidElementId &&
                   bar.GetHookTypeId(0) == ElementId.InvalidElementId &&
                   bar.GetHookTypeId(1) == ElementId.InvalidElementId;
        }

        private static void ValidateType(RebarBarType type, BarTypeSpec requested)
        {
            if (type == null || type.UniqueId != requested.Key || ((Element)type).Name != requested.Name ||
                type.VersionGuid != requested.Version ||
                Math.Abs(Mm(type.BarModelDiameter) - requested.Diameter) > 0.0001 ||
                Math.Abs(Mm(type.StandardBendDiameter) - requested.BendDiameter) > 0.0001)
                throw new InvalidOperationException("Тип «" + requested.Name +
                    "» изменён или отсутствует. Откройте настройки заново.");
        }

        private static NativeBar CreateBar(Floor floor, SlabSnapshot slab, BarPath bar, RebarBarType type)
        {
            Document doc = floor.Document;
            XYZ[] points = bar.Points.Select(p => World(slab, p)).ToArray();
            XYZ normal = points.Length == 2 ? XYZ.BasisZ :
                (points[1] - points[0]).CrossProduct(points[2] - points[1]).Normalize();
            var curves = new List<Curve>();
            try
            {
                for (int i = 1; i < points.Length; i++)
                {
                    if (points[i].DistanceTo(points[i - 1]) <= doc.Application.ShortCurveTolerance)
                        throw new InvalidOperationException("Участок " + bar.Key +
                            " короче минимума Revit. Измените отступ или расположение стержня.");
                    curves.Add(Line.CreateBound(points[i - 1], points[i]));
                }
                // API takes the path BEFORE filleting. A matching loaded standard
                // shape is mandatory. Never invent shapes or switch to free-form.
                NativeBar result = NativeBar.CreateFromCurves(doc, RebarStyle.Standard,
                    type, null, null, floor, normal, curves,
                    RebarHookOrientation.Left, RebarHookOrientation.Right, true, false);
                if (result == null) throw new InvalidOperationException("Подходящая форма не найдена.");
                return result;
            }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Стержень " + bar.Key + ". Для типа «" + bar.Type.Name +
                    "» требуется подходящая загруженная " + (points.Length == 2 ? "прямая" : "П-образная") +
                    " форма без крюков. Проверьте форму и размеры. " + ex.Message, ex);
            }
            finally
            {
                foreach (Curve curve in curves) curve.Dispose();
            }
        }

        private static IList<Curve> Centreline(NativeBar bar, bool sharp)
        {
            return bar.GetTransformedCenterlineCurves(false, false, sharp,
                MultiplanarOption.IncludeAllMultiplanarCurves, 0);
        }

        private static bool Matches(IList<Curve> actual, XYZ[] target, bool reverse)
        {
            if (actual.Count != target.Length - 1) return false;
            for (int i = 0; i < actual.Count; i++)
            {
                if (!(actual[i] is Line)) return false;
                int a = reverse ? target.Length - 1 - i : i;
                int b = reverse ? a - 1 : a + 1;
                if (Mm(actual[i].GetEndPoint(0).DistanceTo(target[a])) > CheckMm ||
                    Mm(actual[i].GetEndPoint(1).DistanceTo(target[b])) > CheckMm) return false;
            }
            return true;
        }

        private static void VerifyBar(Floor host, NativeBar bar, SlabSnapshot slab, BarPath path)
        {
            var mismatch = new InvalidOperationException("Результат Revit отличается от эскиза стержня " +
                path.Key + ". Проверьте привязки, форму, диаметр и длины.");
            if (bar == null || !IsSingle(bar, host)) throw mismatch;
            ValidateType(host.Document.GetElement(bar.GetTypeId()) as RebarBarType, path.Type);
            var shape = host.Document.GetElement(bar.GetShapeId()) as RebarShape;
            if (shape == null || shape.RebarStyle != RebarStyle.Standard) throw mismatch;

            XYZ[] expected = path.Points.Select(p => World(slab, p)).ToArray();
            IList<Curve> sharp = Centreline(bar, true);
            try
            {
                if (!Matches(sharp, expected, false) && !Matches(sharp, expected, true)) throw mismatch;
            }
            finally { foreach (Curve curve in sharp) curve.Dispose(); }

            IList<Curve> actual = Centreline(bar, false);
            try
            {
                int count = expected.Length == 2 ? 1 : 5;
                if (actual.Count != count || Math.Abs(Mm(actual.Sum(c => c.Length)) - path.Length) > CheckMm)
                    throw mismatch;
                for (int i = 0; i < count; i++)
                {
                    if (i % 2 == 0)
                    {
                        if (!(actual[i] is Line)) throw mismatch;
                    }
                    else
                    {
                        Arc bend = actual[i] as Arc;
                        double radius = (path.Type.BendDiameter + path.Type.Diameter) / 2;
                        if (bend == null || Math.Abs(Mm(bend.Radius) - radius) > CheckMm) throw mismatch;
                    }
                }
            }
            finally { foreach (Curve curve in actual) curve.Dispose(); }
        }


        private static void AppendPoint(StringBuilder text, XYZ p)
        {
            text.Append('|').Append(Rounded(Mm(p.X))).Append(',').Append(Rounded(Mm(p.Y)))
                .Append(',').Append(Rounded(Mm(p.Z)));
        }

        private static string ValueOf(Parameter p)
        {
            if (!p.HasValue) return "-";
            switch (p.StorageType)
            {
                case StorageType.String: return "s:" + p.AsString();
                case StorageType.Integer: return "i:" + p.AsInteger().ToString(Inv);
                case StorageType.Double: return "d:" + p.AsDouble().ToString("G14", Inv);
                case StorageType.ElementId: return "e:" + p.AsElementId().Value.ToString(Inv);
                default: return "?";
            }
        }

        private static string BarState(NativeBar bar)
        {
            Document doc = bar.Document;
            var text = new StringBuilder();
            var type = (RebarBarType)doc.GetElement(bar.GetTypeId());
            text.Append(type.UniqueId).Append('|').Append(doc.GetElement(bar.GetShapeId()).UniqueId);
            text.Append('|').Append(Rounded(Mm(type.BarModelDiameter))).Append('|')
                .Append(Rounded(Mm(type.StandardBendDiameter)));
            IList<Curve> curves = Centreline(bar, false);
            try
            {
                if (curves.Count == 0) throw new InvalidOperationException("Не удалось прочитать ось стержня " + bar.Id.Value);
                foreach (Curve c in curves)
                {
                    text.Append('|').Append(c.GetType().Name).Append('|').Append(Rounded(Mm(c.Length)));
                    AppendPoint(text, c.GetEndPoint(0));
                    AppendPoint(text, c.Evaluate(0.5, true));
                    AppendPoint(text, c.GetEndPoint(1));
                }
            }
            finally { foreach (Curve curve in curves) curve.Dispose(); }

            // Track writes to marks, partition, comments and project parameters
            // even when geometry is unchanged. Generated read-only fields are volatile.
            var values = new List<string>();
            foreach (Parameter p in bar.Parameters)
            {
                if (p.IsReadOnly || p.StorageType == StorageType.None) continue;
                string value = ValueOf(p);
                values.Add(p.Id.Value.ToString(Inv) + ":" + value.Length.ToString(Inv) + ":" + value);
            }
            text.Append('|').Append(Digest(values));
            text.Append('|').Append(Digest(bar.GetEntitySchemaGuids()
                .Where(id => id != StorageId).Select(id => id.ToString("D"))));
            text.Append('|').Append(PreferredConstraints(bar));
            return Hash(text.ToString());
        }

        private static string PreferredConstraints(NativeBar bar)
        {
            var values = new List<string>();
            RebarConstraintsManager constraints;
            try { constraints = bar.GetRebarConstraintsManager(); }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException)
            {
                // Revit explicitly signals bars without editable external constraints this way.
                return "no-editable-constraints";
            }
            using (var manager = constraints)
            {
                if (manager == null) return "";
                foreach (RebarConstrainedHandle handle in manager.GetAllHandles())
                using (handle)
                using (var c = manager.GetPreferredConstraintOnHandle(handle))
                {
                    if (c == null) continue;
                    var value = new StringBuilder();
                    value.Append(handle.GetHandleType());
                    if (handle.IsEdgeHandle()) value.Append(':').Append(handle.GetEdgeNumber());
                    value.Append(':').Append(c.GetConstraintType());
                    for (int j = 0; j < c.NumberOfTargets; j++)
                    {
                        value.Append('|').Append(c.GetTargetElement(j).UniqueId);
                        if (c.IsToHostFaceOrCover())
                            value.Append(':').Append(c.GetTargetHostFaceReference(j).ConvertToStableRepresentation(bar.Document));
                    }
                    if (c.IsFixedDistanceToHostFace()) value.Append(':').Append(Rounded(Mm(c.GetDistanceToTargetHostFace())));
                    else if (c.IsToCover()) value.Append(':').Append(Rounded(Mm(c.GetDistanceToTargetCover())));
                    else if (c.IsToOtherRebar()) value.Append(':').Append(c.GetTargetRebarConstraintType());
                    values.Add(value.ToString());
                }
            }
            return Digest(values);
        }
    }
}
