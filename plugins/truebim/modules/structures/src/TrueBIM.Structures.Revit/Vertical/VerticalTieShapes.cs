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
            return shapes.Length == 0 ? "" : "\nПроверены формы — " + string.Join(", ", shapes) + ".";
        }

        static IList<Curve> TieOutline(NativeBar bar, bool sharp)
        {
            return bar.GetTransformedCenterlineCurves(false, true, sharp,
                MultiplanarOption.IncludeAllMultiplanarCurves, 0);
        }

        // Check the actual hook geometry as well as the unhooked four-sided
        // contour. The bounding planes are in the local, possibly rotated basis.
        static bool VerifyTieEnds(NativeBar bar, XYZ[] points, RebarHookType hook)
        {
            if (points.Length != 5) return false;
            XYZ x = points[1] - points[0], y = points[3] - points[0];
            double width = x.GetLength(), height = y.GetLength(), tolerance = Internal(CheckMm);
            x = x.Normalize();
            y = y.Normalize();
            var actual = Centreline(bar, false);
            try
            {
                // A 90° bend in the body is not evidence that a hook exists.
                // Check the two free ends separately, including the straight tails.
                if (actual.Count < 11 || !(actual[0] is Line) || !(actual[actual.Count - 1] is Line) ||
                    !(actual[1] is Arc first) || !(actual[actual.Count - 2] is Arc last) ||
                    Math.Abs(first.Length / first.Radius - hook.HookAngle) > 1e-5 ||
                    Math.Abs(last.Length / last.Radius - hook.HookAngle) > 1e-5) return false;
                foreach (var curve in actual)
                foreach (var p in curve.Tessellate())
                {
                    var delta = p - points[0];
                    double u = delta.DotProduct(x), v = delta.DotProduct(y);
                    if (Math.Abs(delta.Z) > tolerance || u < -tolerance || v < -tolerance ||
                        u > width + tolerance || v > height + tolerance) return false;
                }
                return true;
            }
            finally { foreach (var curve in actual) curve.Dispose(); }
        }

        // Revit interprets the hook side in the directed contour. Both hooks
        // on this rectangular tie must turn toward its interior.
        static RebarHookOrientation InnerHookSide(XYZ[] points, XYZ normal)
        {
            double turn = (points[1] - points[0]).CrossProduct(points[2] - points[1]).DotProduct(normal);
            return turn > 0 ? RebarHookOrientation.Left : RebarHookOrientation.Right;
        }

        // Revit 2024 can raise an internal error when CreateFromCurves fails
        // to find a closed tie shape. Resolve new ties and L shapes before any deletion.
        static Dictionary<VerticalChange, Dictionary<string, RebarShape>> PrepareVerticalShapes(
            Document doc, VerticalChange[] pending, IDictionary<string, RebarBarType> types)
        {
            var result = new Dictionary<VerticalChange, Dictionary<string, RebarShape>>();
            var families = new Dictionary<int, RebarShape[]>();
            var allowed = new Dictionary<string, RebarShape[]>();
            bool shapeDefinesHooks = !pending.Any(c => c.TieHook != null) ||
                ReinforcementSettings.GetReinforcementSettings(doc).RebarShapeDefinesHooks;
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
                    var hook = tie ? change.TieHook : null;
                    if (hook != null && !type.GetHookPermission(hook.Id))
                        throw new InvalidOperationException($"Для «{type.Name}» запрещён крюк «{hook.Name}». Выберите разрешённый тип.");
                    RebarShape[] choices;
                    var key = count + ":" + path.Type.Key;
                    if (!allowed.TryGetValue(key, out choices))
                        allowed.Add(key, choices = candidates.Where(s => s.GetAllowed(type)).ToArray());
                    var curves = new List<Curve>(4);
                    try
                    {
                        var points = path.Points.Select(change.Host.World).ToArray();
                        var normal = tie || (count == 4 && path.Group != "Main" && path.Group != "LintelU") ? XYZ.BasisZ : JointNormal(points);
                        VerticalLines(doc, points, curves);
                        var start = hook == null ? RebarHookOrientation.Left : InnerHookSide(points, normal);
                        var end = hook == null ? RebarHookOrientation.Right : start;
                        var shape = choices.FirstOrDefault(s =>
                            (!tie || (hook != null && !shapeDefinesHooks) ||
                                Enumerable.Range(0,2).All(i => hook == null ? s.GetDefaultHookAngle(i) == 0 :
                                    Math.Abs(s.GetDefaultHookAngle(i) - hook.HookAngle * 180 / Math.PI) < .001 &&
                                    s.GetDefaultHookOrientation(i) == start)) &&
                            NativeBar.RebarShapeMatchesCurvesAndHooks(s, type, normal, curves, hook, hook, start, end));
                        if (shape == null && hook != null)
                            throw new InvalidOperationException($"Нет формы хомута «{type.Name}» с крюком «{hook.Name}» на обоих концах. " +
                                $"По типу подходят {choices.Length} из {candidates.Length}. Проверьте угол и контур. Оба крюка должны быть направлены внутрь. Модель не изменена.");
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
