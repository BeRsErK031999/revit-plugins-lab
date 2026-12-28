using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    // U+2300 is the diameter sign. GOST Common maps the Scandinavian
    // capital letter U+00D8 to an unrelated glyph on printed plans.
    internal const string DiameterPrefix = "⌀";
    private readonly HashSet<ElementId> roundCuts = [];

    // A round family's symbolic lines run through its centre. Check the actual
    // cut on the host before treating that elevation as the centre of a bore.
    private bool TryRoundCut(FamilyInstance hole, Run run, double min, double max, out double sill)
    {
        sill = 0;
        if (!PlanLayout.MatchesFilter(hole.Symbol.FamilyName, "кругл|round|circular")) return false;
        var centre = (max + min) / 2;
        var normal = run.Horizontal ? View.UpDirection : View.RightDirection;
        var radius = (max - min) / 2;
        var geometry = run.Wall.get_Geometry(new Options());
        if (geometry == null) return false;
        var offset = hole.LookupParameter("Смещение от уровня этажа");
        if (offset is not { HasValue: true, StorageType: StorageType.Double } ||
            Doc.GetElement(hole.LevelId) is not Level level) return false;
        var bottom = level.ProjectElevation + offset.AsDouble();
        foreach (var face in geometry.OfType<Solid>().SelectMany(s => s.Faces.OfType<CylindricalFace>()))
        {
            if (Math.Abs(face.Axis.DotProduct(normal)) < 0.999999 ||
                Math.Abs(face.get_Radius(0).GetLength() - radius) > Tolerance ||
                Math.Abs(Along(plan.Project(face.Origin), run.Horizontal) - centre) > Tolerance ||
                Math.Abs(face.Origin.Z - radius - bottom) > Tolerance) continue;
            sill = face.Origin.Z - radius;
            roundCuts.Add(hole.Id);
            return true;
        }
        return false;
    }

    private void RoundWidth(Run run, WallOpening opening, int sign, double offset)
    {
        var hole = opening.Instance;
        var label = $"Диаметр отверстия · ID {hole.Id}";
        // Reference order and surface numbers vary with the family. Probe a
        // bounded set in a rolled back transaction and validate both endpoints.
        var refs = hole.GetReferences(FamilyInstanceReferenceType.WeakReference)?.Take(12).ToArray();
        if (refs != null)
        {
            var axis = run.Axis + sign * offset;
            var line = Line.CreateBound(At(opening.Min, axis, run.Horizontal), At(opening.Max, axis, run.Horizontal));
            for (var i = 0; i < refs.Length; i++)
            for (var j = i + 1; j < refs.Length; j++)
            {
                if (!MeasuresBore(refs[i], refs[j], line, opening, run.Horizontal)) continue;
                WriteDimension([new(opening.Min, refs[i]), new(opening.Max, refs[j])],
                    run.Horizontal, axis, label, run.Axis, diameter: true);
                return;
            }
        }
        plan.Issues.Add($"{label} · нет двух проверенных опор семейства.");
    }

    private bool MeasuresBore(Reference a, Reference b, Line line, WallOpening opening, bool horizontal)
    {
        using var tx = new SubTransaction(Doc);
        tx.Start();
        try
        {
            var pair = new ReferenceArray();
            pair.Append(a);
            pair.Append(b);
            var dim = Doc.Create.NewDimension(View, line, pair);
            if (dim == null) return false;
            Doc.Regenerate();
            return dim.IsValid && dim.Value is double width &&
                Math.Abs(width - (opening.Max - opening.Min)) <= Tolerance &&
                Math.Abs(Along(plan.Project(dim.Origin), horizontal) - (opening.Max + opening.Min) / 2) <= Tolerance;
        }
        catch (Autodesk.Revit.Exceptions.ArgumentException) { return false; }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { return false; }
        finally { tx.RollBack(); }
    }
}
