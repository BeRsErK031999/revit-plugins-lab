using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using TrueBIM.Structures.Core;
using NativeBar = Autodesk.Revit.DB.Structure.Rebar;

namespace TrueBIM.Structures.Revit
{
    internal static partial class RebarWriter
    {
        // Numerical tolerance for comparing the planned and returned centreline.
        // This is not a structural design or construction tolerance.
        private const double CheckMm = 0.01;

        // Share only the unit identifier across points. Revit still performs
        // each conversion with its original precision.
        private static class LengthUnits
        {
            internal static readonly ForgeTypeId Millimeters = UnitTypeId.Millimeters;
        }

        private static double Mm(double feet)
        {
            return UnitUtils.ConvertFromInternalUnits(feet, LengthUnits.Millimeters);
        }

        private static double Internal(double mm)
        {
            return UnitUtils.ConvertToInternalUnits(mm, LengthUnits.Millimeters);
        }

        private static XYZ World(SlabSnapshot slab, PointMm p)
        {
            PointMm w = slab.ToWorld(p);
            return new XYZ(Internal(w.X), Internal(w.Y), Internal(w.Z));
        }

        private static bool IsManagedLayout(NativeBar bar, Floor floor, int expected)
        {
            if(expected<1 || expected>1000 || bar.NumberOfBarPositions!=expected || bar.Quantity!=expected ||
                bar.LayoutRule!=(expected>1?RebarLayoutRule.NumberWithSpacing:RebarLayoutRule.Single))return false;
            for(int i=0;i<expected;i++) if(!bar.DoesBarExistAtPosition(i))return false;
            return bar.GetHostId() == floor.Id && bar.IsRebarShapeDriven() &&
                   bar.GetCouplerId(0) == ElementId.InvalidElementId &&
                   bar.GetCouplerId(1) == ElementId.InvalidElementId &&
                   bar.GetHookTypeId(0) == ElementId.InvalidElementId &&
                   bar.GetHookTypeId(1) == ElementId.InvalidElementId;
        }

        private static BarTypeSpec ReadType(RebarBarType type)
        {
            return type == null ? null : new BarTypeSpec(type.UniqueId, ((Element)type).Name,
                Mm(type.BarModelDiameter), Mm(type.StandardBendDiameter), type.VersionGuid,Mm(type.BarNominalDiameter));
        }

        private static void ValidateType(BarTypeSpec type, BarTypeSpec requested)
        {
            if (type == null || type.Key != requested.Key || type.Name != requested.Name ||
                type.Version != requested.Version ||
                Math.Abs(type.NominalDiameter - requested.NominalDiameter) > 0.0001 ||
                Math.Abs(type.Diameter - requested.Diameter) > 0.0001 ||
                Math.Abs(type.BendDiameter - requested.BendDiameter) > 0.0001)
                throw new InvalidOperationException("Тип «" + requested.Name +
                    "» изменён или отсутствует. Откройте настройки заново.");
        }

        private static NativeBar CreateBar(Floor floor, SlabSnapshot slab, BarPath bar, RebarBarType type)
        {
            Document doc = floor.Document;
            XYZ[] points = bar.Points.Select(p => World(slab, p)).ToArray();
            XYZ normal = points.Length == 2 ? XYZ.BasisZ :
                (points[1] - points[0]).CrossProduct(points[2] - points[1]).Normalize();
            if(points.Length==4 && (bar.Positions!=1 || !normal.IsUnitLength() ||
                Math.Abs(normal.Z)>1e-8 || Math.Abs(Mm(normal.DotProduct(points[3]-points[0])))>CheckMm))
                throw Mismatch(bar,"Плоскость скобы должна быть вертикальной и перпендикулярной грани.");
            if(bar.Positions>1)normal=DistributionAxis(slab,bar);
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
                if(bar.Positions>1)
                    using(var layout=result.GetShapeDrivenAccessor())
                        layout.SetLayoutAsNumberWithSpacing(bar.Positions,Internal(bar.Pitch),true,true,true);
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

        private static XYZ DistributionAxis(SlabSnapshot slab, BarPath bar)
        {
            var axis=bar.Group.EndsWith("X",StringComparison.Ordinal)?slab.AxisY:slab.AxisX;
            return new XYZ(axis.X,axis.Y,0);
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

        private static InvalidOperationException Mismatch(BarPath path, string reason)
        {
            return new InvalidOperationException("Стержень " + path.Key + " отличается от предпросмотра. " + reason);
        }

        private static InvalidOperationException AxisMismatch(BarPath path, int index, XYZ[] target, IList<Curve> curves)
        {
            string position = path.Positions > 1 ? "Позиция " + (index + 1) + " из " + path.Positions + ". " : "";
            if (curves.Count != 1 || !(curves[0] is Line))
                return Mismatch(path, position + "Ожидался один прямой участок. Проверьте форму арматуры.");
            XYZ from = curves[0].GetEndPoint(0), to = curves[0].GetEndPoint(1);
            if (from.DistanceTo(target[0]) > to.DistanceTo(target[0]))
            {
                XYZ swap = from;
                from = to;
                to = swap;
            }
            return Mismatch(path, position + string.Format(
                "Длина по эскизу {0:0.###} мм, в Revit {1:0.###} мм. Смещение концов {2:0.###} и {3:0.###} мм. " +
                "Проверьте форму стержня и привязки.", path.Length, Mm(curves[0].Length),
                Mm(from.DistanceTo(target[0])), Mm(to.DistanceTo(target[1]))));
        }

        private static string VerifyAndReadState(Floor host, NativeBar bar, SlabSnapshot slab, BarPath path,
            Dictionary<long, BarTypeSpec> observed)
        {
            if (bar == null) throw Mismatch(path, "После размещения элемент не найден.");
            if (!IsManagedLayout(bar,host,path.Positions))
                throw Mismatch(path, "Проверьте основу, крюки и соединения. Позиций по эскизу " +
                    path.Positions + ", в Revit " + bar.Quantity + ".");
            ElementId typeId = bar.GetTypeId();
            BarTypeSpec type;
            if (!observed.TryGetValue(typeId.NumericValue(), out type))
            {
                type = ReadType(host.Document.GetElement(typeId) as RebarBarType);
                observed.Add(typeId.NumericValue(), type);
            }
            ValidateType(type, path.Type);
            var shape = host.Document.GetElement(bar.GetShapeId()) as RebarShape;
            if (shape == null || shape.RebarStyle != RebarStyle.Standard)
                throw Mismatch(path, "Не найдена стандартная форма арматуры.");

            XYZ[] expected = path.Points.Select(p => World(slab, p)).ToArray();
            Action<int, IList<Curve>> verifyPosition = null;
            if (path.Positions > 1)
            {
                XYZ step = DistributionAxis(slab, path) * Internal(path.Pitch);
                verifyPosition = delegate(int i, IList<Curve> member)
                {
                    var offset = step * i;
                    var target = new[] { expected[0] + offset, expected[1] + offset };
                    if (!Matches(member, target, false) && !Matches(member, target, true))
                        throw AxisMismatch(path, i, target, member);
                };
            }
            if (expected.Length == 4)
            {
                IList<Curve> sharp = Centreline(bar, true);
                try
                {
                    if (!Matches(sharp, expected, false) && !Matches(sharp, expected, true))
                        throw Mismatch(path, "Изменились вершины П-образной оси. Проверьте привязки и размеры формы.");
                }
                finally { foreach (Curve curve in sharp) curve.Dispose(); }
            }

            // Use one physical centreline for both the geometry check and the saved fingerprint.
            IList<Curve> actual = Centreline(bar, false);
            try
            {
                if (expected.Length == 2)
                {
                    // Matches requires exactly one Line, including both actual endpoints.
                    if (!Matches(actual, expected, false) && !Matches(actual, expected, true))
                        throw AxisMismatch(path, 0, expected, actual);
                }
                else if (expected.Length != 4 || !MatchesBent(actual, expected, path.Type))
                    throw Mismatch(path, "Проверьте радиусы изгиба и участки П-образной формы.");
                double length = Mm(actual.Sum(c => c.Length));
                if (Math.Abs(length - path.Length) > CheckMm)
                    throw Mismatch(path, string.Format("Длина по эскизу {0:0.###} мм, в Revit {1:0.###} мм.", path.Length, length));
                return BarState(bar, type.Key, type.Diameter, type.BendDiameter, shape.UniqueId, actual, verifyPosition);
            }
            finally { foreach (Curve curve in actual) curve.Dispose(); }
        }

        private static bool MatchesBent(IList<Curve> actual, XYZ[] target, BarTypeSpec type, bool inclined = false)
        {
            if ((target.Length != 3 && target.Length != 4) || actual.Count != 2 * target.Length - 3) return false;
            for (int i = 0; i < actual.Count; i += 2)
                if (!(actual[i] is Line)) return false;
            // Revit may reverse the chain. Check every right-angle fillet.
            if (Mm(actual[0].GetEndPoint(0).DistanceTo(target[0])) > CheckMm) Array.Reverse(target);
            if (Mm(actual[0].GetEndPoint(0).DistanceTo(target[0])) > CheckMm ||
                Mm(actual[actual.Count - 1].GetEndPoint(1).DistanceTo(target[target.Length - 1])) > CheckMm) return false;
            double radius = (type.BendDiameter + type.Diameter) / 2;
            double r = Internal(radius);
            for (int i = 1; i < target.Length - 1; i++)
            {
                int j = i * 2 - 1;
                Arc bend = actual[j] as Arc;
                if (bend == null || Math.Abs(Mm(bend.Radius) - radius) > CheckMm) return false;
                XYZ corner = target[i];
                XYZ u = (target[i - 1] - corner).Normalize(), v = (target[i + 1] - corner).Normalize();
                double half = inclined ? (Math.PI - u.AngleTo(v)) / 2 : Math.PI / 4;
                double tangent = r * Math.Tan(half);
                XYZ before = u * tangent;
                XYZ after = v * tangent;
                XYZ start = corner + before, end = corner + after;
                XYZ middle = corner + (u + v).Normalize() * (r * (1 / Math.Cos(half) - 1));
                if (Mm(actual[j - 1].GetEndPoint(1).DistanceTo(start)) > CheckMm ||
                    Mm(bend.GetEndPoint(0).DistanceTo(start)) > CheckMm ||
                    Mm(bend.Evaluate(0.5, true).DistanceTo(middle)) > CheckMm ||
                    Mm(bend.GetEndPoint(1).DistanceTo(end)) > CheckMm ||
                    Mm(actual[j + 1].GetEndPoint(0).DistanceTo(end)) > CheckMm) return false;
            }
            return true;
        }

        private static void AppendPoint(StringBuilder text, XYZ p)
        {
            text.Append('|').Append(Rounded(Mm(p.X))).Append(',').Append(Rounded(Mm(p.Y)))
                .Append(',').Append(Rounded(Mm(p.Z)));
        }

        private static string ValueOf(Parameter p)
        {
            return ValueOf(p, p.StorageType);
        }

        private static string ValueOf(Parameter p, StorageType storage)
        {
            if (!p.HasValue) return "-";
            switch (storage)
            {
                case StorageType.String: return "s:" + p.AsString();
                case StorageType.Integer: return "i:" + p.AsInteger().ToString(Inv);
                case StorageType.Double: return "d:" + p.AsDouble().ToString("G14", Inv);
                case StorageType.ElementId: return "e:" + p.AsElementId().NumericValue().ToString(Inv);
                default: return "?";
            }
        }

        private static string BarState(NativeBar bar, Dictionary<long, BarTypeSpec> types,
                                       Dictionary<long, string> shapes)
        {
            Document doc = bar.Document;
            var typeId = bar.GetTypeId();
            var shapeId = bar.GetShapeId();
            BarTypeSpec type;
            string key;
            if (!types.TryGetValue(typeId.NumericValue(), out type))
            {
                type = ReadType(doc.GetElement(typeId) as RebarBarType);
                if (type == null) throw new InvalidOperationException("Не найден тип стержня " + bar.Id.NumericValue());
                types.Add(typeId.NumericValue(), type);
            }
            if (!shapes.TryGetValue(shapeId.NumericValue(), out key))
            {
                var shape = doc.GetElement(shapeId) as RebarShape;
                if (shape == null) throw new InvalidOperationException("Не найдена форма стержня " + bar.Id.NumericValue());
                key = shape.UniqueId;
                shapes.Add(shapeId.NumericValue(), key);
            }
            IList<Curve> curves = Centreline(bar, false);
            try
            {
                return BarState(bar, type.Key, type.Diameter, type.BendDiameter, key, curves);
            }
            finally { foreach (Curve curve in curves) curve.Dispose(); }
        }

        private static string BarState(NativeBar bar, string typeKey, double diameter, double bendDiameter,
            string shapeKey, IList<Curve> curves, Action<int, IList<Curve>> verifyPosition = null)
        {
            var text = new StringBuilder();
            text.Append(typeKey).Append('|').Append(shapeKey);
            // Centreline includes bends and hooks. A single straight segment
            // cannot be a hooked tie. Slab ownership checks both ends separately.
            if (curves.Count > 1)
            {
                var start = bar.GetHookTypeId(0);
                var end = bar.GetHookTypeId(1);
                if (start != ElementId.InvalidElementId || end != ElementId.InvalidElementId)
                {
                    text.Append("|hook|").Append(start.NumericValue()).Append('|').Append(bar.GetHookOrientation(0));
                    text.Append("|hook|").Append(end.NumericValue()).Append('|').Append(bar.GetHookOrientation(1));
                }
            }
            int positions=bar.NumberOfBarPositions;
            if(positions>1)
            {
                text.Append("|set|").Append(positions.ToString(Inv));
                for(int i=1;i<positions;i++)
                {
                    var set=bar.GetTransformedCenterlineCurves(false,false,false,
                        MultiplanarOption.IncludeAllMultiplanarCurves,i);
                    try
                    {
                        // Reuse each transformed curve for verification and the fingerprint.
                        // A later inspection after commit still reads the model independently.
                        if(verifyPosition!=null)verifyPosition(i,set);
                        if(set.Count!=1 || !(set[0] is Line))throw new InvalidOperationException("Изменена форма массива.");
                        AppendPoint(text,set[0].GetEndPoint(0));
                        AppendPoint(text,set[0].GetEndPoint(1));
                    }
                    finally {foreach(var curve in set)curve.Dispose();}
                }
            }
            text.Append('|').Append(Rounded(diameter)).Append('|').Append(Rounded(bendDiameter));
            if (curves.Count == 0) throw new InvalidOperationException("Не удалось прочитать ось стержня " + bar.Id.NumericValue());
            foreach (Curve c in curves)
            {
                text.Append('|').Append(c.GetType().Name).Append('|').Append(Rounded(Mm(c.Length)));
                AppendPoint(text, c.GetEndPoint(0));
                AppendPoint(text, c.Evaluate(0.5, true));
                AppendPoint(text, c.GetEndPoint(1));
            }
            // Track writes to marks, partition, comments and project parameters
            // even when geometry is unchanged. Generated read-only fields are volatile.
            var values = new List<string>();
            foreach (Parameter p in bar.Parameters)
            {
                if (p.IsReadOnly) continue;
                var storage = p.StorageType;
                if (storage == StorageType.None) continue;
                string value = ValueOf(p, storage);
                values.Add(p.Id.NumericValue().ToString(Inv) + ":" + value.Length.ToString(Inv) + ":" + value);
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
