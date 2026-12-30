using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed class PlanContext
{
    public ViewPlan View { get; }
    public Document Document => View.Document;
    public double Paper => View.Scale / 304.8;
    public PlanLayout Layout { get; }
    public IReadOnlyList<Element> Visible { get; }
    public IReadOnlyList<Wall> Walls { get; }
    public IReadOnlyList<RevitLinkInstance> Links { get; }
    private readonly List<Dimension> dimensions;
    public IReadOnlyList<Dimension> Dimensions => dimensions;
    private readonly HashSet<ElementId> newJoints = [];
    public List<(ElementId Host, ElementId Type, PlanPoint Point)> FloorPositions { get; } = [];
    public HashSet<ElementId> Selection { get; }
    public HashSet<(ElementId Host, ElementId Type)> Tagged { get; } = [];
    public List<(ElementId Host, PlanPoint Point)> SpotPositions { get; } = [];
    public HashSet<ElementId> Spotted { get; } = [];
    public List<(ElementId Host, ElementId Type, PlanPoint Point)> MarkPositions { get; } = [];
    public List<string> Issues { get; } = [];
    public int Tags { get; set; }
    public int Spots { get; set; }
    public int Chains { get; set; }
    public int Details { get; set; }
    public HashSet<ElementId> EntryNotes { get; } = [];
    public Dictionary<ElementId, PlanBox> NewOpeningShelves { get; } = [];
    public HashSet<ElementId> NewFloorFrames { get; } = [];
    public int Existing { get; set; }
    public int Created => Tags + Spots + Chains + Details;
    public Action<string>? Progress { get; set; }
    private readonly HashSet<ElementId> original;
    private readonly HashSet<ElementId> markedOpenings = [];
    private readonly Dictionary<ElementId, PlanBox> footprints = [];

    public PlanContext(ViewPlan view, ICollection<ElementId> selection)
    {
        View = view;
        Layout = new(Paper);
        Selection = new(selection);
        original = new(OwnedAnnotations().Select(e => e.Id));
        var categories = PlanRules.ModelCategories.Concat(new[] { BuiltInCategory.OST_Grids, BuiltInCategory.OST_StairsLandings }).Distinct().ToList();
        Visible = new FilteredElementCollector(Document, view.Id)
            .WherePasses(new ElementMulticategoryFilter(categories))
            .WhereElementIsNotElementType()
            .Where(e => !e.ViewSpecific && (e is not Room room ||
                room.LevelId == view.GenLevel.Id && room.Location is LocationPoint))
            .OrderBy(e => RevitElementIds.GetValue(e.Id)).ToList();
        Walls = Visible.OfType<Wall>().ToList();
        Links = new FilteredElementCollector(Document, view.Id).OfClass(typeof(RevitLinkInstance))
            .Cast<RevitLinkInstance>().Where(link => link.GetLinkDocument() != null).ToList();
        var unresolved = Visible.OfType<Room>().Where(room => room.Area <= 0 &&
            (selection.Count == 0 || Selection.Contains(room.Id))).Select(room => room.Id).ToList();
        if (unresolved.Count != 0)
            Issues.Add($"Помещения без расчётной площади ({unresolved.Count}). Проверьте границы и связи. ID {string.Join(", ", unresolved)}.");
        dimensions = new FilteredElementCollector(Document, view.Id).OfClass(typeof(Dimension))
            .Cast<Dimension>().ToList();
        foreach (var spot in Dimensions.OfType<SpotDimension>())
        {
            if (CategoryOf(spot) != BuiltInCategory.OST_SpotElevations) continue;
            foreach (Reference reference in spot.References)
            {
                Spotted.Add(reference.ElementId);
                SpotPositions.Add((reference.ElementId, Project(spot.Origin)));
                MarkPositions.Add((reference.ElementId, spot.GetTypeId(), Project(spot.Origin)));
            }
            Reserve(spot);
        }
        // On plans Revit exposes the elevation arrow and the number as
        // separate elements. Do not mask an entire long section cut.
        var symbols = new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_Viewers, BuiltInCategory.OST_Elev });
        foreach (var marker in new FilteredElementCollector(Document, view.Id).WherePasses(symbols).WhereElementIsNotElementType())
            if (Bounds(marker) is { } box && Math.Max(box.Right - box.Left, box.Top - box.Bottom) <= 30 * Paper)
                Layout.Reserve(box);
        foreach (var tag in new FilteredElementCollector(Document, view.Id).OfClass(typeof(IndependentTag)).Cast<IndependentTag>())
        {
#if REVIT2022_OR_GREATER
            foreach (var host in tag.GetTaggedLocalElementIds()) Index(host, tag);
#else
            Index(tag.TaggedLocalElementId, tag);
#endif
            Reserve(tag);
        }
        foreach (var tag in new FilteredElementCollector(Document, view.Id).OfCategory(BuiltInCategory.OST_RoomTags).OfType<RoomTag>())
        {
            if (!tag.IsTaggingLink && tag.Room != null)
            {
                Tagged.Add((tag.Room.Id, tag.GetTypeId()));
                MarkPositions.Add((tag.Room.Id, tag.GetTypeId(), Project(tag.TagHeadPosition)));
            }
            Reserve(tag);
        }
        foreach (var note in new FilteredElementCollector(Document, view.Id).OfClass(typeof(TextNote))) Reserve(note);
        foreach (var host in Visible.Where(e => e is Wall or FamilyInstance))
        {
            if (host is FamilyInstance && CategoryOf(host) is BuiltInCategory.OST_Doors or BuiltInCategory.OST_GenericModel or BuiltInCategory.OST_Windows
                && ReserveSymbol(host)) continue;
            if (Bounds(host) is not { } box) continue;
            Layout.Obstacle(box);
            // Use the same projected wall ends for obstacles and witnesses.
            // Do not request view geometry again while creating dimensions.
            if (host is Wall) footprints[host.Id] = box;
        }
        Layout.RecordFloorEdges(() =>
        {
            foreach (var floor in Visible.OfType<Floor>()) ReserveFloorEdges(floor);
        });
        foreach (var line in new FilteredElementCollector(Document, view.Id)
                     .OfClass(typeof(CurveElement)).Cast<CurveElement>())
        {
            if (CategoryOf(line) is BuiltInCategory.OST_Lines or BuiltInCategory.OST_RoomSeparationLines)
                ReserveCurve(line.GeometryCurve);
        }
        foreach (var grid in Visible.OfType<Grid>())
        {
            if (grid.Curve is not Line line) continue;
            var ends = PlanBox.Span(Project(line.GetEndPoint(0)), Project(line.GetEndPoint(1)));
            if (ends.Right - ends.Left < 1e-6 || ends.Top - ends.Bottom < 1e-6)
                Layout.Grid(ends.Expand(0.08 * Paper));
        }
        // A coincident datum in a visible link may continue past the end
        // of the host grid. It is not a new witness for dimensions.
        foreach (var link in Links)
        {
            var transform = link.GetTotalTransform();
            foreach (Grid grid in new FilteredElementCollector(link.GetLinkDocument()).OfClass(typeof(Grid)))
            {
                if (grid.Curve is not Line line) continue;
                var a = Project(transform.OfPoint(line.GetEndPoint(0)));
                var b = Project(transform.OfPoint(line.GetEndPoint(1)));
                if (Math.Abs(a.X - b.X) < 1e-6 || Math.Abs(a.Y - b.Y) < 1e-6)
                    Layout.GridContinuation(PlanBox.Span(a, b).Expand(0.08 * Paper));
            }
        }
        Layout.RememberAnnotations();
        foreach (var dimension in Dimensions.Where(d => d is not SpotDimension))
            PlanDimensionLayout.ReserveExisting(this, dimension);
    }

    // Door swings are arcs, not rectangles. Opening families often include
    // invisible controls extending hundreds of millimetres beyond the cut.
    // Use the curves and solids Revit returns for this specific view.
    private bool ReserveSymbol(Element host)
    {
        var points = new List<PlanPoint>();
        void Read(GeometryElement geometry)
        {
            foreach (var item in geometry)
            {
                if (item is GeometryInstance instance) Read(instance.GetInstanceGeometry());
                if (item is Curve { IsBound: true } curve)
                {
                    ReserveCurve(curve);
                    points.AddRange(curve.Tessellate().Select(Project));
                }
                if (item is not Solid solid || solid.Edges.Size == 0) continue;
                var vertices = solid.Edges.Cast<Edge>().SelectMany(edge => edge.Tessellate()).Select(Project).ToList();
                if (vertices.Count == 0) continue;
                Layout.Obstacle(Envelope(vertices));
                points.AddRange(vertices);
            }
        }
        try
        {
            using var options = new Options { View = View };
            if (host.get_Geometry(options) is not { } geometry) return false;
            Read(geometry);
            if (points.Count == 0) return false;
            if (CategoryOf(host) == BuiltInCategory.OST_GenericModel)
            {
                var bounds = Envelope(points);
                footprints[host.Id] = bounds;
                if (markedOpenings.Contains(host.Id)) Layout.MarkedOpening(bounds);
            }
            return true;
        }
        catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
        catch (Exception) when (host.IsValidObject) { return false; }
    }

    private static PlanBox Envelope(IReadOnlyCollection<PlanPoint> points) =>
        new(points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));

    private void ReserveFloorEdges(Floor floor)
    {
        try
        {
            foreach (var reference in HostObjectUtils.GetTopFaces(floor))
            {
                if (floor.GetGeometryObjectFromReference(reference) is not Face face) continue;
                foreach (var loop in face.GetEdgesAsCurveLoops())
                    foreach (var edge in loop) ReserveCurve(edge);
            }
        }
        catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
        catch (Exception ex) when (floor.IsValidObject)
        {
            Issues.Add($"Не удалось проверить контур пола · ID {floor.Id} · {ex.Message}");
        }
    }

    private void ReserveCurve(Curve curve)
    {
        if (!curve.IsBound) return;
        if (curve is Line)
        {
            Layout.Boundary(Project(curve.GetEndPoint(0)), Project(curve.GetEndPoint(1)));
            return;
        }
        var points = curve.Tessellate();
        for (int i = 1; i < points.Count; i++)
            Layout.Boundary(Project(points[i - 1]), Project(points[i]));
    }

    public void TrackJoint(ElementId current, Dimension? previous)
    {
        if (previous != null) dimensions.Remove(previous);
        newJoints.Add(current);
    }

    private IEnumerable<Element> OwnedAnnotations() =>
        new FilteredElementCollector(Document).OwnedByView(View.Id)
            .Where(e => e is IndependentTag or RoomTag or Dimension || EntryNotes.Contains(e.Id));

    // Revit can retain an annotation in the document even if the view cannot display its references.
    // Check after commit, while the caller can still roll back the entire preview.
    public void CheckResult()
    {
        if (Created == 0) return;
        Progress?.Invoke("Проверка оформления на виде");
        var added = OwnedAnnotations().Where(e => !original.Contains(e.Id)).ToList();
        var visible = new HashSet<ElementId>(new FilteredElementCollector(Document, View.Id).ToElementIds());
        // Revit resolves the linked references only after the parent transaction commits.
        if (!newJoints.IsSubsetOf(visible) || newJoints.Any(id =>
            Document.GetElement(id) is not Dimension d || !d.IsValid || !d.AreReferencesAvailable))
            throw new InvalidOperationException("Размер стыка не виден или потерял опору. Изменения отменены.");
        var hidden = added.Where(e => !visible.Contains(e.Id)).Select(e => e.Id).ToList();
        if (hidden.Count != 0)
        {
            using var transaction = new Transaction(Document, "Исключить невидимые аннотации из просмотра");
            if (transaction.Start() != TransactionStatus.Started ||
                Document.Delete(hidden).Any(id => !hidden.Contains(id)) ||
                transaction.Commit() != TransactionStatus.Committed)
                throw new InvalidOperationException("Не удалось безопасно исключить невидимые аннотации.");
        }
        int expected = Created;
        var result = added.Where(e => e.IsValidObject && visible.Contains(e.Id)).ToList();
        Tags = result.Count(e => e is IndependentTag or RoomTag);
        Spots = result.OfType<SpotDimension>().Count();
        Chains = result.OfType<Dimension>().Count() - Spots;
        if (EntryNotes.Count != 0) Details = result.Count(e => EntryNotes.Contains(e.Id));
        if (expected > Created)
            Issues.Add($"Не отображаются на виде и исключены из результата: {expected - Created}. Проверьте видимость категорий и привязки.");
    }

    private void Index(ElementId host, IndependentTag tag)
    {
        Tagged.Add((host, tag.GetTypeId()));
        var head = Project(tag.TagHeadPosition);
        MarkPositions.Add((host, tag.GetTypeId(), head));
        var element = Document.GetElement(host);
        if (CategoryOf(tag) == BuiltInCategory.OST_GenericModelTags && tag.HasLeader && element != null)
        {
            // On a repeat run Revit's bounds may exclude the attached part
            // of the leader or the projecting end of the shelf.
            var half = Math.Max(2.5, tag.TagText.TrimEnd('-').Length * 0.85) * Paper;
            PlanBox Shelf() => PlanLayout.ShelfBounds(head, half, Paper, tag.TagOrientation == TagOrientation.Vertical);
#if REVIT2022_OR_GREATER
            if (tag.LeaderEndCondition == LeaderEndCondition.Free &&
                Document.GetElement(tag.GetTypeId()) is FamilySymbol { Name: "(С полкой) Марка" } type &&
                type.FamilyName is "(Марка) Отверстие" or "(Марка) Обобщенная модель")
            {
                var number = tag.TagText.TrimEnd('-');
                half = PlanLayout.ExistingShelfHalfWidth(number, Paper);
                if (PlanLayout.IsShelfNumber(number) &&
                    Dimensions.Any(d => d is not SpotDimension))
                {
                    markedOpenings.Add(host);
                    // Reserve the entire label below. For a rotated shelf,
                    // center the extra short-tie margin on the bar so the
                    // height of the text is not charged a second time on
                    // the side facing a parallel dimension.
                    var shelf = Shelf();
                    Layout.MarkedOpening(tag.TagOrientation == TagOrientation.Vertical
                        ? shelf with { Left = head.X - 1.2 * Paper }
                        : shelf);
                }
            }
#endif
            Layout.Reserve(Shelf());
#if REVIT2022_OR_GREATER
            var reference = tag.GetTaggedReferences().FirstOrDefault(r => r.ElementId == host);
            if (reference != null && Bounds(element) is { } box)
            {
                var start = tag.LeaderEndCondition == LeaderEndCondition.Free ? Project(tag.GetLeaderEnd(reference)) :
                    new PlanPoint((box.Left + box.Right) / 2, (box.Bottom + box.Top) / 2);
                var bend = tag.HasLeaderElbow(reference) ? Project(tag.GetLeaderElbow(reference)) : head;
                Layout.Leader(start, bend);
                Layout.Leader(bend, head);
            }
#endif
        }
        if (element is not Floor) return;
#if REVIT2022_OR_GREATER
        if (tag.HasLeader && tag.LeaderEndCondition == LeaderEndCondition.Free)
        {
            var reference = tag.GetTaggedReferences().FirstOrDefault(r => r.ElementId == host);
            if (reference != null) head = Project(tag.GetLeaderEnd(reference));
        }
#endif
        FloorPositions.Add((host, tag.GetTypeId(), head));
    }

    public static BuiltInCategory CategoryOf(Element element) =>
        element.Category == null ? BuiltInCategory.INVALID : (BuiltInCategory)RevitElementIds.GetValue(element.Category.Id);

    public PlanPoint Project(XYZ p) => new(p.DotProduct(View.RightDirection), p.DotProduct(View.UpDirection));

    public XYZ Point(PlanPoint p, double z) => View.RightDirection * p.X + View.UpDirection * p.Y + XYZ.BasisZ * z;

    private void Reserve(Element element)
    {
        if (Bounds(element) is { } box) Layout.Reserve(box);
    }

    public PlanBox? Bounds(Element element)
    {
        if (footprints.TryGetValue(element.Id, out var footprint)) return footprint;
        return ElementBounds(element);
    }

    internal PlanBox? ElementBounds(Element element)
    {
        if (element.get_BoundingBox(View) is not { } box) return null;
        var points = new[] { box.Min, box.Max, new XYZ(box.Min.X, box.Max.Y, box.Min.Z),
            new XYZ(box.Max.X, box.Min.Y, box.Min.Z) }.Select(Project).ToArray();
        return Envelope(points);
    }

    public bool TryCreate(string description, Action action)
    {
        Progress?.Invoke(description);
        using var sub = new SubTransaction(Document);
        if (sub.Start() != TransactionStatus.Started) throw new InvalidOperationException("Revit не начал операцию.");
        try
        {
            action();
            if (sub.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit откатил операцию.");
            return true;
        }
        catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
        catch (Exception ex)
        {
            if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack();
            Issues.Add($"{description} · {ex.Message}");
            return false;
        }
    }
}
