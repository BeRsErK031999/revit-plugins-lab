#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Slabs.OpeningReview;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using NativeBar = Autodesk.Revit.DB.Structure.Rebar;

namespace TrueBIM.Structures.Revit.OpeningReview;

internal sealed record SlabEndCheck(NativeBar Bar, List<XYZ[]> Positions)
{
    private const double Tolerance = 0.15 * SlabGeometry.Mm;
    internal double OpeningRadius { get; init; }

    // Position tolerance must not allow a Revit constraint to lengthen a 1000 mm leg.
    private bool TooLong(Curve leg) => leg.Length + OpeningRadius >
        (TrueBIM.Openings.OpeningBendRule.Limit + TrueBIM.Openings.OpeningBendRule.Roundoff) * SlabGeometry.Mm;

    private IList<Curve> Lines(int index) =>
        Bar.GetTransformedCenterlineCurves(false, true, true, MultiplanarOption.IncludeAllMultiplanarCurves, index);

    internal bool Matches()
    {
        if (Bar.Quantity != Positions.Count) return false;
        for (int i = 0; i < Positions.Count; i++)
        {
            var lines = Lines(i);
            try
            {
                if (lines.Count != Positions[i].Length - 1 || lines.Any(c => c is not Line)) return false;
                if (OpeningRadius > 0 && (TooLong(lines[0]) || TooLong(lines[2]))) return false;
                var vertices = lines.SelectMany(c => new[] { c.GetEndPoint(0), c.GetEndPoint(1) }).ToList();
                if (Positions[i].Any(p => !vertices.Any(v => p.DistanceTo(v) <= Tolerance))) return false;
            }
            finally { foreach (var c in lines) c.Dispose(); }
        }
        return true;
    }

    internal void RestoreDimensions(RebarShape shape)
    {
        var actual = Lines(0);
        try
        {
            var expected = Positions[0];
            if (actual.Count != expected.Length - 1) return;
            var definition = (RebarShapeDefinitionBySegments)shape.GetRebarShapeDefinition();
            var changed = new HashSet<ElementId>();
            for (int i = 0; i < actual.Count; i++)
            {
                double difference = expected[i].DistanceTo(expected[i + 1]) - actual[i].Length;
                if (Math.Abs(difference) <= Tolerance && !(OpeningRadius > 0 && i != 1 && TooLong(actual[i]))) continue;
                var id = definition.GetSegment(i).GetConstraints().OfType<RebarShapeConstraintSegmentLength>()
                    .Select(c => c.GetParamId()).FirstOrDefault();
                if (id == null || !changed.Add(id)) continue;
                var parameter = Bar.Parameters.Cast<Parameter>().FirstOrDefault(p => p.Id == id);
                if (parameter != null && !parameter.IsReadOnly) parameter.Set(parameter.AsDouble() + difference);
            }
        }
        finally { foreach (var c in actual) c.Dispose(); }
    }

    internal void RestorePosition()
    {
        var lines = Lines(0);
        try
        {
            if (lines.Count != Positions[0].Length - 1) return;
            int middle = lines.Count / 2;
            XYZ delta = (Positions[0][middle] + Positions[0][middle + 1]) / 2 - lines[middle].Evaluate(0.5, true);
            if (delta.GetLength() > Tolerance) ElementTransformUtils.MoveElement(Bar.Document, Bar.Id, delta);
        }
        finally { foreach (var c in lines) c.Dispose(); }
    }
}
