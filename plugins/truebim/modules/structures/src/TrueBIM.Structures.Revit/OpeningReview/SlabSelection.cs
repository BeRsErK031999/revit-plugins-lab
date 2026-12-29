#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Slabs.OpeningReview;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace TrueBIM.Structures.Revit.OpeningReview;

internal static class SlabSelection
{
    internal static Floor PickFloor(UIDocument ui)
    {
        var selected = ui.Selection.GetElementIds();
        var floor = selected.Count == 1 ? ui.Document.GetElement(selected.Single()) as Floor : null;
        floor ??= (Floor)ui.Document.GetElement(ui.Selection.PickObject(ObjectType.Element, new FloorFilter(), "Выберите одно железобетонное перекрытие"));
        if (!RebarHostData.IsValidHost(floor))
            throw new InvalidOperationException("Выбранная плита не поддерживает армирование.");
        return floor;
    }

    internal static Line PickEdge(UIDocument ui, Floor floor, string prompt)
    {
        var faces = HostObjectUtils.GetTopFaces(floor);
        if (faces.Count != 1 || floor.GetGeometryObjectFromReference(faces[0]) is not PlanarFace face)
            throw new InvalidOperationException("Выберите плиту с одной плоской верхней гранью.");
        var normal = face.FaceNormal;
        var filter = new EdgeFilter(floor, normal);
        var reference = ui.Selection.PickObject(ObjectType.PointOnElement, filter, prompt);
        return filter.Resolve(reference) ?? throw new InvalidOperationException("Выберите прямую сторону этой плиты.");
    }

    private sealed class FloorFilter : ISelectionFilter
    {
        public bool AllowElement(Element e) => e is Floor;
        public bool AllowReference(Reference r, XYZ p) => false;
    }

    private sealed class EdgeFilter(Floor floor, XYZ normal) : ISelectionFilter
    {
        public bool AllowElement(Element e) => e.Id == floor.Id;
        public bool AllowReference(Reference r, XYZ p) => Resolve(r) != null;
        internal Line? Resolve(Reference r)
        {
            if (r.ElementId != floor.Id)
                return null;
            var obj = floor.GetGeometryObjectFromReference(r);
            if (obj is Edge e && e.AsCurve() is Line line && Math.Abs(line.Direction.DotProduct(normal)) < .001)
                return line;
            if (obj is PlanarFace side && Math.Abs(side.FaceNormal.DotProduct(normal)) < .5)
                return side.GetEdgesAsCurveLoops().SelectMany(l => l).OfType<Line>().Where(l => Math.Abs(l.Direction.DotProduct(normal)) < .001).OrderByDescending(l => l.Length).FirstOrDefault();
            return null;
        }
    }
}
