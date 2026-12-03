using System.Windows;
using System.Windows.Media;
using Autodesk.Revit.DB;
using TrueBIM.App.Modules.FinishSchedule.Services;
using Shape = System.Windows.Media.Geometry;
using Point = System.Windows.Point;

namespace TrueBIM.App.Modules.FinishSchedule.Revit;

/// <summary>Rejects wall candidates only when their plan projections are separated.</summary>
internal sealed class FinishWallPlanFilter(FinishElementGeometryCache elements)
{
    // Feet. Include the approximation error of both outlines in the existing contact tolerance.
    private const double ChordError = 0.001;
    private const double GeometryTolerance = 0.00001;
    private readonly Pen contactMargin = new(Brushes.Black,
        2 * (FinishCandidateSearchRules.HorizontalToleranceInternal + 2 * ChordError + GeometryTolerance));
    private readonly Dictionary<long, IReadOnlyList<Shape>?> walls = [];
    private readonly Dictionary<long, IReadOnlyList<Shape>?> rooms = [];

    public bool CanTouch(long roomId, FinishRoomGeometryData room, long wallId)
    {
        if (!rooms.TryGetValue(roomId, out var roomPlan))
            rooms[roomId] = roomPlan = ReadPlan([room.Solid], room);
        if (roomPlan is null) return true;
        if (!walls.TryGetValue(wallId, out var wallPlan))
            walls[wallId] = wallPlan = ReadPlan(elements.Get(wallId).Geometry?.Solids);
        return wallPlan is null || wallPlan.Any(wall => roomPlan.Any(outline =>
            wall.FillContainsWithDetail(outline, GeometryTolerance, ToleranceType.Absolute) != IntersectionDetail.Empty
            || wall.StrokeContainsWithDetail(contactMargin, outline, GeometryTolerance, ToleranceType.Absolute) != IntersectionDetail.Empty));
    }

    private static IReadOnlyList<Shape>? ReadPlan(IReadOnlyList<Solid>? solids, FinishRoomGeometryData? room = null)
    {
        if (solids is null || solids.Count == 0) return null;
        try
        {
            List<Shape> plan = [];
            foreach (Solid solid in solids)
            {
                // A vertical ray through a closed solid exits through an upward-facing surface.
                // Project each such face separately to retain steps, holes and disconnected pieces.
                int previousCount = plan.Count;
                foreach (Face face in solid.Faces)
                {
                    if (face is CylindricalFace cylinder && cylinder.Axis.CrossProduct(XYZ.BasisZ).IsZeroLength()) continue;
                    if (face is not PlanarFace plane) return null;
                    if (plane.FaceNormal.Z <= 1e-10) continue;
                    var outline = ReadOutline(plane.GetEdgesAsCurveLoops());
                    if (outline is null) return null;
                    plan.Add(outline);
                }
                if (plan.Count == previousCount) return null;
            }
            if (room is not null)
            {
                // Elevated reveals can use the computation-plane contour as well as the actual room solid.
                using SpatialElementBoundaryOptions options = new() { SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Finish };
                var loops = room.Room.GetBoundarySegments(options);
                if (loops is { Count: > 0 })
                {
                    var outline = ReadOutline(loops.Select(loop => loop.Select(segment => segment.GetCurve())));
                    if (outline is null) return null;
                    plan.Add(outline);
                }
            }
            return plan;
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException)
        {
            // If Revit cannot project a solid, use the existing 3D contact checks for its candidates.
            return null;
        }
    }

    private static Shape? ReadOutline(IEnumerable<IEnumerable<Curve>> loops)
    {
        StreamGeometry shape = new() { FillRule = FillRule.EvenOdd };
        using (var writer = shape.Open())
        {
            foreach (var loop in loops)
            {
                List<Point> points = [];
                foreach (Curve curve in loop)
                {
                    if (!curve.IsBound) return null;
                    XYZ start = curve.GetEndPoint(0);
                    Point next = new(start.X, start.Y);
                    if (points.Count > 0 && (next - points[points.Count - 1]).Length > 2 * ChordError) return null;
                    points.Add(next);
                    if (curve is Arc arc)
                    {
                        // Limit the sagitta of every chord, including arcs in a tilted plane.
                        double maxAngle = 2 * Math.Acos(Math.Max(0, 1 - ChordError / arc.Radius));
                        int count = (int)Math.Ceiling(arc.Length / (arc.Radius * maxAngle));
                        for (int i = 1; i < count; i++)
                        {
                            XYZ point = arc.Evaluate((double)i / count, true);
                            points.Add(new Point(point.X, point.Y));
                        }
                    }
                    else if (curve is not Line) return null;
                    XYZ end = curve.GetEndPoint(1);
                    points.Add(new Point(end.X, end.Y));
                }
                if (points.Count < 3 || (points[0] - points[points.Count - 1]).Length > 2 * ChordError) return null;
                writer.BeginFigure(points[0], true, true);
                writer.PolyLineTo(points.Skip(1).ToArray(), true, false);
            }
        }
        shape.Freeze();
        return shape.GetArea(GeometryTolerance, ToleranceType.Absolute) > 0 ? shape : null;
    }
}
