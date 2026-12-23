using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using NativeBar = Autodesk.Revit.DB.Structure.Rebar;

namespace KR.Rebar.Revit2024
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

        static bool IsVerticalCandidate(RebarShape shape, bool tie)
        {
            if (shape.RebarStyle != (tie ? RebarStyle.StirrupTie : RebarStyle.Standard) || shape.HasEndTreatment()) return false;
            using (var multi = shape.GetMultiplanarDefinition())
            using (var definition = shape.GetRebarShapeDefinition())
            {
                var segments = definition as RebarShapeDefinitionBySegments;
                return multi == null && segments != null && segments.NumberOfSegments == (tie ? 4 : 2);
            }
        }

        // Revit 2024 can raise an internal error when CreateFromCurves fails
        // to find a closed tie shape. Resolve new ties and L shapes before any deletion.
        static Dictionary<VerticalChange, Dictionary<string, RebarShape>> PrepareVerticalShapes(
            Document doc, VerticalChange[] pending, IDictionary<string, RebarBarType> types)
        {
            var result = new Dictionary<VerticalChange, Dictionary<string, RebarShape>>();
            var families = new Dictionary<bool, RebarShape[]>();
            var allowed = new Dictionary<string, RebarShape[]>();
            foreach (var change in pending)
            {
                var selected = new Dictionary<string, RebarShape>();
                result.Add(change, selected);
                foreach (var pair in change.Paths)
                {
                    var path = pair.Value;
                    bool tie = path.Points.Count == 5;
                    if ((!tie && path.Points.Count != 3) || change.Kept.ContainsKey(pair.Key)) continue;
                    RebarShape[] candidates;
                    if (!families.TryGetValue(tie, out candidates))
                    {
                        using (var collector = new FilteredElementCollector(doc))
                            candidates = collector.OfClass(typeof(RebarShape)).Cast<RebarShape>()
                                .Where(s => IsVerticalCandidate(s, tie)).OrderBy(s => s.Id.NumericValue()).ToArray();
                        families.Add(tie, candidates);
                    }
                    var type = types[path.Type.Key];
                    RebarShape[] choices;
                    var key = (tie ? "T" : "L") + path.Type.Key;
                    if (!allowed.TryGetValue(key, out choices))
                        allowed.Add(key, choices = candidates.Where(s => s.GetAllowed(type)).ToArray());
                    var curves = new List<Curve>(4);
                    try
                    {
                        var points = path.Points.Select(change.Host.World).ToArray();
                        var normal = tie ? XYZ.BasisZ : JointNormal(points);
                        VerticalLines(doc, points, curves);
                        var shape = choices.FirstOrDefault(s => NativeBar.RebarShapeMatchesCurvesAndHooks(
                            s, type, normal, curves, null, null, RebarHookOrientation.Left, RebarHookOrientation.Right));
                        if (shape == null && !tie)
                            throw new InvalidOperationException("Загрузите стандартную Г-форму для типа «" + path.Type.Name +
                                "» с двумя сторонами и углом 90° без крюков. Модель не изменена.");
                        if (shape == null)
                            throw new InvalidOperationException("Элемент " + change.Host.Element.Id.NumericValue() +
                                ". Для типа «" + path.Type.Name + "» нет подходящей формы прямоугольного хомута без крюков. " +
                                "Загрузите форму хомута с четырьмя сторонами или выберите парные П-скобы, " +
                                "если они предусмотрены проектом. Модель не изменена.");
                        selected.Add(pair.Key, shape);
                    }
                    finally { foreach (Curve curve in curves) curve.Dispose(); }
                }
            }
            return result;
        }
    }
}
