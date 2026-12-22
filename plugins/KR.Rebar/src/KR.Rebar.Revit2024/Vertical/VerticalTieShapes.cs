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

        static bool IsTieCandidate(RebarShape shape)
        {
            if (shape.RebarStyle != RebarStyle.StirrupTie || shape.HasEndTreatment()) return false;
            using (var multi = shape.GetMultiplanarDefinition())
            using (var definition = shape.GetRebarShapeDefinition())
            {
                var segments = definition as RebarShapeDefinitionBySegments;
                return multi == null && segments != null && segments.NumberOfSegments == 4;
            }
        }

        // Revit 2024 can raise an internal error when CreateFromCurves fails
        // to find a closed tie shape. Resolve every new tie before any deletion.
        static Dictionary<VerticalChange, Dictionary<string, RebarShape>> PrepareTieShapes(
            Document doc, VerticalChange[] pending, IDictionary<string, RebarBarType> types)
        {
            var result = new Dictionary<VerticalChange, Dictionary<string, RebarShape>>();
            RebarShape[] candidates = null;
            var allowed = new Dictionary<string, RebarShape[]>();
            foreach (var change in pending)
            {
                var selected = new Dictionary<string, RebarShape>();
                result.Add(change, selected);
                foreach (var pair in change.Paths)
                {
                    var path = pair.Value;
                    if (path.Points.Count != 5 || change.Kept.ContainsKey(pair.Key)) continue;
                    if (candidates == null)
                    {
                        using (var collector = new FilteredElementCollector(doc))
                            candidates = collector.OfClass(typeof(RebarShape)).Cast<RebarShape>()
                                .Where(IsTieCandidate).OrderBy(s => s.Id.Value).ToArray();
                    }
                    var type = types[path.Type.Key];
                    RebarShape[] choices;
                    if (!allowed.TryGetValue(path.Type.Key, out choices))
                        allowed.Add(path.Type.Key, choices = candidates.Where(s => s.GetAllowed(type)).ToArray());
                    var curves = new List<Curve>(4);
                    try
                    {
                        VerticalLines(doc, path.Points.Select(change.Host.World).ToArray(), curves);
                        var shape = choices.FirstOrDefault(s => NativeBar.RebarShapeMatchesCurvesAndHooks(
                            s, type, XYZ.BasisZ, curves, null, null, RebarHookOrientation.Left, RebarHookOrientation.Right));
                        if (shape == null)
                            throw new InvalidOperationException("Элемент " + change.Host.Element.Id.Value +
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
