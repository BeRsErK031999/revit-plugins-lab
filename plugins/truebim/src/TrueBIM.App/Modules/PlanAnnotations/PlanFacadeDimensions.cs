using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    private List<Station>? ProjectingPiers(IReadOnlyList<Station> row, Run sample, double boundary, int sign,
        bool sills, out bool clearPiers)
    {
        clearPiers = sills;
        var first = row[0];
        var last = row[row.Count - 1];
        var returns = runs.Where(r => r.Horizontal != sample.Horizontal && Included(r.Wall) &&
                r.Wall.GetTypeId() == sample.Wall.GetTypeId() && sides.ContainsKey(r.Wall.Id) &&
                Math.Min(Math.Abs(r.Min - boundary), Math.Abs(r.Max - boundary)) < FacadeDepth &&
                r.Max - r.Min < 2 * FacadeDepth)
            .Select(r => (Run: r, Left: sides[r.Wall.Id].Left.Station, Right: sides[r.Wall.Id].Right.Station,
                Tip: Math.Abs(r.Min - boundary) < Math.Abs(r.Max - boundary) ? r.Min : r.Max)).ToList();
        if (sills)
        {
            returns = returns.Where(p => OnFace(sides[p.Run.Wall.Id].Left, sample.Axis) &&
                OnFace(sides[p.Run.Wall.Id].Right, sample.Axis)).ToList();
            var cut = PlanLayout.SillPierReturns(returns.Select(p => (p.Left.Value, p.Right.Value, p.Tip)).ToList(),
                first.Value, last.Value, row[1].Value, row[row.Count - 2].Value, FacadeDepth);
            if (cut.Count == 0) return null;
            var chain = new List<Station> { first };
            // The left elevation also dimensions the near face of the first
            // return. Keep both faces so the next opening starts at its reveal.
            if (!sample.Horizontal) chain.Add(returns[cut[0]].Left);
            for (int i = 0; i < cut.Count; i += 2)
            {
                chain.Add(returns[cut[i]].Right);
                chain.Add(returns[cut[i + 1]].Left);
            }
            chain.Add(last);
            return chain;
        }
        var indices = PlanLayout.PierReturns(returns.Select(p => (p.Left.Value, p.Right.Value, p.Tip)).ToList(),
            first.Value, last.Value, FacadeDepth);
        if (indices.Count == 0) return null;
        var stations = new List<Station> { first };
        for (int i = 0; i < indices.Count; i += 2)
        {
            stations.Add(returns[indices[i]].Left);
            stations.Add(returns[indices[i + 1]].Right);
        }
        stations.Add(last);
        // A corner post can have a wider return than the field piers.
        // Take the inward-facing end of each solid corner at the cut.
        var recesses = new List<double>();
        foreach (bool low in new[] { true, false })
        {
            double edge = low ? first.Value : last.Value;
            int inward = low ? 1 : -1;
            var corner = runs.Where(r => r.Horizontal == sample.Horizontal &&
                    r.Wall.GetTypeId() == sample.Wall.GetTypeId() && byWall.ContainsKey(r.Wall.Id) &&
                    Math.Abs(r.Axis - boundary) < FacadeDepth &&
                    Math.Abs((low ? r.Min : r.Max) - edge) <= r.Wall.Width + Tolerance)
                .SelectMany(r => byWall[r.Wall.Id].Where(f => f.Horizontal == sample.Horizontal &&
                    OnFace(f, r.Axis) && (f.Station.Value - edge) * inward > r.Wall.Width + Tolerance &&
                    (f.Station.Value - edge) * inward <= FacadeDepth).Select(f => (r.Axis, f.Station)))
                .OrderByDescending(p => Math.Abs(p.Station.Value - edge)).FirstOrDefault();
            if (corner.Station == null) continue;
            var seam = corner.Station.Value;
            bool MeetsRow(Run r) => r.Min <= corner.Axis + Tolerance && r.Max >= corner.Axis - Tolerance;
            var folded = returns.FirstOrDefault(p => MeetsRow(p.Run) &&
                PlanLayout.WrapsCorner(edge, seam, p.Left.Value, p.Right.Value));
            var wrap = low ? folded.Right : folded.Left;
            if (wrap != null)
            {
                var outside = returns.Where(p => MeetsRow(p.Run)).Select(p => low ? p.Left : p.Right)
                    .FirstOrDefault(s => Math.Abs(s.Value - edge) <= Tolerance);
                if (outside != null) stations[low ? 0 : stations.Count - 1] = outside;
            }
            var end = wrap ?? corner.Station;
            if ((low ? stations[1].Value - end.Value : end.Value - stations[stations.Count - 2].Value) > Tolerance)
            {
                stations.Insert(low ? 1 : stations.Count - 1, end);
                if (wrap != null) recesses.Add(folded.Tip);
            }
        }
        if (recesses.Count == 2 && PlanLayout.SpanRecessedCorners(sample.Horizontal && sign < 0,
            recesses[0], recesses[1], returns[indices[0]].Tip, stations[2].Value - stations[0].Value,
            stations[stations.Count - 1].Value - stations[stations.Count - 3].Value))
        {
            stations.RemoveAt(stations.Count - 2);
            stations.RemoveAt(1);
            clearPiers = true;
        }
        return stations;
    }

    // Facade openings can be above the cut plane. Their side faces (or
    // family reference planes) remain valid witnesses at that elevation.
    private void FacadeOpening(Run run, int sign, WallOpening opening, List<WallFace> ends)
    {
        bool low = run.Horizontal;
        var jamb = low ? opening.Min : opening.Max;
        var limit = low ? run.Min : run.Max;
        var direction = low ? 1 : -1;
        var terminal = ends.Where(e => Math.Abs(e.Station.Value - limit) < Tolerance)
            .OrderByDescending(e => e.Face.Area).Select(e => e.Station).FirstOrDefault();
        // A continuous facade wall can cross several bays. Use the actual
        // inside face of the next column, never its centre grid line.
        var column = supports.Where(s => s.Horizontal == run.Horizontal && s.Normal * direction > 0 &&
                s.Low <= run.Axis + run.Wall.Width + Tolerance && s.High >= run.Axis - run.Wall.Width - Tolerance &&
                (jamb - s.Station.Value) * direction > Tolerance &&
                (s.Station.Value - limit) * direction >= -Tolerance)
            .OrderBy(s => Math.Abs(jamb - s.Station.Value)).FirstOrDefault();
        if (column != null && (terminal == null || (column.Station.Value - limit) * direction > Tolerance))
            terminal = column.Station;
        var label = $"Привязка фасадного отверстия · ID {opening.Instance.Id}";
        if (terminal == null || (jamb - terminal.Value) * direction <= Tolerance)
        {
            plan.Issues.Add(label + " · нет опорной грани.");
            return;
        }
        var axis = run.Axis - sign * (run.Wall.Width / 2 + Math.Min(Offset, 3 * plan.Paper));
        var edge = ends.FirstOrDefault(e => Math.Abs(e.Station.Value - jamb) <= Tolerance)?.Station;
        // Two perpendicular vents near a corner can compete for the same
        // inside lane. A vent hosted by the outer layer can face outward.
        OpeningRow(run, opening, jamb, [terminal], axis, label, opening.InLining ? null : edge,
            keepSide: !opening.InLining && !corridorCuts.Contains(run.Wall.Id));
    }

    private bool OpeningRow(Run run, WallOpening opening, double jamb, IReadOnlyList<Station> fixedPoints,
        double axis, string label, Station? edge, bool keepSide)
    {
        // A family witness follows edits to the opening. The reference type
        // alone does not identify which side it represents. Verify the actual
        // dimension in the subtransaction before accepting the plane.
        var candidates = new List<Station>();
        foreach (var type in new[] { FamilyInstanceReferenceType.Left, FamilyInstanceReferenceType.Right,
            FamilyInstanceReferenceType.WeakReference })
        {
            var refs = opening.Instance.GetReferences(type);
            if (refs != null) candidates.AddRange(refs.Select(r => new Station(jamb, r)));
        }
        if (edge != null) candidates.Add(edge);
        if (candidates.Count == 0) { plan.Issues.Add(label + " · нет грани проёма."); return false; }
        var before = plan.Issues.Count;
        var preferred = candidates.FirstOrDefault(c =>
            existing.Contains(Key(fixedPoints.Select(p => p.Reference).Concat([c.Reference]))));
        if (preferred != null) candidates = [preferred];
        foreach (var target in candidates)
        {
            plan.Issues.RemoveRange(before, plan.Issues.Count - before);
            if (Create(fixedPoints.Concat([target]), run.Horizontal, axis, label, run.Axis, keepSide)) return true;
        }
        return false;
    }
}
