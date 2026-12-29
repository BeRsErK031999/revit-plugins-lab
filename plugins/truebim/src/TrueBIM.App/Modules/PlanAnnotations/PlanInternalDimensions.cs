#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal static class PlanInternalDimensions
{
    internal static void Arrange(PlanContext plan)
    {
        if (plan.Chains == 0) return;
        var doc = plan.Document;
        var old = new HashSet<ElementId>(plan.Dimensions.Select(d => d.Id));
        var moved = new List<(Dimension Dimension, int Segment, XYZ Position, double? Value)>();
        var field = new PlanLayout.InternalNumbers(plan.Layout, plan.Paper);
        if (!plan.TryCreate("Проверка чисел у соседних размерных линий", () =>
        {
            doc.Regenerate();
            var context = new PlanOpeningGraphics(plan, new(plan.Paper), []) { InternalNumbers = field };
            using var exporter = new CustomExporter(doc, context)
            {
                IncludeGeometricObjects = true,
                Export2DIncludingAnnotationObjects = true,
                ShouldStopOnError = true
            };
            exporter.Export(plan.View);
            foreach (var dim in new FilteredElementCollector(doc, plan.View.Id)
                         .OfClass(typeof(Dimension)).Cast<Dimension>().ToList())
            {
                if (old.Contains(dim.Id) || dim is SpotDimension || dim.Curve is not Line line) continue;
                bool horizontal = Math.Abs(line.Direction.DotProduct(plan.View.RightDirection)) > 0.999999;
                if (!horizontal && Math.Abs(line.Direction.DotProduct(plan.View.UpDirection)) < 0.999999) continue;

                void Check(int index, XYZ source, XYZ position, double? value, Action<XYZ> assign)
                {
                    if (value is not double length) return;
                    var origin = plan.Project(source);
                    if (plan.Layout.GridClearance?.Outside(horizontal, horizontal ? origin.Y : origin.X) == true) return;
                    if (field.Refit(RevitElementIds.GetValue(dim.Id), origin, plan.Project(position),
                        horizontal, Math.Abs(length)) is not { } target) return;
                    var point = plan.Point(target, position.Z);
                    assign(point);
                    moved.Add((dim, index, point, value));
                }

                if (dim.NumberOfSegments == 0)
                {
                    if (dim.IsTextPositionAdjustable())
                        Check(-1, dim.Origin, dim.TextPosition, dim.Value, p => dim.TextPosition = p);
                    continue;
                }
                int index = 0;
                foreach (DimensionSegment s in dim.Segments)
                {
                    if (s.IsTextPositionAdjustable())
                        Check(index, s.Origin, s.TextPosition, s.Value, p => s.TextPosition = p);
                    index++;
                }
            }
            if (moved.Count == 0) return;
            doc.Regenerate();
            foreach (var (dim, index, point, value) in moved)
            {
                var seg = index < 0 ? null : dim.Segments.get_Item(index);
                if ((seg?.TextPosition ?? dim.TextPosition).DistanceTo(point) > 0.05 * plan.Paper ||
                    (seg == null ? dim.Value : seg.Value) != value)
                    throw new InvalidOperationException($"Revit изменил положение или длину размера · ID {dim.Id}.");
            }
        })) return;
        field.Reserve();
    }
}
#endif
