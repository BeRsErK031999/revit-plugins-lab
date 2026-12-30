using Autodesk.Revit.DB;
using Autodesk.Revit.UI.Selection;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed record ChainInput(PlanPoint Start, PlanPoint End, PlanPoint Line)
{
    public static ChainInput Pick(PlanContext plan, Selection selection) => new(
        plan.Project(selection.PickPoint("Начало прохода через стены")),
        plan.Project(selection.PickPoint("Конец прохода. Направление по ближайшей оси вида")),
        plan.Project(selection.PickPoint("Положение размерной линии")));
}

internal sealed partial class PlanDimensions(PlanContext plan, PlanSettings settings)
{
    private const double Tolerance = 0.5 / 304.8;
    private readonly HashSet<string> existing = new();
    private readonly PlanCrossMeasurements measuredSpans = new();
    private readonly PlanCrossMeasurements joinedOpenings = new();
    private readonly PlanCrossMeasurements joinedPiers = new();
    private readonly HashSet<string> pierDepths = new();
    private readonly List<WallFace> faces = [];
    private readonly List<Run> runs = [];
    private readonly HashSet<ElementId> perimeterWalls = [];
    private Document Doc => plan.Document;
    private ViewPlan View => plan.View;
    private double FacadeOffset => settings.Offset * plan.Paper;
    private double Offset => Math.Min(FacadeOffset, 10 * plan.Paper);
    private double Step => settings.Spacing * plan.Paper;
    // Façade membership is geometry, not the paper offset of the first row.
    private double FacadeDepth => 1000 / 304.8;
    private double cutHeight;
    private bool checkShelves;

    private sealed record Station(double Value, Reference Reference, Reference? Preferred = null);
    private sealed record WallFace(ElementId Wall, bool Horizontal, Station Station, PlanarFace Face);
    private sealed record Run(Wall Wall, bool Horizontal, double Axis, double Min, double Max);

    public void Place(ChainInput? pick, Action? beforeSections = null)
    {
        if (retryLabels == null) checkShelves = beforeSections != null;
        if (!settings.Grids && !settings.WallChains && pick == null && !settings.RepeatDimensions) return;
        foreach (var dimension in plan.Dimensions)
        {
            if (dimension is SpotDimension || dimension.Curve is not Line) continue;
            var refs = dimension.References.Cast<Reference>().ToList();
            if (refs.Count >= 2) existing.Add(Key(refs));
            if (settings.WallChains && !settings.RepeatDimensions && refs.Count >= 2)
                ReadMeasuredSpans(dimension, refs);
        }
        if (settings.RepeatDimensions && settings.Sample != null)
        {
            Repeat(settings.Sample);
            return;
        }
        using var range = View.GetViewRange();
        var level = Doc.GetElement(range.GetLevelId(PlanViewPlane.CutPlane)) as Level ?? View.GenLevel;
        cutHeight = level.ProjectElevation + range.GetOffset(PlanViewPlane.CutPlane);
        ReadWalls(settings.WallChains || pick != null);
        if (pick != null) PickedChain(pick);
        if (settings.WallChains)
        {
#if REVIT2022_OR_GREATER
            PlanOpeningGraphics.ReadSlabSymbols(plan);
#endif
            IndexWalls();
            IndexSillDoors();
            IndexOpeningBays();
            TiePenetrations(shaftRows: true);
        }
        foreach (var horizontal in new[] { true, false })
        {
            var bounds = runs.SelectMany(r => r.Horizontal == horizontal
                ? new[] { r.Axis - r.Wall.Width / 2, r.Axis + r.Wall.Width / 2 }
                : new[] { r.Min, r.Max }).ToList();
            if (bounds.Count == 0)
            {
                var points = plan.Visible.OfType<Grid>().Select(g => g.Curve).OfType<Line>()
                    .SelectMany(l => new[] { l.GetEndPoint(0), l.GetEndPoint(1) });
                bounds.AddRange(points.Select(p => Across(plan.Project(p), horizontal)));
            }
            if (bounds.Count == 0) continue;
            double low = bounds.Min(), high = bounds.Max();
            PlanDimensionLayout.Prepare(plan, horizontal, low, high, FacadeOffset, Step, settings.Grids, settings.WallChains);
            if (settings.WallChains)
            {
                WallChains(horizontal, low, high);
                ContinuousCorridors(horizontal);
            }
            if (settings.Grids) GridChains(horizontal, low);
        }
        if (settings.WallChains)
        {
            ThroughRooms(true);
            ThroughRooms(false);
            foreach (var draw in corridorRows) draw();
            foreach (var draw in corridorOpenings) draw();
            ClosedShafts();
            PairedPartitions();
            foreach (var approach in corridorApproaches) approach();
            ReturnDepths(atCorridorEnd: false);
            ReturnPanels();
            StructuralShaftTies();
            InteriorSections(shafts: true);
            foreach (var draw in afterSillSections) draw();
            TiePenetrations(shaftRows: false);
            InteriorSections(shafts: false);
            RecessSections();
            ShaftReturns(shortFolds: true);
            if (corridorEnds.Count > 0)
            {
                DrawCorridorEnds();
                ReturnDepths(atCorridorEnd: true);
            }
            foreach (var draw in corridorPiers) draw();
            if (corridorPiers.Count > 0) CrossWalls(firstPass: false, early: true);
            SheetDepths();
            SillReturns();
            if (openingBays.Count > 0)
            {
                CrossWalls(firstPass: true, atLining: true);
                ShaftReturns(shortFolds: false, atLining: true);
            }
            beforeSections?.Invoke();
            foreach (var draw in localTies) draw();
            InteriorInsulation();
            CrossWalls(firstPass: true);
            CrossWalls(firstPass: false);
            ShaftReturns(shortFolds: false);
            foreach (var draw in shaftCaps) draw();
        }
    }

    private void ReadMeasuredSpans(Dimension dimension, List<Reference> refs)
    {
        try
        {
            var line = (Line)dimension.Curve;
            bool horizontal = Math.Abs(line.Direction.DotProduct(View.RightDirection)) > 0.999999;
            if (!horizontal && Math.Abs(line.Direction.DotProduct(View.UpDirection)) < 0.999999) return;
            if (line.Direction.DotProduct(horizontal ? View.RightDirection : View.UpDirection) < 0) refs.Reverse();
            // Read the return from either end. The door can be on the left.
            bool Joined(int start, int step) =>
                refs[start].ElementId == refs[start + step * 3].ElementId &&
                refs[start].ElementId == refs[start + step * 4].ElementId &&
                refs[start + step].ElementId == refs[start + step * 2].ElementId &&
                refs[start].ElementId != refs[start + step].ElementId;
            bool joined = refs.Count == 5 && (Joined(0, 1) || Joined(4, -1));
            bool piers = refs.Count >= 6 && PlanCrossMeasurements.IsPierChain(refs.Select(r => r.ElementId).ToArray());
            // The outside depth and the wall width must belong to the
            // same chain. Record each original three-face row as a unit.
            if (piers && dimension.NumberOfSegments == refs.Count - 1)
                for (int i = 0; i + 2 < refs.Count; i++)
                    pierDepths.Add(Key([refs[i], refs[i + 1], refs[i + 2]]));
            void Read(int i, XYZ origin, double? value)
            {
                if (value is not double width || width <= Tolerance) return;
                var middle = Along(plan.Project(origin), horizontal);
                measuredSpans.Add(horizontal, Key([refs[i], refs[i + 1]]), middle - width / 2, middle + width / 2);
                if (piers)
                    joinedPiers.Add(horizontal, Key([refs[i], refs[i + 1]]), middle - width / 2, middle + width / 2);
                if (joined)
                    joinedOpenings.Add(horizontal, Key([refs[i], refs[i + 1]]), middle - width / 2, middle + width / 2);
            }
            if (refs.Count == 2 && dimension.NumberOfSegments == 0) Read(0, dimension.Origin, dimension.Value);
            else if (dimension.NumberOfSegments == refs.Count - 1)
            {
                int i = 0;
                foreach (var segment in dimension.Segments.Cast<DimensionSegment>()
                             .OrderBy(s => Along(plan.Project(s.Origin), horizontal)))
                    Read(i++, segment.Origin, segment.Value);
            }
        }
        catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
    }

    private void Repeat(ViewPlan source)
    {
        PlanDetails? details = null;
        if (settings.Details)
        {
            details = new PlanDetails(plan, source);
            details.Transfer(settings.Revisions);
        }
        var originals = new FilteredElementCollector(Doc, source.Id).OfClass(typeof(Dimension))
            .Cast<Dimension>().Where(d => d is not SpotDimension && d.Curve is Line && d.References.Size >= 2).ToList();
        if (originals.Count == 0)
        {
            plan.Issues.Add("На образце нет линейных размеров с привязками.");
            return;
        }
        var pending = new List<Dimension>();
        PlanDetails? previous = null;
        foreach (var original in originals)
        {
            var refs = original.References.Cast<Reference>().ToList();
            if (existing.Contains(Key(refs))) { plan.Existing++; continue; }
            var hosts = refs.Select(r => Doc.GetElement(r.ElementId)).ToList();
            if (details == null && existing.Count > 0 && hosts.Any(e => e?.ViewSpecific == true))
            {
                if (previous == null)
                {
                    previous = new PlanDetails(plan, source);
                    previous.MatchExisting();
                }
                if (hosts.All(e => e != null && (!e.ViewSpecific || previous.HasMatch(e))) &&
                    existing.Contains(Key(refs.Select(previous.Map))))
                {
                    plan.Existing++;
                    continue;
                }
            }
            if (hosts.Any(e => e is RevitLinkInstance link && link.GetLinkDocument() == null))
                plan.Issues.Add($"Размер {original.Id} · не загружена связанная модель.");
            else if (hosts.Any(e => e == null || e.ViewSpecific && details == null))
                plan.Issues.Add($"Размер {original.Id} · отсутствует привязка или требуется детализация исходного вида.");
            else pending.Add(original);
        }
        if (pending.Count == 0) return;

        string Signature(Dimension d)
        {
            var line = (Line)d.Curve;
            var normal = View.ViewDirection.CrossProduct(line.Direction);
            var distance = normal.DotProduct(line.Origin);
            if (normal.X < -1e-8 || Math.Abs(normal.X) <= 1e-8 && normal.Y < 0) distance *= -1;
            var values = d.NumberOfSegments == 0 ? new[] { d.Value } : d.Segments.Cast<DimensionSegment>().Select(s => s.Value);
            var refs = d.References.Cast<Reference>();
            if (details != null && d.OwnerViewId == source.Id) refs = refs.Select(details.Map);
            return Key(refs) + ":" + d.GetTypeId() + ":" + Math.Round(distance, 5) +
                ":" + string.Join(",", values.Select(v => Math.Round(v ?? -1, 5)));
        }
        bool copied = details == null && plan.TryCreate("Размеры образца", () =>
        {
            var expected = pending.Select(Signature).OrderBy(x => x).ToList();
            using var options = new CopyPasteOptions();
            var ids = ElementTransformUtils.CopyElements(source, pending.Select(d => d.Id).ToList(), View, Transform.Identity, options);
            Doc.Regenerate();
            var result = ids.Select(Doc.GetElement).Where(e => e != null).ToList();
            if (result.Count != pending.Count || result.Any(e => e.OwnerViewId != View.Id || e is not Dimension) ||
                !expected.SequenceEqual(result.Cast<Dimension>().Select(Signature).OrderBy(x => x)))
                throw new InvalidOperationException("Вместо общего копирования размеры построены и проверены по отдельности.");
        });
        if (copied)
        {
            plan.Chains += pending.Count;
            return;
        }
        foreach (var original in pending)
        {
            if (plan.TryCreate($"Размер образца {original.Id}", () =>
            {
                var refs = new ReferenceArray();
                foreach (Reference r in original.References)
                    refs.Append(details != null ? details.Map(r) :
                        Doc.GetElement(r.ElementId) is Grid grid ? new Reference(grid) : r);
                var result = Doc.Create.NewDimension(View, (Line)original.Curve, refs, original.DimensionType);
                Doc.Regenerate();
                if (result == null || Signature(original) != Signature(result))
                    throw new InvalidOperationException("Привязки или значения размера изменились.");
                if (original.NumberOfSegments == 0)
                {
                    if (!string.IsNullOrEmpty(original.ValueOverride)) result.ValueOverride = original.ValueOverride;
                    if (!string.IsNullOrEmpty(original.Prefix)) result.Prefix = original.Prefix;
                    if (!string.IsNullOrEmpty(original.Suffix)) result.Suffix = original.Suffix;
                    if (!string.IsNullOrEmpty(original.Above)) result.Above = original.Above;
                    if (!string.IsNullOrEmpty(original.Below)) result.Below = original.Below;
                    if (original.IsTextPositionAdjustable() && result.IsTextPositionAdjustable())
                        result.TextPosition = original.TextPosition;
                }
                else for (int i = 0; i < original.NumberOfSegments; i++)
                {
                    var from = original.Segments.get_Item(i);
                    var to = result.Segments.get_Item(i);
                    if (!string.IsNullOrEmpty(from.ValueOverride)) to.ValueOverride = from.ValueOverride;
                    if (!string.IsNullOrEmpty(from.Prefix)) to.Prefix = from.Prefix;
                    if (!string.IsNullOrEmpty(from.Suffix)) to.Suffix = from.Suffix;
                    if (!string.IsNullOrEmpty(from.Above)) to.Above = from.Above;
                    if (!string.IsNullOrEmpty(from.Below)) to.Below = from.Below;
                    if (from.IsTextPositionAdjustable() && to.IsTextPositionAdjustable())
                        to.TextPosition = from.TextPosition;
                }
            })) plan.Chains++;
            else if (details != null) throw new InvalidOperationException(plan.Issues.Last());
        }
    }

    private bool Included(Element e) => !settings.SelectionOnly || plan.Selection.Contains(e.Id);
    private static double Along(PlanPoint p, bool horizontal) => horizontal ? p.X : p.Y;
    private static double Across(PlanPoint p, bool horizontal) => horizontal ? p.Y : p.X;
    private XYZ At(double station, double axis, bool horizontal, double? z = null) =>
        plan.Point(horizontal ? new(station, axis) : new(axis, station), z ?? cutHeight);

    private void ReadWalls(bool needFaces)
    {
        var options = new Options { ComputeReferences = true, IncludeNonVisibleObjects = false };
        int skipped = 0;
        foreach (var wall in plan.Walls)
        {
            plan.Progress?.Invoke($"Поиск граней · стена {wall.Id}");
            if (wall.Location is not LocationCurve { Curve: Line line }) { skipped++; continue; }
            bool horizontal = Math.Abs(line.Direction.DotProduct(View.RightDirection)) > 0.999999;
            if (!horizontal && Math.Abs(line.Direction.DotProduct(View.UpDirection)) < 0.999999) { skipped++; continue; }
            var p = plan.Project(line.GetEndPoint(0));
            var q = plan.Project(line.GetEndPoint(1));
            var start = Along(p, horizontal);
            var end = Along(q, horizontal);
            runs.Add(new(wall, horizontal, Across(p, horizontal), Math.Min(start, end), Math.Max(start, end)));
            if (!needFaces || !Included(wall) || wall.WallType.Kind != WallKind.Basic) continue;
            try
            {
                var geometry = wall.get_Geometry(options);
                if (geometry == null) continue;
                foreach (var face in geometry.OfType<Solid>().SelectMany(s => s.Faces.OfType<PlanarFace>()))
                {
                    if (face.Reference == null) continue;
                    bool alongX = Math.Abs(face.FaceNormal.DotProduct(View.RightDirection)) > 0.999999;
                    if (!alongX && Math.Abs(face.FaceNormal.DotProduct(View.UpDirection)) < 0.999999) continue;
                    var value = Along(plan.Project(face.Origin), alongX);
                    faces.Add(new(wall.Id, alongX, new(value, face.Reference), face));
                }
            }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Exception ex) { plan.Issues.Add($"Грани стены {wall.Id} · {ex.Message}"); }
        }
        if (skipped > 0 && needFaces) plan.Issues.Add($"Криволинейных или наклонных в плане стен вне расчёта размеров: {skipped}.");
    }

    private bool OnFace(WallFace face, double axis, double? z = null) =>
        face.Face.Project(At(face.Station.Value, axis, face.Horizontal, z))?.Distance < Tolerance;

    private void PickedChain(ChainInput pick)
    {
        bool horizontal = Math.Abs(pick.End.X - pick.Start.X) >= Math.Abs(pick.End.Y - pick.Start.Y);
        var a = Along(pick.Start, horizontal);
        var b = Along(pick.End, horizontal);
        var axis = Across(pick.Start, horizontal);
        var stations = faces.Where(f => f.Horizontal == horizontal &&
            f.Station.Value >= Math.Min(a, b) - Tolerance && f.Station.Value <= Math.Max(a, b) + Tolerance &&
            OnFace(f, axis)).Select(f => f.Station).ToList();
        if (PlanLayout.DistinctStations(stations, s => s.Value).Count < 2)
        {
            plan.Issues.Add("Проход пересёк меньше двух граней на высоте секущей плоскости.");
            return;
        }
        Create(stations, horizontal, Across(pick.Line, horizontal), "Внутренняя цепочка");
    }

    private void WallChains(bool horizontal, double low, double high)
    {
        var groups = runs.Where(r => r.Horizontal == horizontal && Included(r.Wall) && r.Wall.WallType.Kind == WallKind.Basic && !concrete.Contains(r.Wall.Id))
            .GroupBy(r => Math.Round(r.Axis / Tolerance)).ToList();
        bool lower = Facade(groups, horizontal, low, -1);
        bool upper = Facade(groups, horizontal, high, 1);
        foreach (var run in groups.SelectMany(g => g).Where(r => mainWalls.Contains(r.Wall.Id)))
        {
            var perimeter = lower && run.Axis - low < FacadeDepth || upper && high - run.Axis < FacadeDepth;
            // Even a blind elevation without a cladding row has infills
            // aligned with the exterior faces of structural columns.
            if (perimeter || (run.Axis - low < FacadeDepth || high - run.Axis < FacadeDepth) &&
                sides.TryGetValue(run.Wall.Id, out var pair) &&
                supports.Any(s => s.Horizontal != horizontal &&
                    (Math.Abs(s.High - run.Min) < Tolerance || Math.Abs(s.Low - run.Max) < Tolerance) &&
                    (Math.Abs(s.Station.Value - pair.Left.Station.Value) < Tolerance ||
                     Math.Abs(s.Station.Value - pair.Right.Station.Value) < Tolerance)))
                perimeterWalls.Add(run.Wall.Id);
            void Draw() => Openings(run, perimeter, run.Axis - low < high - run.Axis ? -1 : 1);
            if (afterSillDoors.Contains(run.Wall.Id))
            {
                withOpenings.Add(run.Wall.Id);
                afterSillSections.Add(Draw);
            }
            else if (corridorCuts.Contains(run.Wall.Id)) corridorOpenings.Add(Draw);
            else Draw();
        }
    }

    // At window sills the cladding can stop below the cut plane. Dimension one coherent row
    // of the requested wall type, without combining it with the insulation behind it.
    private bool Facade(List<IGrouping<double, Run>> groups, bool horizontal, double boundary, int sign)
    {
        if (settings.FacadeFilter.Length == 0) return false;
        var perimeter = groups.Where(g => Math.Abs(g.First().Axis - boundary) < FacadeDepth).SelectMany(g => g).ToList();
        if (perimeter.Count == 0) return false;
        var span = perimeter.Max(r => r.Max) - perimeter.Min(r => r.Min);
        var rows = perimeter.GroupBy(r => Math.Round(r.Axis / Tolerance))
            .SelectMany(g => g.Where(r => PlanLayout.MatchesFilter(r.Wall.Name, settings.FacadeFilter))
                .GroupBy(r => r.Wall.GetTypeId()))
            .OrderByDescending(g => g.Max(r => r.Max) - g.Min(r => r.Min));
        foreach (var row in rows)
        {
            var ids = new HashSet<ElementId>(row.Select(r => r.Wall.Id));
            var axis = row.First().Axis;
            var stations = faces.Where(f => f.Horizontal == horizontal && ids.Contains(f.Wall) &&
                (OnFace(f, axis) || OnFace(f, axis, View.GenLevel.ProjectElevation + Tolerance)))
                .Select(f => f.Station);
            var ordered = PlanLayout.DistinctStations(stations, s => s.Value);
            if (ordered.Count < 3) continue;
            // A change in the facade finish can end a row of windows
            // halfway along the building. Keep a substantial repeated row.
            if (ordered.Last().Value - ordered.First().Value < span * (ordered.Count >= 6 ? 0.35 : 0.5)) continue;
            ExtendFacade(ordered, row.First(), horizontal);
            ExtendFacadeCorner(ordered, horizontal, boundary);
            var sample = row.First();
            bool sills = ordered.Count > 5 && sign < 0 && !faces.Any(f =>
                f.Horizontal == horizontal && ids.Contains(f.Wall) && OnFace(f, axis));
            if ((ordered.Count <= 5 || sills) &&
                ProjectingPiers(ordered, sample, boundary, sign, sills, out var clearPiers) is { } piers &&
                Create(piers, horizontal, boundary + sign * FacadeOffset, $"Выступы фасада · {sample.Wall.Name}",
                    clearPiers: clearPiers))
                return true;
            if (horizontal && !settings.SelectionOnly && FacadeJoint(ordered, sample, boundary, sign)) return true;
            if (Create(ordered, horizontal, boundary + sign * FacadeOffset, $"Фасад · {row.First().Wall.Name}")) return true;
        }
        return false;
    }

    private void GridChains(bool horizontal, double boundary)
    {
        var direction = horizontal ? View.UpDirection : View.RightDirection;
        var grids = plan.Visible.OfType<Grid>().Where(Included)
            .Where(g => g.Curve is Line l && Math.Abs(l.Direction.DotProduct(direction)) > 0.999999)
            .Select(g => new Station(Along(plan.Project(g.Curve.GetEndPoint(0)), horizontal), new Reference(g)));
        var ordered = PlanLayout.DistinctStations(grids, s => s.Value);
        if (ordered.Count < 2) return;
        bool windows = settings.Choices.Any(c => c.Rule.Role is PlanRole.Window or PlanRole.Curtain);
        var axis = boundary - FacadeOffset - (settings.WallChains ? Step : windows ? 7 * plan.Paper : 0);
        Create(ordered, horizontal, axis, "Шаги осей");
        if (ordered.Count > 2)
            Create(new[] { ordered.First(), ordered.Last() }, horizontal, axis - Step, "Габарит по осям",
                sections: PlanLayout.GridTotalFallback(axis, Step, plan.Paper));
    }

    private string Key(IEnumerable<Reference> refs) => string.Join("|", refs.Select(r =>
    {
        if (Doc.GetElement(r.ElementId) is Grid) return "grid-" + r.ElementId;
        // Revit removes the optional link type from the reference when the
        // dimension is committed. A second run must still identify the face.
        var stable = r.ConvertToStableRepresentation(Doc);
        const string prefix = ":RVTLINK/";
        var start = stable.IndexOf(prefix, StringComparison.Ordinal);
        var end = start < 0 ? -1 : stable.IndexOf(':', start + prefix.Length);
        return end < 0 ? stable : stable.Substring(0, start) + ":RVTLINK" + stable.Substring(end);
    }).OrderBy(x => x, StringComparer.Ordinal));

    private bool Create(IEnumerable<Station> input, bool horizontal, double axis, string label, double? wallAxis = null,
        bool keepSide = false, IReadOnlyList<double>? sections = null, bool corridor = false,
        bool fixedSection = false, bool clearPiers = false, (Run Host, Run Jamb)? corner = null, Run? jamb = null)
    {
        var ordered = PlanLayout.DistinctStations(input, s => s.Value);
        if (ordered.Count < 2) return false;
        if (corridor)
        {
            // A change of source must not put a second chain over a
            // previous run. Keep the references of the existing dimension.
            if (ExistingCorridor(ordered, horizontal, axis) is { } placed) ordered = placed;
            else if (ordered.Any(s => s.Preferred != null))
            {
                var preferred = ordered.Select(s => new Station(s.Value, s.Preferred ?? s.Reference)).ToList();
                int before = plan.Issues.Count;
                if (Write(preferred)) return true;
                plan.Issues.RemoveRange(before, plan.Issues.Count - before);
                plan.Issues.Add(label + " · Revit отклонил выбранные опоры, проверены исходные грани.");
            }
        }
        return Write(ordered);

        bool Write(List<Station> points) => WriteDimension(points, horizontal, axis, label, wallAxis,
            keepSide, sections, corridor, fixedSection, clearPiers, corner: corner, jamb: jamb);
    }

    private bool WriteDimension(List<Station> ordered, bool horizontal, double axis, string label,
        double? wallAxis = null, bool keepSide = false, IReadOnlyList<double>? sections = null,
        bool corridor = false, bool fixedSection = false, bool clearPiers = false,
        double? jointGrid = null, Dimension? replace = null, bool joinedTie = false, bool diameter = false,
        (Run Host, Run Jamb)? corner = null, Run? jamb = null)
    {
        var key = Key(ordered.Select(s => s.Reference));
        // A previous run may have joined a door width to its return, or
        // a stand-alone tie to a chain of piers. Require every face pair.
        bool Covered(PlanCrossMeasurements spans) =>
            ordered.Zip(ordered.Skip(1), (a, b) => spans.Contains(horizontal,
                Key([a.Reference, b.Reference]), a.Value, b.Value)).All(found => found);
        // A return can also be extended at its far end. Its original
        // three-face key then disappears. Keep the corner measured only
        // when both the wall width and the tie to this reveal survive.
        if (wallAxis.HasValue && !corridor && ordered.Count is 2 or 3 &&
            (Covered(joinedPiers) || wallAxis != axis && Covered(joinedOpenings) ||
                corner != null && ordered.Count == 3 && !existing.Contains(key) && Covered(measuredSpans)))
        {
            plan.Existing++;
            return true;
        }
        // A failed tie can fall back to a single pier width on a later
        // pass. The same two wall faces may already end a longer chain.
        // Keep separate ties to other datums, and leave picked rows alone.
        if (ordered.Count == 2 && wallAxis.HasValue && !existing.Contains(key) &&
            ordered[0].Reference.ElementId == ordered[1].Reference.ElementId &&
            sides.TryGetValue(ordered[0].Reference.ElementId, out var facesHere) &&
            measuredSpans.Contains(horizontal, key, ordered[0].Value, ordered[1].Value) &&
            key == Key([facesHere.Left.Station.Reference, facesHere.Right.Station.Reference]))
        {
            plan.Existing++;
            return true;
        }
        if (existing.Contains(key))
        {
            if (wallAxis.HasValue)
            {
                var old = plan.Dimensions.FirstOrDefault(d => d is not SpotDimension && d.Curve is Line &&
                    Key(d.References.Cast<Reference>()) == key);
                if (old?.Curve is Line line)
                {
                    var previousAxis = Across(plan.Project(line.Origin), horizontal);
                    foreach (var s in ordered)
                        plan.Layout.Dimension(PlanBox.Span(plan.Project(At(s.Value, wallAxis.Value, horizontal)),
                            plan.Project(At(s.Value, previousAxis, horizontal))).Expand(0.18 * plan.Paper));
                }
            }
            plan.Existing++;
            return true;
        }
        if (retryLabels != null && (replace != null || jointGrid != null || !retryLabels.Contains(label)))
            return false;
        DimensionLane? lane = null;
        Dimension? placed = null;
        (ReturnRow Row, DimensionLane Tie, DimensionLane Opening)? paired = null;
        LaneObstacle? obstacle = null;
        string? preciseValue = null;
        double? witnessGap = null;
        ElementId? replacement = null;
        if (replace != null) PlanDimensionLayout.ReserveExisting(plan, replace, release: true);
        if (!plan.TryCreate(label, () =>
        {
            var line = Line.CreateBound(At(ordered.First().Value, axis, horizontal), At(ordered.Last().Value, axis, horizontal));
            var refs = new ReferenceArray();
            foreach (var s in ordered) refs.Append(s.Reference);
            var dim = settings.DimensionType == null
                ? Doc.Create.NewDimension(View, line, refs)
                : Doc.Create.NewDimension(View, line, refs, settings.DimensionType);
            if (dim == null) throw new InvalidOperationException("Revit не создал размер.");
            if (diameter) dim.Prefix = DiameterPrefix;
            Doc.Regenerate();
            // The project may have a dedicated whole-millimetre style for
            // nominally integral runs with small modelling tolerances.
            if (settings.DimensionType == null && (ordered.Count == 2
                ? dim.ValueString?.Length > 9 && PlanLayout.NearIntegerMillimetres(dim.Value)
                : dim.Segments.Cast<DimensionSegment>().Any(seg => seg.ValueString?.Length > 9) &&
                  dim.Segments.Cast<DimensionSegment>().All(seg => PlanLayout.NearIntegerMillimetres(seg.Value))))
            {
                var rounded = new FilteredElementCollector(Doc).OfClass(typeof(DimensionType)).Cast<DimensionType>()
                    .FirstOrDefault(t => t.StyleType == DimensionStyleType.Linear &&
                        t.Name.StartsWith(dim.DimensionType.Name, StringComparison.OrdinalIgnoreCase) &&
                        t.Name.IndexOf("округление до целых", StringComparison.OrdinalIgnoreCase) >= 0);
                if (rounded != null)
                {
                    dim.ChangeTypeId(rounded.Id);
                    Doc.Regenerate();
                }
            }
            if (ordered.Count == 2 && PlanLayout.CheckPrecision(dim.ValueString))
                preciseValue = dim.ValueString;
            var values = ordered.Count == 2 ? new[] { dim.Value } : dim.Segments.Cast<DimensionSegment>().Select(s => s.Value).ToArray();
            var expected = ordered.Zip(ordered.Skip(1), (a, b) => b.Value - a.Value).ToList();
            bool Equal(IEnumerable<double?> measures) => measures.Zip(expected, PlanLayout.Matches).All(x => x);
            if (values.Length != expected.Count || (!Equal(values) && !Equal(values.Reverse())))
                throw new InvalidOperationException("Длины сегментов не совпали с привязками.");
            if (corridor && dim.Segments.Cast<DimensionSegment>().OrderBy(s => Along(plan.Project(s.Origin), horizontal))
                .Where((s, i) => Math.Abs(Along(plan.Project(s.Origin), horizontal) -
                    (ordered[i].Value + ordered[i + 1].Value) / 2) > Tolerance).Any())
                throw new InvalidOperationException("Границы коридорной цепочки сместились.");
            // Equal unsigned lengths could also describe a reflected pair.
            if (ordered.Count == 2 && ordered.Any(s => Doc.GetElement(s.Reference.ElementId) is FamilyInstance) &&
                Math.Abs(Along(plan.Project(dim.Origin), horizontal) - (ordered[0].Value + ordered[1].Value) / 2) > Tolerance)
                throw new InvalidOperationException("Опорная плоскость не совпала с гранью отверстия.");
            // For a dimension along one wall, even a reference on its
            // far side starts no closer to the axis than gap minus depth.
            // Leave offset and mixed-wall references on the normal rule.
            double inset = 0;
            if (recovering && wallAxis is { } wall && axis != wall &&
                ordered.All(s => s.Reference.ElementId == ordered[0].Reference.ElementId) &&
                runs.FirstOrDefault(r => r.Wall.Id == ordered[0].Reference.ElementId &&
                    r.Horizontal == horizontal && Math.Abs(r.Axis - wall) < Tolerance) is { } run &&
                plan.Bounds(run.Wall) is { } box &&
                dim.DimensionType.get_Parameter(BuiltInParameter.DIM_WITNS_LINE_CNTRL)?.AsInteger() == 0 &&
                dim.DimensionType.get_Parameter(BuiltInParameter.WITNS_LINE_GAP_TO_ELT)?.AsDouble() is { } gapToWall)
            {
                double depth = horizontal ? Math.Max(box.Top - wall, wall - box.Bottom)
                    : Math.Max(box.Right - wall, wall - box.Left);
                inset = gapToWall * View.Scale - depth;
            }
            var positions = ordered.Select(s => s.Value).ToArray();
            DimensionLane? AtCorner(IReadOnlyList<double> widths, double height)
            {
                if (jamb == null) return null;
                paired = TryCorner(jamb, positions, widths, height, keepSide, axis);
                return paired?.Opening;
            }
            placed = dim;
            lane = PlanDimensionLayout.Arrange(plan, dim, positions, horizontal, axis,
                wallAxis, keepSide, sections, corridor, fixedSection, clearPiers, jointGrid, replace,
                recovering, reason => obstacle = reason, inset, coordinating, AtCorner,
                ordered.Count == 2 && wallAxis != axis && ordered.All(s => pairedHosts.Contains(s.Reference.ElementId)),
                ordered.Count == 3 && wallAxis == axis && ordered.Any(s => pairedJambs.Contains(s.Reference.ElementId)));
#if REVIT2022_OR_GREATER
            if (settings.Sample == null && wallAxis.HasValue && wallAxis != axis && !corridor &&
                ordered.Count == 2 && ordered[0].Reference.ElementId == ordered[1].Reference.ElementId &&
                !ClearsChainEnd(dim, horizontal, ordered[0], ordered[1]))
            {
                obstacle = LaneObstacle.Witness;
                throw new InvalidOperationException(PlanDimensionLayout.NoLane);
            }
#endif
            if (joinedTie)
            {
                var actual = dim.References.Cast<Reference>().ToList();
                if (((Line)dim.Curve).Direction.DotProduct(horizontal ? View.RightDirection : View.UpDirection) < 0)
                    actual.Reverse();
                if (!actual.Select(r => Key([r])).SequenceEqual(ordered.Select(s => Key([s.Reference]))))
                    throw new InvalidOperationException("Не подтверждены опоры объединённой цепочки.");
            }
            if (jointGrid != null)
            {
                if (Key(dim.References.Cast<Reference>()) != key)
                    throw new InvalidOperationException("Не подтверждены опоры стыка.");
                StampJoint(dim);
                if (replace != null)
                {
                    var id = replace.Id;
                    if (Doc.Delete(id).Any(other => other != id) || replace.IsValidObject)
                        throw new InvalidOperationException("С размером связаны другие элементы.");
                }
                replacement = dim.Id;
            }
            if (checkShelves && dim.DimensionType.get_Parameter(BuiltInParameter.DIM_WITNS_LINE_CNTRL)?.AsInteger() == 0)
                witnessGap = dim.DimensionType.get_Parameter(BuiltInParameter.WITNS_LINE_GAP_TO_ELT)?.AsDouble() * View.Scale;
        }))
        {
            if (replace != null) PlanDimensionLayout.ReserveExisting(plan, replace);
            if (!recovering && obstacle is { } reason)
                missed.Add(new(label, plan.Issues.Last(), ordered, horizontal, axis, wallAxis, sections,
                    keepSide, fixedSection, corridor || replace != null || jointGrid != null || diameter, reason));
            return false;
        }
        if (replacement != null) plan.TrackJoint(replacement, replace);
        if (preciseValue != null)
            plan.Issues.Add($"{label} · проверьте точность размера {preciseValue}. Сохранено значение по граням.");
        if (paired is { } pair)
        {
            pair.Row.Lane.Release(plan.Layout);
            pair.Tie.Reserve(plan.Layout);
            returnsAtOpenings.Remove(pair.Row);
            pairedHosts.Add(pair.Row.Host.Wall.Id);
            pairedJambs.Add(pair.Row.Jamb);
        }
        if (corner is { } turn && retryLabels == null && ordered.Count == 3)
            returnsAtOpenings.Add(new(turn.Jamb.Wall.Id, turn.Host, placed!, lane!, ordered.Select(s => s.Value).ToArray()));
        lane!.Reserve(plan.Layout, corridor);
#if REVIT2022_OR_GREATER
        if (wallAxis.HasValue && wallAxis != axis && !corridor && replace == null && jointGrid == null &&
            !diameter && ordered.Count <= 3 && ordered.All(s => Doc.GetElement(s.Reference.ElementId) is Wall))
            openingRows.Add(new(placed!, ordered, horizontal, lane.Axis, recovering));
#endif
        if (wallAxis == axis && !corridor && replace == null && jointGrid == null && !diameter && ordered.Count <= 3)
            drawn.Add(new(placed!, ordered, horizontal, lane.Axis, recovering));
        if (recovering)
            foreach (var station in ordered)
                plan.Layout.RememberTick(lane.Point(station.Value, lane.Axis));
        if (witnessGap is { } gap)
            foreach (var station in ordered) OpeningExtension(station, horizontal, lane.Axis, gap);
        existing.Add(key);
        // Door returns can supply the clear span before the transverse
        // thickness pass. Treat rows drawn in this run as on the next run.
        if (retryLabels != null || !corridor && wallAxis == axis && ordered.Count <= 4)
        {
            for (int i = 1; i < ordered.Count; i++)
            {
                var a = ordered[i - 1];
                var b = ordered[i];
                measuredSpans.Add(horizontal, Key([a.Reference, b.Reference]), a.Value, b.Value);
            }
        }
        plan.Chains++;
        return true;
    }

    // At a section outside the support Revit draws the witness from
    // the nearest end of the face, even when the row has no wall offset.
    private void OpeningExtension(Station station, bool horizontal, double axis, double gap)
    {
        var reference = station.Reference;
        double from;
        if (reference.LinkedElementId != ElementId.InvalidElementId)
        {
            var support = supports.FirstOrDefault(s => s.Horizontal == horizontal &&
                s.Station.Reference.ElementId == reference.ElementId &&
                s.Station.Reference.LinkedElementId == reference.LinkedElementId &&
                Math.Abs(s.Station.Value - station.Value) < Tolerance);
            if (support == null) return;
            from = Math.Max(support.Low, Math.Min(axis, support.High));
        }
        else
        {
            var run = runs.FirstOrDefault(r => r.Horizontal != horizontal && r.Wall.Id == reference.ElementId);
            if (run == null || axis >= run.Min && axis <= run.Max || plan.Bounds(run.Wall) is not { } box) return;
            from = horizontal ? Math.Max(box.Bottom, Math.Min(axis, box.Top)) :
                Math.Max(box.Left, Math.Min(axis, box.Right));
        }
        if (Math.Abs(axis - from) <= gap) return;
        PlanPoint Point(double cross) => horizontal ? new(station.Value, cross) : new(cross, station.Value);
        plan.Layout.Extension(Point(from + Math.Sign(axis - from) * gap), Point(axis));
    }
}
