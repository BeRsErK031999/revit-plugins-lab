#if TRUEBIM_SLAB_OPENINGS
using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.SlabReinforcement;

internal sealed record SlabOpeningContour(CurveLoop Outline, string Source, List<XYZ> Corners);

internal static class SlabOpeningContours
{
    internal static List<SlabOpeningContour> Read(Floor floor, SlabGeometry g)
    {
        var sketchOwner = SlabApi.OpeningSketchOwner(floor.Document);
        var result = new List<SlabOpeningContour>();
        // GeometryObject.Equals compares Revit's internal geometry identifiers, including
        // in 2019/2020 where GeometryObject.Id is not exposed. Keep the faces in this read only.
        var bottomSides = new HashSet<Face>(InnerLoops(g.Bottom)
            .SelectMany(loop => loop.Edges.Select(e => Side(e, g.Bottom))));
        foreach (var loop in InnerLoops(g.Top))
        {
            var owners = new HashSet<ElementId>();
            bool through = true;
            foreach (var edge in loop.Edges)
            {
                var side = Side(edge, g.Top);
                var cutters = Sources(floor, side, sketchOwner);
                if (cutters.Count == 0 || !ReachesBottom(floor, side, cutters, bottomSides, g, sketchOwner))
                {
                    through = false;
                    break;
                }
                owners.UnionWith(cutters);
            }
            if (through && IsSupported(loop.Outline, out var corners))
                result.Add(new(loop.Outline, string.Join("+", owners.Select(id => floor.Document.GetElement(id).UniqueId).OrderBy(s => s)), corners));
        }
        return result;
    }

    private static bool IsSupported(CurveLoop outline, out List<XYZ> corners)
    {
        corners = new();
        var curves = outline.ToList();
        if (curves[0] is Arc first)
            return curves.All(c => c is Arc a && a.Center.DistanceTo(first.Center) <= SlabGeometry.Tolerance &&
                Math.Abs(a.Radius - first.Radius) <= SlabGeometry.Tolerance) &&
                Math.Abs(curves.Sum(c => c.Length) - 2 * Math.PI * first.Radius) <= SlabGeometry.Tolerance;

        if (curves.Any(c => c is not Line)) return false;
        // A side can consist of several collinear Revit edges, including across the loop seam.
        var directions = curves.Cast<Line>().Select(l => l.Direction).ToList();
        for (int i = 0; i < directions.Count; i++)
        {
            var previous = directions[(i + directions.Count - 1) % directions.Count];
            if (directions[i].IsAlmostEqualTo(previous, 1e-7)) continue;
            if (Math.Abs(directions[i].DotProduct(previous)) > 1e-7) return false;
            corners.Add(curves[i].GetEndPoint(0));
        }
        return corners.Count >= 4;
    }

    private static IEnumerable<(List<Edge> Edges, CurveLoop Outline)> InnerLoops(PlanarFace face)
    {
        // On both faces the outer boundary follows the face normal counterclockwise.
        foreach (EdgeArray array in face.EdgeLoops)
        {
            var edges = array.Cast<Edge>().ToList();
            var loop = CurveLoop.Create(edges.Select(e => e.AsCurveFollowingFace(face)).ToList());
            if (!loop.IsCounterclockwise(face.FaceNormal))
                yield return (edges, loop);
        }
    }

    private static Face Side(Edge edge, Face face) =>
        edge.GetFace(0).Equals(face) ? edge.GetFace(1) : edge.GetFace(0);

    private static HashSet<ElementId> Sources(Floor floor, Face face, Func<Sketch, Element?> sketchOwner)
    {
        var ids = new HashSet<ElementId>();
        foreach (var id in floor.GetGeneratingElementIds(face))
        {
            var element = floor.Document.GetElement(id);
            if (element is Sketch sketch) element = sketchOwner(sketch);
            if (element is Opening || element is FamilyInstance family &&
                family.Category?.Id == new ElementId(BuiltInCategory.OST_GenericModel))
                ids.Add(element.Id);
        }
        return ids;
    }

    private static bool ReachesBottom(Floor floor, Face side, HashSet<ElementId> sources, HashSet<Face> bottomSides, SlabGeometry g, Func<Sketch, Element?> sketchOwner)
    {
        if (bottomSides.Contains(side)) return true;
        // A stepped cut or a layered slab can split the reveal into several faces.
        var pending = new Queue<Face>();
        var seen = new HashSet<Face> { side, g.Top, g.Bottom };
        pending.Enqueue(side);
        while (pending.Count > 0)
        {
            var face = pending.Dequeue();
            foreach (EdgeArray loop in face.EdgeLoops)
            foreach (Edge edge in loop)
            {
                var other = Side(edge, face);
                if (!seen.Add(other) || !Sources(floor, other, sketchOwner).Overlaps(sources)) continue;
                if (bottomSides.Contains(other)) return true;
                pending.Enqueue(other);
            }
        }
        return false;
    }
}
#endif
