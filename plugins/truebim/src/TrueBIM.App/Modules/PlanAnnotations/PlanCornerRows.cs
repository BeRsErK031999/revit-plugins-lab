using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    // A transverse tie can be drawn before the opening in the wall
    // it measures. Only rows made by this pass are eligible for a move.
    private sealed record ReturnRow(ElementId Jamb, Run Host, Dimension Dimension,
        DimensionLane Lane, double[] Stations);

    private readonly List<ReturnRow> returnsAtOpenings = [];
    private readonly HashSet<ElementId> pairedHosts = [];
    private readonly HashSet<ElementId> pairedJambs = [];

    private (ReturnRow Row, DimensionLane Tie, DimensionLane Opening)? TryCorner(
        Run jamb, double[] stations, IReadOnlyList<double> widths, double height, bool keepSide, double axis)
    {
        if (stations.Length != 3 || retryLabels != null || settings.Sample != null) return null;
        var paper = plan.Paper;
        // The width needs its own inline slot. Two external labels
        // beside the return would require a third free route at the corner.
        if (stations[1] - stations[0] < widths[0] + 0.4 * paper &&
            stations[2] - stations[1] < widths[1] + 0.4 * paper) return null;
        foreach (var row in returnsAtOpenings)
        {
            if (row.Jamb != jamb.Wall.Id || row.Host.Horizontal == jamb.Horizontal ||
                row.Lane.Axis <= stations[0] || row.Lane.Axis >= stations[2]) continue;
            var toward = Math.Sign((row.Stations[0] + row.Stations[2]) / 2 - jamb.Axis);
            if (toward == 0 || keepSide && toward * (axis - jamb.Axis) < 0) continue;
            var result = DimensionLane.PairAtOpening(plan.Layout, paper, jamb.Horizontal,
                stations, widths, height, jamb.Axis, toward, row.Lane, row.Stations, row.Host.Axis,
                row.Host.Wall.Width / 2);
            if (result is not { } pair) continue;
            PlanDimensionLayout.Position(plan, row.Dimension, row.Stations, row.Host.Horizontal, row.Lane.Axis, pair.Tie);
            return (row, pair.Tie, pair.Opening);
        }
        return null;
    }
}
