using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using NativeBar = Autodesk.Revit.DB.Structure.Rebar;

namespace TrueBIM.Structures.Revit
{
    internal static partial class RebarWriter
    {
        static void VerticalLines(Document doc, XYZ[] points, List<Curve> curves)
        {
            for (int i = 1; i < points.Length; i++)
            {
                if (points[i].DistanceTo(points[i - 1]) <= doc.Application.ShortCurveTolerance)
                    throw new InvalidOperationException("Слишком короткий участок. Проверьте шаг и отступы.");
                curves.Add(Line.CreateBound(points[i - 1], points[i]));
            }
        }

        static XYZ JointNormal(XYZ[] points)
        {
            var normal = (points[1] - points[0]).CrossProduct(points[2] - points[1]).Normalize();
            if (normal.IsZeroLength()) throw new InvalidOperationException("Не определена плоскость Г-стержня.");
            return normal;
        }

        static bool IsVerticalCandidate(RebarShape shape, int count)
        {
            bool tie = count == 5;
            if (shape.RebarStyle != (tie ? RebarStyle.StirrupTie : RebarStyle.Standard) || shape.HasEndTreatment()) return false;
            using (var multi = shape.GetMultiplanarDefinition())
            using (var definition = shape.GetRebarShapeDefinition())
            {
                var segments = definition as RebarShapeDefinitionBySegments;
                return multi == null && segments != null && segments.NumberOfSegments == count - 1;
            }
        }

        internal static string CheckVerticalShapes(Document doc, VerticalChange[] changes)
        {
            var pending = changes.Where(c => c.Added > 0).ToArray();
            if (pending.Length == 0) return "";
            var types = ValidatePlanTypes(doc, pending.SelectMany(c => c.Paths.Values));
            var shapes = PrepareVerticalShapes(doc, pending, types).Values.SelectMany(v => v.Values)
                .Select(s => s.Name).Distinct().OrderBy(n => n).ToArray();
            return shapes.Length == 0 ? "" : "\nПроверены формы без крюков — " + string.Join(", ", shapes) + ".";
        }

        // Revit 2024 can raise an internal error when CreateFromCurves fails
        // to find a closed tie shape. Resolve new ties and L shapes before any deletion.
        static Dictionary<VerticalChange, Dictionary<string, RebarShape>> PrepareVerticalShapes(
            Document doc, VerticalChange[] pending, IDictionary<string, RebarBarType> types)
        {
            var result = new Dictionary<VerticalChange, Dictionary<string, RebarShape>>();
            var families = new Dictionary<int, RebarShape[]>();
            var allowed = new Dictionary<string, RebarShape[]>();
            foreach (var change in pending)
            {
                var selected = new Dictionary<string, RebarShape>();
                result.Add(change, selected);
                foreach (var pair in change.Paths)
                {
                    var path = pair.Value;
                    bool tie = path.Points.Count == 5;
                    int count = path.Points.Count;
                    if (count < 3 || change.Kept.ContainsKey(pair.Key)) continue;
                    RebarShape[] candidates;
                    if (!families.TryGetValue(count, out candidates))
                    {
                        using (var collector = new FilteredElementCollector(doc))
                            candidates = collector.OfClass(typeof(RebarShape)).Cast<RebarShape>()
                                .Where(s => IsVerticalCandidate(s, count)).OrderBy(s => s.Id.NumericValue()).ToArray();
                        families.Add(count, candidates);
                    }
                    var type = types[path.Type.Key];
                    RebarShape[] choices;
                    var key = count + ":" + path.Type.Key;
                    if (!allowed.TryGetValue(key, out choices))
                        allowed.Add(key, choices = candidates.Where(s => s.GetAllowed(type)).ToArray());
                    var curves = new List<Curve>(4);
                    try
                    {
                        var points = path.Points.Select(change.Host.World).ToArray();
                        var normal = tie || (count == 4 && path.Group != "Main") ? XYZ.BasisZ : JointNormal(points);
                        VerticalLines(doc, points, curves);
                        var shape = choices.FirstOrDefault(s => NativeBar.RebarShapeMatchesCurvesAndHooks(
                            s, type, normal, curves, null, null, RebarHookOrientation.Left, RebarHookOrientation.Right));
                        if (shape == null && count == 4)
                            throw new InvalidOperationException("Для типа «" + path.Type.Name + "» нужна трёхсегментная форма " +
                                (path.Group == "Main" ? "со смещением оси" : "П-скобы") +
                                " без крюков. Подходящих по типу " + choices.Length + ", по геометрии 0. Модель не изменена.");
                        if (shape == null && !tie)
                            throw new InvalidOperationException("Загрузите стандартную Г-форму для типа «" + path.Type.Name +
                                "» с двумя сторонами и углом 90° без крюков. Модель не изменена.");
                        if (shape == null)
                        {
                            int hooks = choices.Count(s => s.GetDefaultHookAngle(0) != 0 || s.GetDefaultHookAngle(1) != 0);
                            throw new InvalidOperationException("Элемент " + change.Host.Element.Id.NumericValue() +
                                ". Для типа «" + path.Type.Name + "» нет подходящей формы прямоугольного хомута без крюков. " +
                                "Плоских четырёхсегментных форм хомута " + candidates.Length +
                                ", подходят по типу " + choices.Length + ", из них с заданными крюками " + hooks +
                                ". Контур без крюков подошёл для 0 форм. " +
                                (choices.Length == 0 ? "" : "Проверены " + string.Join(", ", choices.Take(8).Select(s => s.Name)) +
                                    (choices.Length > 8 ? " и другие. " : ". ")) +
                                "Загрузите форму хомута с четырьмя сторонами или выберите парные П-скобы, " +
                                "если они предусмотрены проектом. Модель не изменена.");
                        }
                        selected.Add(pair.Key, shape);
                    }
                    finally { foreach (Curve curve in curves) curve.Dispose(); }
                }
            }
            return result;
        }
    }
}
