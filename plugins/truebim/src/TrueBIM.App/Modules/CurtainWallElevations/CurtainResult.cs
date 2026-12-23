using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.CurtainWallElevations;

internal sealed class CurtainResult
{
    internal CurtainSafety? Safety { get; set; }
    internal List<string> Warnings { get; } = new();
    internal List<string> Details { get; } = new();
    internal int MeasuredDoors, SkippedDoors, TextConflicts;
    internal bool Incomplete;
}

internal sealed class MeasuredRow
{
    public Dimension Dimension { get; }
    public string Role { get; }
    public bool Horizontal { get; }
    public double[] Nodes { get; }
    public double At { get; }
    private readonly string[] _references;
    private readonly string? _below;
    public MeasuredRow(Dimension dim, string role, bool horizontal, double[] nodes, string[] references, string? below, double at)
    {
        Dimension = dim; Role = role; Horizontal = horizontal; Nodes = nodes;
        _references = references; _below = below; At = at;
    }

    public string Describe()
    {
        var d = Dimension;
        string values = d.NumberOfSegments == 0 ? d.ValueString :
            string.Join(" + ", d.Segments.Cast<DimensionSegment>().Select(x => x.ValueString));
        return $"{Role} [{d.Id}] — опор {_references.Length}, сегментов {Nodes.Length-1}, показано {values}. " +
            "Интервалы в мм " + string.Join(" + ", Nodes.Zip(Nodes.Skip(1),(a,b) => (b-a).ToString("0.###")));
    }

    public void Check(ViewSection view)
    {
        var dim = Dimension;
        var actual = dim.References.Cast<Reference>().Select(r => r.ConvertToStableRepresentation(view.Document)).ToArray();
        if ((Nodes.Length == 2 ? dim.NumberOfSegments != 0 : dim.NumberOfSegments != Nodes.Length - 1) ||
            (!actual.SequenceEqual(_references) && !actual.Reverse().SequenceEqual(_references)) ||
            (_below != null && dim.Below != _below) || dim.IsHidden(view))
            throw new InvalidOperationException($"{Role}: изменены опоры, подпись или видимость.");
        double Position(XYZ origin) => (origin - view.Origin).DotProduct(Horizontal ? view.RightDirection : view.UpDirection) * 304.8;
        var segments = new List<(double, double)>();
        if (dim.NumberOfSegments == 0)
            segments.Add((Position(dim.Origin), Math.Abs(dim.Value ?? double.NaN) * 304.8));
        else foreach (DimensionSegment s in dim.Segments)
            segments.Add((Position(s.Origin), Math.Abs(s.Value ?? double.NaN) * 304.8));
        if (!CurtainAxisPlan.Matches(Nodes, segments))
            throw new InvalidOperationException($"{Role}: проверьте число, длины и положение сегментов размера {dim.Id}.");
    }
}
