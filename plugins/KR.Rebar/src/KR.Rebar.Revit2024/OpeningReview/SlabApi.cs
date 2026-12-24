#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using KR.Rebar.Slabs.OpeningReview;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace KR.Rebar.Revit2024.OpeningReview;

internal static class SlabApi
{
    internal static double NominalDiameter(this RebarBarType type) => type.BarNominalDiameter;
    internal static double ModelDiameter(this RebarBarType type) => type.BarModelDiameter;
    internal static bool IsLength(Definition definition) => definition.GetDataType() == SpecTypeId.Length;
    internal static Func<Sketch, Element?> OpeningSketchOwner(Document document) =>
        sketch => document.GetElement(sketch.OwnerId);
}
