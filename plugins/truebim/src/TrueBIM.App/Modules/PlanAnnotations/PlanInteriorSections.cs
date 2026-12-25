using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

public sealed partial class PlanLayout
{
    // Measure the overlap across the end wall, not just at its location
    // curve. A wall stopping at the corner of a pier can be off centre.
    public static bool ShaftBearing(double left, double right, double end, double first,
        double support, double normal, double low, double high)
    {
        const double tolerance = 0.5 / 304.8;
        return Math.Abs(support - end) <= tolerance && (first - support) * normal > tolerance &&
            Math.Min(high, right) - Math.Max(low, left) > tolerance;
    }

    // Coordinates here increase away from the exposed face of the sheet.
    // Reject overlapping walls and a stop inside the second partition.
    public static bool LinedBay(double sheet, double nearStart, double nearEnd,
        double farStart, double farEnd, double stop)
    {
        const double tolerance = 0.5 / 304.8;
        return nearStart > sheet + tolerance && nearEnd > nearStart + tolerance &&
            farStart > nearEnd + tolerance && farEnd > farStart + tolerance && stop > farEnd + tolerance;
    }
}

internal sealed partial class PlanDimensions
{
    // Reserve continuous sections before routing the leaders. The later
    // wall pass remains responsible for any thickness not placed here.
    private void InteriorSections(bool shafts)
    {
        if (settings.SelectionOnly || supports.Count == 0) return;
        var walls = runs.Where(r => sides.ContainsKey(r.Wall.Id) && mainWalls.Contains(r.Wall.Id)).ToList();
        var partitions = walls.Where(r => !perimeterWalls.Contains(r.Wall.Id)).ToList();
        if (shafts) ShaftSections(partitions, walls);
        else LinedSections(partitions, walls);
    }

    private static double RunEnd(Run r, int sign) => sign > 0 ? r.Max : r.Min;

    private WallFace OuterFace(Run r, int sign) =>
        sign > 0 ? sides[r.Wall.Id].Right : sides[r.Wall.Id].Left;

    private static bool Coincident(double a, double b) => Math.Abs(a - b) <= Tolerance;

    // Two long walls and several transverse webs define a bank of ducts.
    // Dimension its overall depth from the concrete that the end wall
    // actually meets. The short return beyond the webs closes the recess.
    private readonly List<Action> shaftCaps = [];
    private void ShaftSections(List<Run> partitions, List<Run> walls)
    {
        foreach (var front in partitions.Where(r => r.Max - r.Min > FacadeDepth &&
            !withOpenings.Contains(r.Wall.Id)))
        {
            var same = partitions.Where(r => r.Wall.GetTypeId() == front.Wall.GetTypeId()).ToList();
            var across = same.Where(r => r.Horizontal != front.Horizontal).ToList();
            foreach (var back in same.Where(r => r.Horizontal == front.Horizontal &&
                r.Axis > front.Axis + front.Wall.Width && r.Axis - front.Axis < FacadeDepth &&
                Coincident(r.Min, front.Min) && Coincident(r.Max, front.Max)))
            {
                var ribs = across.Where(r => Coincident(r.Min, front.Axis) && Coincident(r.Max, back.Axis) &&
                    r.Axis > front.Min && r.Axis < front.Max).ToList();
                if (ribs.Count < 2) continue;
                foreach (int side in new[] { -1, 1 })
                {
                    var edge = RunEnd(front, side);
                    var end = across.FirstOrDefault(r => Coincident(r.Axis, edge) &&
                        r.Min <= front.Axis + Tolerance && r.Max >= back.Axis - Tolerance);
                    if (end == null) continue;
                    var width = sides[end.Wall.Id];
                    foreach (int sign in new[] { 1, -1 })
                    {
                        var first = OuterFace(sign > 0 ? front : back, -sign);
                        var last = OuterFace(sign > 0 ? back : front, sign);
                        var datum = supports.FirstOrDefault(s => s.Horizontal != front.Horizontal &&
                            s.Normal * sign > 0 && PlanLayout.ShaftBearing(width.Left.Station.Value,
                                width.Right.Station.Value, RunEnd(end, -sign), first.Station.Value,
                                s.Station.Value, s.Normal, s.Low, s.High));
                        if (datum == null) continue;
                        var cap = same.Where(r => r.Horizontal == front.Horizontal &&
                                r.Max - r.Min < FacadeDepth && r.Min <= edge + Tolerance && r.Max >= edge - Tolerance &&
                                (r.Axis - last.Station.Value) * sign > Tolerance &&
                                (r.Axis - RunEnd(end, sign)) * sign <= Tolerance)
                            .OrderByDescending(r => r.Axis * sign).FirstOrDefault();
                        if (cap == null) continue;
                        var row = new List<Station> { datum.Station, first.Station, last.Station, OuterFace(cap, sign).Station };
                        var gap = ribs.Min(r => Math.Abs(edge - r.Axis));
                        // The other bays can be clear even when a symbol fills
                        // the first one. Stay on both real outer faces.
                        var span = front.Max - front.Min;
                        var count = Math.Min(160, Math.Max(32, (int)Math.Ceiling(span / (0.25 * plan.Paper))));
                        var sections = Enumerable.Range(1, count - 1).Select(i => front.Min + i * span / count)
                            .Concat(new[] { front.Min + 0.1 * plan.Paper, front.Max - 0.1 * plan.Paper })
                            .Where(x => OnFace(first, x) && OnFace(last, x)).ToList();
                        if (sections.Count == 0) continue;
                        var axis = edge - side * gap * 0.75;
                        var extended = row.ToList();
                        var toFacade = sections.ToList();
                        ExtendShaftSection(walls, front, end, side, sign, extended, toFacade);
                        var label = $"Габарит шахты от КР · стена {front.Wall.Id}";
                        // Keep a short section near the cap. A long extension
                        // from the far end of the bank cuts across the shelves
                        // of openings in the opposite return.
                        var limit = 0.8 * span;
                        sections.RemoveAll(x => Math.Abs(x - edge) > limit);
                        var full = extended.Count > row.Count && toFacade.Count > 0 &&
                            TrySection(extended, !front.Horizontal, axis, label, toFacade);
                        if (!full && (sections.Count == 0 ||
                            !Create(row, !front.Horizontal, axis, label, axis, sections: sections, fixedSection: true))) continue;
                        // The long section measures depth only. Its end wall
                        // still needs the transverse thickness at the jamb.
                        var far = sign > 0 ? back : front;
                        shaftCaps.Add(() => ShaftCap(walls, end, cap, far, side, sign));
                    }
                }
            }
        }
    }

    // Close the projecting compartment across its two actual outside
    // faces. A partition continuing the end of the cap can add a step.
    private void ShaftCap(List<Run> walls, Run end, Run cap, Run back, int side, int sign)
    {
        var jamb = walls.Where(r => r.Horizontal == end.Horizontal && r.Wall.GetTypeId() == end.Wall.GetTypeId() &&
                Coincident(RunEnd(r, -sign), back.Axis) &&
                Coincident(r.Axis, RunEnd(cap, -side)) && Coincident(RunEnd(r, sign), cap.Axis))
            .FirstOrDefault();
        if (jamb == null) return;
        // A shelf can preclude the long tie to the frame. The solid
        // part of the end wall still gives its own thickness.
        var left = OuterFace(end, side);
        var inside = OuterFace(end, -side);
        if (!measuredWalls.Contains(end.Wall.Id))
        {
            var low = RunEnd(end, -sign);
            var positions = Enumerable.Range(1, 39).Select(i => low + sign * i * (end.Max - end.Min) / 40)
                .Where(x => OnFace(left, x) && OnFace(inside, x)).ToList();
            var pair = new[] { left.Station, inside.Station };
            var title = $"Толщина торца шахты · стена {end.Wall.Id}";
            var edge = RunEnd(end, sign);
            if (positions.Count > 0 && TrySection(pair, cap.Horizontal, positions[0], title, positions) ||
                withOpenings.Contains(end.Wall.Id) && OnFace(left, edge) && OnFace(inside, edge) &&
                Create(pair, cap.Horizontal, edge + sign * 6 * plan.Paper, title, edge, keepSide: true))
                measuredWalls.Add(end.Wall.Id);
        }
        var right = OuterFace(jamb, -side);
        var stop = OuterFace(back, sign).Station.Value;
        var length = (OuterFace(cap, -sign).Station.Value - stop) * sign;
        if (length <= Tolerance) return;
        var sections = Enumerable.Range(1, 39).Select(i => stop + sign * i * length / 40)
            .Where(x => OnFace(left, x) && OnFace(right, x)).ToList();
        if (sections.Count == 0) return;
        var join = OuterFace(cap, sign).Station.Value;
        var step = RunEnd(cap, side);
        var beyond = walls.Where(r => r.Horizontal == end.Horizontal && r.Wall.Id != end.Wall.Id &&
                Coincident(RunEnd(r, -sign), join))
            .Select(r => OuterFace(r, side))
            .Where(f => Coincident(f.Station.Value, step) && (step - left.Station.Value) * side > Tolerance)
            .ToList();
        var axis = stop + sign * length * 0.4;
        var label = $"Ширина торца шахты · стена {end.Wall.Id}";
        if (beyond.Count == 1 && TrySection([beyond[0].Station, left.Station, right.Station],
            cap.Horizontal, axis, label, sections)) return;
        TrySection([left.Station, right.Station], cap.Horizontal, axis, label, sections);
    }

    // Continue the bank to a solid facade infill when the
    // projecting compartment has a single identifiable end plate.
    private void ExtendShaftSection(List<Run> walls, Run front, Run end, int side, int sign,
        List<Station> row, List<double> sections)
    {
        var opposite = RunEnd(front, -side);
        var capValue = row.Last().Value;
        // A thin end plate may terminate a few millimetres short of
        // the adjacent wall axis. Test its physical end face instead.
        var plates = walls.Where(r => r.Horizontal == front.Horizontal && r.Wall.Width < front.Wall.Width &&
            r.Max - r.Min < FacadeDepth && (r.Axis - capValue) * sign > Tolerance &&
            (r.Axis - capValue) * sign < FacadeDepth && byWall[r.Wall.Id].Any(f =>
                f.Horizontal == front.Horizontal && Coincident(f.Station.Value, opposite) && OnFace(f, r.Axis)))
            .Select(r => OuterFace(r, sign).Station).ToList();
        if (plates.Count != 1) return;
        var tip = plates[0];
        var limit = RunEnd(end, sign);
        if ((limit - tip.Value) * sign <= Tolerance)
        {
            var other = walls.FirstOrDefault(r => r.Horizontal != front.Horizontal &&
                Coincident(OuterFace(r, side).Station.Value, opposite) &&
                (RunEnd(r, sign) - tip.Value) * sign > Tolerance &&
                OnFace(OuterFace(r, side), front.Axis + sign * front.Wall.Width));
            if (other == null) return;
            var facade = walls.Where(r => r.Horizontal == front.Horizontal && perimeterWalls.Contains(r.Wall.Id))
                .Select(r => OuterFace(r, -sign).Station.Value)
                .Where(x => (x - tip.Value) * sign > Tolerance && Math.Abs(x - RunEnd(other, sign)) < FacadeDepth)
                .OrderBy(x => (x - tip.Value) * sign).ToList();
            if (facade.Count == 0 || facade.Any(x => Coincident(x, RunEnd(other, sign)))) return;
            // Leave the remaining bays free for the slab opening shelves.
            sections.RemoveAll(x => Math.Abs(x - RunEnd(front, side)) > 0.2 * (front.Max - front.Min));
            if (ShaftSill(!front.Horizontal, sign, tip.Value, facade[0], sections) is not { } sill) return;
            row.Add(tip);
            row.Add(sill);
            return;
        }
        // A window bay can contain more than one coplanar wall. Start
        // with the panel over the bearing end, not the adjacent spandrel.
        var edge = RunEnd(front, side);
        var infill = walls.Where(r => r.Horizontal == front.Horizontal && perimeterWalls.Contains(r.Wall.Id) &&
                Coincident(OuterFace(r, -sign).Station.Value, limit))
            .OrderBy(r => Math.Max(0, Math.Max(r.Min - edge, edge - r.Max)))
            .Select(r => OuterFace(r, -sign)).FirstOrDefault(f => sections.Any(x => OnFace(f, x)));
        if (infill == null) return;
        sections.RemoveAll(x => !OnFace(infill, x) || Math.Abs(x - edge) > 0.8 * (front.Max - front.Min));
        row.Add(tip);
        row.Add(infill.Station);
    }

    // Keep the instance reference from the original symbol geometry.
    // A copy transformed into project coordinates is not a dimension datum.
    private Station? ShaftSill(bool horizontal, int sign, double value,
        double limit, List<double> sections)
    {
        var candidates = new List<(Station Stop, double Min, double Max)>();
        foreach (var item in plan.Visible.OfType<FamilyInstance>().Where(f =>
            PlanContext.CategoryOf(f) == BuiltInCategory.OST_Windows &&
            PlanLayout.MatchesFilter(f.Symbol.FamilyName, "подокон")))
        {
            if (item.get_BoundingBox(null) is not { } box ||
                box.Max.Z < View.GenLevel.ProjectElevation - Tolerance || box.Min.Z > cutHeight) continue;
            using var options = new Options { ComputeReferences = true };
            if (item.get_Geometry(options) is not { } geometry) continue;
            foreach (var instance in geometry.OfType<GeometryInstance>())
            foreach (var body in instance.GetSymbolGeometry().OfType<Solid>())
            foreach (var face in body.Faces.OfType<PlanarFace>())
            {
                var tr = instance.Transform;
                if (face.Reference == null ||
                    Along(plan.Project(tr.OfVector(face.FaceNormal)), horizontal) * sign > -0.999999) continue;
                var stop = Along(plan.Project(tr.OfPoint(face.Origin)), horizontal);
                if ((stop - value) * sign <= Tolerance || (limit - stop) * sign < -Tolerance) continue;
                var pts = face.Triangulate().Vertices.Select(p =>
                    Across(plan.Project(tr.OfPoint(p)), horizontal)).ToList();
                if (pts.Count == 0) continue;
                var min = pts.Min();
                var max = pts.Max();
                if (sections.Any(x => x > min && x < max))
                    candidates.Add((new Station(stop, face.Reference), min, max));
            }
        }
        if (candidates.Count != 1) return null;
        var found = candidates[0];
        sections.RemoveAll(x => x <= found.Min || x >= found.Max);
        return found.Stop;
    }

    // Follow the exposed face of a sheet beside the shaft, picking
    // up its fold if present. Both partitions must start on the same line
    // and a real end face must close the bay at the perimeter.
    private void LinedSections(List<Run> partitions, List<Run> walls)
    {
        var sheets = runs.Where(r => sides.ContainsKey(r.Wall.Id) &&
            PlanLayout.IsSheetFacing(r.Wall.Name, r.Wall.Width * 304.8)).ToList();
        foreach (var sheet in sheets)
        foreach (int side in new[] { -1, 1 })
        {
            var edge = RunEnd(sheet, side);
            var aligned = partitions.Where(r => r.Horizontal == sheet.Horizontal &&
                Coincident(RunEnd(r, side), edge) && r.Max - r.Min >= sheet.Max - sheet.Min).ToList();
            if (aligned.Count != 2) continue;
            var near = aligned.OrderBy(r => Math.Abs(r.Axis - sheet.Axis)).First();
            var far = aligned.Single(r => r != near);
            var sign = Math.Sign(near.Axis - sheet.Axis);
            if (sign == 0 || Math.Abs(near.Axis - sheet.Axis) > FacadeDepth ||
                (far.Axis - near.Axis) * sign <= FacadeDepth || far.Wall.Width >= near.Wall.Width) continue;
            var cap = partitions.FirstOrDefault(r => r.Horizontal != sheet.Horizontal &&
                Coincident(OuterFace(r, -side).Station.Value, edge) && (RunEnd(r, -sign) - far.Axis) * sign > Tolerance &&
                walls.Any(w => w.Horizontal == sheet.Horizontal && perimeterWalls.Contains(w.Wall.Id) &&
                    Math.Abs(w.Axis - RunEnd(r, sign)) < FacadeDepth && w.Min < sheet.Max && w.Max > sheet.Min));
            if (cap == null) continue;
            var stop = byWall[cap.Wall.Id].FirstOrDefault(f => f.Horizontal != sheet.Horizontal &&
                Coincident(f.Station.Value, RunEnd(cap, sign)) && OnFace(f, cap.Axis));
            if (stop == null) continue;
            if (!PlanLayout.LinedBay(OuterFace(sheet, -sign).Station.Value * sign,
                OuterFace(near, -sign).Station.Value * sign, OuterFace(near, sign).Station.Value * sign,
                OuterFace(far, -sign).Station.Value * sign, OuterFace(far, sign).Station.Value * sign,
                stop.Station.Value * sign)) continue;
            var row = new List<Station> { OuterFace(sheet, -sign).Station };
            var bend = sheets.FirstOrDefault(r => r.Horizontal != sheet.Horizontal &&
                Coincident(r.Axis, RunEnd(sheet, -side)) && Coincident(RunEnd(r, sign), sheet.Axis));
            if (bend != null)
            {
                var lip = sheets.FirstOrDefault(r => r.Horizontal == sheet.Horizontal &&
                    Coincident(RunEnd(r, side), bend.Axis) && (Coincident(r.Axis, RunEnd(bend, -sign)) ||
                        Coincident(OuterFace(r, -sign).Station.Value, RunEnd(bend, -sign))));
                if (lip != null) row.Insert(0, OuterFace(lip, -sign).Station);
            }
            var cuts = aligned.SelectMany(r => new[] { OuterFace(r, -1), OuterFace(r, 1) }).ToList();
            row.AddRange(cuts.Select(f => f.Station));
            row.Add(stop.Station);
            bool Clear(double x) => cuts.All(f => OnFace(f, x)) &&
                !supports.Any(s => s.Horizontal != sheet.Horizontal && x > s.Low && x < s.High &&
                    (s.Station.Value - near.Axis) * sign > 0 && (stop.Station.Value - s.Station.Value) * sign > 0) &&
                !partitions.Any(r => r.Horizontal == sheet.Horizontal && r != near && r != far &&
                    x > r.Min && x < r.Max && (r.Axis - sheet.Axis) * sign > 0 &&
                    (stop.Station.Value - r.Axis) * sign > 0);
            var sections = Enumerable.Range(1, 39).Select(i => sheet.Min + (sheet.Max - sheet.Min) * i / 40)
                .Where(Clear).ToList();
            if (sections.Count == 0) continue;
            var axis = edge - side * (sheet.Max - sheet.Min) * 0.75;
            var label = $"Зашивка и перегородки · стена {sheet.Wall.Id}";
            // A number at the facade or at the fold can obstruct every
            // long line. Retain the common section through both partitions.
            var recess = row.Skip(row.Count - 6).ToList();
            bool placed = TrySection(row, !sheet.Horizontal, axis, label, sections) ||
                row.Count > recess.Count && TrySection(recess, !sheet.Horizontal, axis, label, sections) ||
                TrySection(recess.Take(5), !sheet.Horizontal, axis, label, sections);
            if (!placed)
            {
                // Beyond the short fold the longer walls still overlap.
                // Keep both thicknesses on the same line and give the
                // recess a separate tie where its own face is available.
                var start = Math.Max(near.Min, far.Min);
                var length = Math.Min(near.Max, far.Max) - start;
                var count = Math.Min(160, Math.Max(40, (int)Math.Ceiling(length / (0.25 * plan.Paper))));
                var span = Enumerable.Range(1, count - 1).Select(i => start + length * i / count)
                    .Where(Clear).Concat(sections).Distinct().ToList();
                if (row.Count > recess.Count && TrySection(row, !sheet.Horizontal, axis, label, span))
                {
                    foreach (var r in aligned) measuredWalls.Add(r.Wall.Id);
                    continue;
                }
                if (!TrySection(recess.Skip(1), !sheet.Horizontal, axis,
                    $"Перегородки до фасада · стена {near.Wall.Id}", span) &&
                    !Create(recess.Skip(1).Take(4), !sheet.Horizontal, axis,
                        $"Сечение перегородок · стена {near.Wall.Id}", axis, sections: span, fixedSection: true)) continue;
                TrySection([OuterFace(sheet, -sign).Station, OuterFace(near, -sign).Station],
                    !sheet.Horizontal, axis, $"Зашивка до перегородки · стена {sheet.Wall.Id}", sections);
            }
            foreach (var r in aligned) measuredWalls.Add(r.Wall.Id);
        }
    }

    private bool TrySection(IEnumerable<Station> row, bool horizontal, double axis, string label, List<double> sections)
    {
        int before = plan.Issues.Count;
        if (Create(row, horizontal, axis, label, axis, sections: sections, fixedSection: true)) return true;
        plan.Issues.RemoveRange(before, plan.Issues.Count - before);
        return false;
    }
}
