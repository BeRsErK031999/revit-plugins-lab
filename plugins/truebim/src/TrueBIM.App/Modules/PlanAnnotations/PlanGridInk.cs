#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;
#endif

namespace TrueBIM.App.Modules.PlanAnnotations;

public static class PlanGridInk
{
#if REVIT2022_OR_GREATER
    // The exported line stops at the bend of a displaced grid head.
    // Model extents, even the view-specific curve, include the leader.
    internal static void Read(PlanContext plan, PlanLayout.OpeningMap map,
        List<(Grid Grid, PlanPoint A, PlanPoint B)> segments)
    {
        var paper = plan.Paper;
        var tolerance = 0.001 * paper;
        var axes = new List<(PlanBox Span, bool Host, IReadOnlyList<PlanBox> Ink)>();
        static double Length(PlanBox b) => Math.Max(b.Right - b.Left, b.Top - b.Bottom);
        bool Aligned(PlanBox a, PlanBox b) =>
            Math.Max(a.Right, b.Right) - Math.Min(a.Left, b.Left) < tolerance ||
            Math.Max(a.Top, b.Top) - Math.Min(a.Bottom, b.Bottom) < tolerance;

        foreach (var group in segments.GroupBy(s => s.Grid))
        {
            if (group.Key.Curve is not Line) continue;
            var lines = group.Select(s => PlanBox.Span(s.A, s.B))
                .Where(b => b.Right - b.Left < tolerance || b.Top - b.Bottom < tolerance)
                .OrderByDescending(Length).ToList();
            if (lines.Count == 0) continue;
            var centre = lines[0];
            var axis = lines.Where(b => Aligned(centre, b)).ToList();
            var span = new PlanBox(axis.Min(b => b.Left), axis.Min(b => b.Bottom),
                axis.Max(b => b.Right), axis.Max(b => b.Top));
            bool host = group.Key.Document.Equals(plan.Document);
            IReadOnlyList<PlanBox> ink;
            try
            {
                ink = Pattern(plan, group.Key, host, span, centre);
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { ink = []; }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) { ink = []; }
            // An unrecognised coincident line closes the gaps of the
            // other model wherever its visible extent overlaps.
            if (ink.Count == 0) ink = [span.Expand(0.075 * paper)];
            axes.Add((span, host, ink));
        }

        foreach (var axis in axes.Where(a => a.Host && a.Ink.Count > 1))
        {
            var span = axis.Span;
            var ink = axes.Where(a => Aligned(a.Span, span)).SelectMany(a => a.Ink).ToList();
            map.GridDashes(new(span.Left, span.Bottom), new(span.Right, span.Top), ink);
        }
    }

    private static IReadOnlyList<PlanBox> Pattern(PlanContext plan, Grid grid, bool host,
        PlanBox span, PlanBox centre)
    {
        if (grid.Document.GetElement(grid.GetTypeId()) is not GridType type) return [];
        var style = type.get_Parameter(BuiltInParameter.GRID_CENTER_SEGMENT_STYLE)?.AsInteger();
        // Continuous grids use one line with the end pattern throughout.
        // Custom grids have a separately patterned middle and two caps.
        if (style is not (0 or 2)) return [];
        var pattern = type.get_Parameter(style == 0 ? BuiltInParameter.GRID_END_SEGMENT_PATTERN :
            BuiltInParameter.GRID_CENTER_SEGMENT_PATTERN)?.AsElementId();
        if (pattern == null || grid.Document.GetElement(pattern) is not LinePatternElement element) return [];
        var weight = type.get_Parameter(style == 0 ? BuiltInParameter.GRID_END_SEGMENT_WEIGHT :
            BuiltInParameter.GRID_CENTER_SEGMENT_WEIGHT)?.AsInteger();
        if (weight != 1) return [];
        bool Changed(OverrideGraphicSettings settings) =>
            settings.ProjectionLineWeight > 1 || settings.ProjectionLinePatternId != ElementId.InvalidElementId &&
            settings.ProjectionLinePatternId != pattern;
        if (Changed(plan.View.GetCategoryOverrides(grid.Category.Id)) ||
            host && Changed(plan.View.GetElementOverrides(grid.Id))) return [];
        var segments = element.GetLinePattern().GetSegments();
        if (segments.Count != 4 || segments[0].Type != LinePatternSegmentType.Dash ||
            segments[1].Type != LinePatternSegmentType.Space || segments[2].Type != LinePatternSegmentType.Dot ||
            segments[3].Type != LinePatternSegmentType.Space ||
            Math.Abs(segments[1].Length - segments[3].Length) > 1e-8) return [];

        double inset = style == 0 ? 0 :
            (type.get_Parameter(BuiltInParameter.GRID_END_SEGMENTS_LENGTH)?.AsDouble() ?? -1) * plan.View.Scale;
        bool vertical = span.Right - span.Left < span.Top - span.Bottom;
        var low = vertical ? centre.Bottom - span.Bottom : centre.Left - span.Left;
        var high = vertical ? span.Top - centre.Top : span.Right - centre.Right;
        var tolerance = 0.001 * plan.Paper;
        if (Math.Abs(low - inset) > tolerance || Math.Abs(high - inset) > tolerance) return [];
        return DashDot(new(span.Left, span.Bottom), new(span.Right, span.Top), plan.Paper,
            segments[0].Length * plan.View.Scale, segments[1].Length * plan.View.Scale, inset);
    }
#endif

    // The 2D callback supplies the entire centre segment, even for a
    // dash-dot line. A zero-length Dot in the pattern prints as 1.5 pt.
    // Revit centres the repeat, sharing the residual between the two
    // outside dashes. All lengths here are in projected view units.
    public static IReadOnlyList<PlanBox> DashDot(PlanPoint start, PlanPoint end, double paper,
        double dash, double gap, double inset)
    {
        var bounds = PlanBox.Span(start, end);
        bool vertical = bounds.Right - bounds.Left < 1e-6;
        if (!vertical && bounds.Top - bounds.Bottom >= 1e-6 || paper <= 0 ||
            dash <= 0 || gap <= 0 || inset < 0) return [];
        double length = vertical ? bounds.Top - bounds.Bottom : bounds.Right - bounds.Left;
        double dot = 25.4 / 48 * paper;
        double period = dash + 2 * gap + dot;
        double span = length - 2 * inset - dash;
        int repeats = (int)Math.Round(span / period);
        if (repeats < 1 || repeats > 10000) return [];
        double first = dash + (span - repeats * period) / 2;
        if (first <= 0) return [];
        PlanPoint Point(double at) => vertical
            ? new(bounds.Left, bounds.Bottom + at)
            : new(bounds.Left + at, bounds.Bottom);
        var result = new List<PlanBox>(2 * repeats + 1);
        void Stroke(double from, double to) =>
            result.Add(PlanBox.Span(Point(from), Point(to)).Expand(0.075 * paper));

        Stroke(0, inset + first);
        for (int i = 0; i < repeats; i++)
        {
            double at = inset + first + i * period + gap;
            Stroke(at, at + dot);
            at += dot + gap;
            Stroke(at, i == repeats - 1 ? length : at + dash);
        }
        return result;
    }
}
