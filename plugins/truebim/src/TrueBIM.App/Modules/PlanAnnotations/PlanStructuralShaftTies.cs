using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    // Work in the row's coordinates. The infill must meet both the outside
    // of the shaft and the near face of the concrete within its actual span.
    public static bool ShaftBridge(PlanBox infill, double outside, double front,
        double support, double normal, double low, double high)
    {
        const double tolerance = 0.5 / 304.8;
        if ((outside - support) * normal <= tolerance ||
            front < infill.Bottom - tolerance || front > infill.Top + tolerance ||
            Math.Min(high, infill.Top) - Math.Max(low, infill.Bottom) <= tolerance) return false;
        return Math.Abs(infill.Left - Math.Min(outside, support)) <= tolerance &&
            Math.Abs(infill.Right - Math.Max(outside, support)) <= tolerance;
    }

    // The step belongs to this shaft only if it starts just outside the
    // masonry and the adjoining edge continues all the way to the core.
    public static bool ShaftFloorStep(double outside, double thickness, double core,
        double low, double high, double frontLow, double frontHigh)
    {
        const double tolerance = 0.5 / 304.8;
        var joint = core > outside ? frontLow : frontHigh;
        var gap = (outside - joint) * Math.Sign(core - outside);
        return Math.Abs(core - outside) > tolerance && gap >= -tolerance && gap <= thickness + tolerance &&
            FloorStep(joint, core, low, high, frontLow, frontHigh);
    }
}

internal sealed partial class PlanDimensions
{
    // A divided masonry shaft can be connected to the core by a lighter
    // infill. Measure the envelope and the infill in one row. The closest
    // support on the other side of the shaft may only bound a narrow void.
    private void StructuralShaftTies()
    {
        if (settings.SelectionOnly || supports.Count == 0) return;
        var local = runs.Where(r => sides.ContainsKey(r.Wall.Id) && !perimeterWalls.Contains(r.Wall.Id) &&
            r.Max - r.Min <= 2 * FacadeDepth).ToList();
        var caps = local.Where(r => mainWalls.Contains(r.Wall.Id) && !withOpenings.Contains(r.Wall.Id)).ToList();
        var walls = caps.ToLookup(r => (r.Wall.GetTypeId(), r.Horizontal));
        foreach (var cap in caps)
        {
            var type = cap.Wall.GetTypeId();
            var profile = walls[(type, !cap.Horizontal)].Where(r => r.Axis >= cap.Min - Tolerance &&
                r.Axis <= cap.Max + Tolerance && (Coincident(r.Min, cap.Axis) || Coincident(r.Max, cap.Axis)))
                .OrderBy(r => r.Axis).ToList();
            if (profile.Count < 2) continue;
            var first = profile.First();
            var last = profile.Last();
            if (!Coincident(first.Axis, cap.Min) || !Coincident(last.Axis, cap.Max) ||
                !Coincident(first.Min, last.Min) || !Coincident(first.Max, last.Max) ||
                first.Max - first.Min > FacadeDepth || last.Axis - first.Axis <= cap.Wall.Width + Tolerance) continue;

            var dir = Coincident(first.Min, cap.Axis) ? 1 : -1;
            var far = RunEnd(first, dir);
            var bars = walls[(type, cap.Horizontal)].Where(r =>
                Coincident(r.Min, cap.Min) && Coincident(r.Max, cap.Max)).ToList();
            var back = bars.FirstOrDefault(r => Coincident(r.Axis, far));
            bool divided = back != null
                ? bars.Any(r => r.Axis > first.Min + Tolerance && r.Axis < first.Max - Tolerance)
                : profile.Any(r => r.Axis > cap.Min + Tolerance && r.Axis < cap.Max - Tolerance &&
                    Coincident(r.Min, first.Min) && Coincident(r.Max, first.Max));
            if (!divided) continue;

            var left = sides[first.Wall.Id].Left;
            var right = sides[last.Wall.Id].Right;
            var middle = (first.Min + first.Max) / 2;
            if (!OnFace(left, middle) || !OnFace(right, middle)) continue;
            var front = OuterFace(cap, -dir).Station.Value;
            var contacts = (from r in local
                            where r.Horizontal == cap.Horizontal &&
                                (Coincident(r.Max, left.Station.Value) || Coincident(r.Min, right.Station.Value)) &&
                                r.Wall.Width < cap.Wall.Width - Tolerance &&
                                (mainWalls.Contains(r.Wall.Id) || PlanLayout.IsSheetFacing(r.Wall.Name, r.Wall.Width * 304.8))
                            let pair = sides[r.Wall.Id]
                            let band = new PlanBox(r.Min, pair.Left.Station.Value, r.Max, pair.Right.Station.Value)
                            where band.Bottom <= front + Tolerance && band.Top >= front - Tolerance
                            from s in supports
                            where s.Horizontal == cap.Horizontal && PlanLayout.ShaftBridge(band,
                                s.Normal > 0 ? left.Station.Value : right.Station.Value, front,
                                s.Station.Value, s.Normal, s.Low, s.High)
                            select (Infill: r, Support: s)).Take(2).ToList();
            if (contacts.Count != 1) continue;
            var (infill, support) = contacts[0];
            var row = new List<Station> { left.Station, right.Station, support.Station };
            var outside = support.Normal > 0 ? right : left;
            if (back == null)
            {
                var fold = ShaftEndFold(local, infill, outside, far, support.Normal > 0);
                if (fold == null) continue;
                row.Add(fold);
            }
            if (ShaftWidth(row, cap, infill, front, far, dir, back != null))
            {
                measuredWalls.Add(first.Wall.Id);
                measuredWalls.Add(last.Wall.Id);
            }
            if (back != null) ShaftDepth(cap, back, infill, support, dir, outside);
        }
    }

    // At a step in the corridor floor, the edge beside the shaft gives the
    // setback. Follow that same floor to the front of the infill and use
    // both outside faces of the masonry enclosure for its overall depth.
    private void ShaftDepth(Run cap, Run back, Run infill, Support support, int dir, WallFace outside)
    {
        var front = OuterFace(cap, -dir).Station;
        var end = OuterFace(back, dir).Station;
        if (!Coincident(OuterFace(infill, -dir).Station.Value, front.Value)) return;
        var horizontal = !cap.Horizontal;
        var side = outside.Station.Value;
        var corner = horizontal ? new PlanPoint(front.Value, side) : new PlanPoint(side, front.Value);
        var contact = PlanBox.Around(corner, 2 * Tolerance, 2 * Tolerance);
        var width = cap.Wall.Width;
        var step = new List<Station>();
        using var options = new Options { ComputeReferences = true };
        foreach (var floor in plan.Visible.OfType<Floor>().Where(f => f.LevelId == View.GenLevel.Id))
        {
            if (plan.Bounds(floor) is { } bounds && !bounds.Intersects(contact)) continue;
            var geometry = floor.get_Geometry(options);
            if (geometry == null) continue;
            var edges = new List<(Station Station, double Low, double High)>();
            foreach (var solid in geometry.OfType<Solid>())
            foreach (var face in solid.Faces.OfType<PlanarFace>())
            {
                if (face.Reference == null || Along(plan.Project(face.FaceNormal), horizontal) * dir < 0.999999) continue;
                var value = Along(plan.Project(face.Origin), horizontal);
                var gap = (front.Value - value) * dir;
                if (gap < -Tolerance || gap > Math.Abs(end.Value - front.Value)) continue;
                var vertices = face.Triangulate().Vertices;
                if (vertices.Count == 0 || Math.Abs(vertices.Max(p => p.Z) - View.GenLevel.ProjectElevation) > Tolerance)
                    continue;
                var points = vertices.Select(p => Across(plan.Project(p), horizontal)).ToList();
                edges.Add((new Station(value, face.Reference), points.Min(), points.Max()));
            }
            foreach (var edge in edges.Where(e => Coincident(e.Station.Value, front.Value)))
            {
                step.AddRange(edges.Where(e => (front.Value - e.Station.Value) * dir > Tolerance &&
                    PlanLayout.ShaftFloorStep(side, width, support.Station.Value, e.Low, e.High, edge.Low, edge.High))
                    .Select(e => e.Station));
                if (step.Count > 1) return;
            }
        }
        if (step.Count != 1) return;
        var label = $"Глубина шахты от уступа пола · стена {cap.Wall.Id}";
        var row = new List<Station> { step[0], front, end };
        var axis = side + Math.Sign(support.Normal) * 2 * plan.Paper;
        int before = plan.Issues.Count;
        if (!Create(row, horizontal, axis, label, side, fixedSection: true))
        {
            plan.Issues.RemoveRange(before, plan.Issues.Count - before);
            if (!Create(row, horizontal, (infill.Min + infill.Max) / 2, label,
                support.Normal > 0 ? infill.Max : infill.Min, keepSide: true)) return;
        }
        measuredWalls.Add(cap.Wall.Id);
        measuredWalls.Add(back.Wall.Id);
    }

    // At the approach to a shaft the main room section can cross the
    // dimension. Permit a clear crossing in the middle of both lines,
    // keeping the actual extensions, ticks, texts and leaders reserved.
    private bool ShaftWidth(List<Station> row, Run cap, Run infill, double front, double far, int dir, bool closed)
    {
        var label = $"Шахта и зашивка до КР · стена {cap.Wall.Id}";
        if (closed)
        {
            // Use the exposed face when the slab opening spans the entire shaft.
            int before = plan.Issues.Count;
            if (Create(row, cap.Horizontal, front - dir * 0.5 * plan.Paper, label, front, fixedSection: true))
                return true;
            plan.Issues.RemoveRange(before, plan.Issues.Count - before);
            return Create(row, cap.Horizontal, far + dir * 3 * plan.Paper, label, far, keepSide: true);
        }

        // The fold starts at the back of the sheet. Account for the style's
        // real gap, less the half millimetre already allowed by DimensionLane.
        var edge = OuterFace(infill, dir).Station.Value;
        var style = settings.DimensionType ??
            Doc.GetElement(Doc.GetDefaultElementTypeId(ElementTypeGroup.LinearDimensionType)) as DimensionType;
        if (style?.get_Parameter(BuiltInParameter.DIM_WITNS_LINE_CNTRL)?.AsInteger() == 0 &&
            style.get_Parameter(BuiltInParameter.WITNS_LINE_GAP_TO_ELT)?.AsDouble() is double gap)
            edge -= dir * Math.Max(0, Math.Min(3 * plan.Paper, gap * View.Scale) - 0.5 * plan.Paper);
        foreach (var shift in new[] { 5, 4, 4.5, 5.5 })
        {
            int before = plan.Issues.Count;
            if (Create(row, cap.Horizontal, front - dir * shift * plan.Paper, label, edge,
                fixedSection: true)) return true;
            plan.Issues.RemoveRange(before, plan.Issues.Count - before);
        }
        return Create(row, cap.Horizontal, front - dir * 4 * plan.Paper, label, front, keepSide: true);
    }

    // Opposite the concrete, a second sheet turns back to the same wall
    // as the ribs. Use its outside face, never the centre of the fold.
    private Station? ShaftEndFold(List<Run> local, Run infill, WallFace outside, double far, bool right)
    {
        if (!PlanLayout.IsSheetFacing(infill.Wall.Name, infill.Wall.Width * 304.8)) return null;
        var sheets = local.Where(r => r.Wall.GetTypeId() == infill.Wall.GetTypeId()).ToList();
        var folds = (from sheet in sheets
                     where sheet.Horizontal == infill.Horizontal && Math.Abs(sheet.Axis - infill.Axis) < Tolerance &&
                         Math.Abs((right ? sheet.Min : sheet.Max) - outside.Station.Value) < Tolerance
                     from fold in sheets
                     where fold.Horizontal != sheet.Horizontal &&
                         Math.Abs(fold.Axis - (right ? sheet.Max : sheet.Min)) < Tolerance &&
                         Math.Abs(fold.Min - Math.Min(sheet.Axis, far)) < Tolerance &&
                         Math.Abs(fold.Max - Math.Max(sheet.Axis, far)) < Tolerance
                     let pair = sides[fold.Wall.Id]
                     select (right ? pair.Right : pair.Left).Station).Take(2).ToList();
        return folds.Count == 1 ? folds[0] : null;
    }
}
