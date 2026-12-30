#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.PlanAnnotations;

// Dimension.get_Geometry can be empty in plan views. The 2D export
// callback supplies the actual witness ends, ticks and label positions
// for the active style. It writes no files and needs no reference plan.
internal sealed class PlanOpeningGraphics(PlanContext plan, PlanLayout.OpeningMap map,
    HashSet<ElementId> tags, bool slabSymbols = false) : IExportContext2D
{
    private readonly Dictionary<ElementId, double> widths = [];
    private readonly HashSet<ElementId> measured = [];
    private readonly HashSet<ElementId> printedWalls = [];
    private readonly List<(Grid Grid, PlanPoint A, PlanPoint B)> gridSegments = [];
    private readonly Dictionary<ElementId, bool> linkedEdges = [];
    private readonly Stack<Document> linkStack = [];
    private readonly Dictionary<ElementId, List<PlanBox>> linkedCuts = [];
    private readonly HashSet<PlanBox> indexedCuts = [];
    private List<PlanBox>? wallCuts;
    private Document[]? links;
    private bool modelEdges;
    private Element? current;
    private double Paper => plan.Paper;
    internal PlanLayout.InternalNumbers? InternalNumbers { get; init; }
    internal Action<Element, PlanPoint, PlanPoint>? ReadStroke { get; init; }
    internal Action<Element, PlanPoint, double, double, bool>? ReadLabel { get; init; }
    private PlanLayout.ModelPrint? modelPrint;

    internal static PlanLayout.ModelPrint ReadModelPrint(PlanContext plan)
    {
        var result = new PlanLayout.ModelPrint(plan.Paper);
        var context = new PlanOpeningGraphics(plan, new(plan.Paper), []) { modelPrint = result };
        using var export = new CustomExporter(plan.Document, context)
        {
            IncludeGeometricObjects = true,
            Export2DIncludingAnnotationObjects = true,
            ShouldStopOnError = true
        };
        export.Export(plan.View);
        if (context.printedWalls.Count > 0) context.IndexCoveredWalls();
        return result;
    }

    // The corner of a slab opening is symbolic linework in the link.
    // Its bounding box includes the entire empty shaft. Only the visible
    // sloping edges obstruct dimension text inside that area.
    private static readonly PlanRule Slab = PlanRules.All.Single(r => r.Role == PlanRole.SlabOpening);
    internal static void ReadSlabSymbols(PlanContext plan)
    {
        if (plan.Links.Count == 0) return;
        var context = new PlanOpeningGraphics(plan, new(plan.Paper), [], slabSymbols: true);
        try
        {
            using var exporter = new CustomExporter(plan.Document, context)
            {
                IncludeGeometricObjects = true,
                Export2DIncludingAnnotationObjects = true,
                ShouldStopOnError = true
            };
            exporter.Export(plan.View);
        }
        catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
        catch (Exception ex)
        {
            plan.Issues.Add($"Не удалось проверить графику отверстий в плитах связи · {ex.Message}");
        }
    }

    // Revit includes a free leader and invisible vertical controls in
    // the tag bounds. Preserve the existing label and its actual leader
    // strokes (indexed by PlanContext), leaving the diagonal gaps free.
    internal static PlanLayout.OpeningMap Obstacles(PlanContext plan,
        HashSet<PlanBox> slots, HashSet<(PlanPoint, PlanPoint)> replaced)
    {
        var paper = plan.Paper;
        var fixedLabels = new List<PlanBox>();
        if (plan.MarkPositions.Count > 0)
        {
            var existing = new HashSet<(ElementId, PlanPoint)>(plan.MarkPositions.Select(m => (m.Type, m.Point)));
            foreach (var tag in new FilteredElementCollector(plan.Document, plan.View.Id)
                         .OfCategory(BuiltInCategory.OST_GenericModelTags).OfType<IndependentTag>())
            {
                var head = plan.Project(tag.TagHeadPosition);
                if (!existing.Contains((tag.GetTypeId(), head)) || !tag.HasLeader ||
                    tag.LeaderEndCondition != LeaderEndCondition.Free || tag.TagOrientation != TagOrientation.Horizontal ||
                    plan.Document.GetElement(tag.GetTypeId()) is not FamilySymbol { Name: "(С полкой) Марка" } type ||
                    type.FamilyName is not ("(Марка) Отверстие" or "(Марка) Обобщенная модель") ||
                    plan.Bounds(tag) is not { } box) continue;
                var number = tag.TagText.TrimEnd('-');
                if (!PlanLayout.IsShelfNumber(number)) continue;
                slots.Add(box);
                var half = PlanLayout.ExistingShelfHalfWidth(number, paper);
                slots.Add(PlanLayout.ShelfBounds(head, half, paper, false));
                half -= 0.8 * paper;
                fixedLabels.Add(new(head.X - half, head.Y - 0.22 * paper,
                    head.X + half, head.Y + 3.4 * paper));
            }
        }
        var map = plan.Layout.OpeningObstacles(slots, replaced);
        foreach (var label in fixedLabels) map.Block(label);
        return map;
    }

    internal static void Arrange(PlanContext plan,
        List<(IndependentTag Tag, PlanBox Hole, OpeningLeader Route)> items,
        HashSet<PlanBox> slots, HashSet<(PlanPoint, PlanPoint)> replaced)
    {
        var ids = new HashSet<ElementId>(items.Select(t => t.Tag.Id));
        var doc = plan.Document;
        var paper = plan.Paper;
        PlanLayout.OpeningMap.Choice[]? result = null;
        PlanLayout.OpeningMap? field = null;

        PlanLayout.OpeningMap.Choice[] Measure(out PlanLayout.OpeningMap obstacles)
        {
            doc.Regenerate();
            obstacles = Obstacles(plan, slots, replaced);
            var context = new PlanOpeningGraphics(plan, obstacles, ids);
            using var exporter = new CustomExporter(doc, context)
            {
                IncludeGeometricObjects = true,
                Export2DIncludingAnnotationObjects = true,
                ShouldStopOnError = true
            };
            exporter.Export(plan.View);
            var notes = items.Select(t =>
            {
                if (!context.widths.TryGetValue(t.Tag.Id, out var half))
                    throw new InvalidOperationException($"Не определена ширина полки · ID {t.Tag.Id}.");
                var host = doc.GetElement(t.Tag.GetTaggedReferences().Single().ElementId);
                return new OpeningNote(t.Hole, t.Route, t.Tag.TagText.TrimEnd('-'), half)
                {
                    HostBounds = host == null ? null : plan.ElementBounds(host)
                };
            }).ToArray();
            if (context.measured.Count == 0 && plan.Chains > 0)
                throw new InvalidOperationException("Revit не передал линии размеров для проверки полок.");
            var envelopes = new Dictionary<PlanBox, PlanBox?>();
            obstacles.CurtainBounds = box =>
            {
                if (!envelopes.TryGetValue(box, out var actual))
                    envelopes[box] = actual = CurtainBounds(plan, box);
                return actual;
            };
            if (notes.Any(n => n.Half > 5 * paper)) context.IndexCoveredWalls();
            PlanGridInk.Read(plan, obstacles, context.gridSegments);
            return obstacles.Solve(notes);
        }

        if (!plan.TryCreate("Выноски и полки марок отверстий", () =>
        {
            result = Measure(out field);
            var blocked = result.Where(r => !field.Clear(r) || !field.LabelClear(r)).Select(r => r.Route.End).ToArray();
            if (blocked.Length > 0)
            {
                using var retry = new SubTransaction(doc);
                retry.Start();
                if (InsetNumber(plan, blocked))
                {
                    var second = Measure(out var other);
                    if (second.Count(r => !other.Clear(r) || !other.LabelClear(r)) < blocked.Length &&
                        retry.Commit() == TransactionStatus.Committed)
                    {
                        field = other;
                        result = second;
                    }
                }
                if (retry.GetStatus() == TransactionStatus.Started) retry.RollBack();
            }

            for (int i = 0; i < items.Count; i++)
            {
                var (tag, _, prior) = items[i];
                var route = result[i].Route;
                if (route == prior) continue;
                var reference = tag.GetTaggedReferences().Single();
                var z = tag.TagHeadPosition.Z;
                var endZ = tag.GetLeaderEnd(reference).Z;
                if (result[i].Vertical) tag.TagOrientation = TagOrientation.Vertical;
                tag.TagHeadPosition = plan.Point(route.Head, z);
                tag.SetLeaderEnd(reference, plan.Point(route.End, endZ));
                tag.SetLeaderElbow(reference, plan.Point(route.Bend, z));
            }
            doc.Regenerate();
            for (int i = 0; i < items.Count; i++)
            {
                var tag = items[i].Tag;
                var route = result[i].Route;
                if (route == items[i].Route) continue;
                var reference = tag.GetTaggedReferences().Single();
                bool Same(XYZ value, PlanPoint target) =>
                    value.DistanceTo(plan.Point(target, value.Z)) < 0.001 * paper;
                if ((result[i].Vertical && tag.TagOrientation != TagOrientation.Vertical) ||
                    !Same(tag.TagHeadPosition, route.Head) || !Same(tag.GetLeaderEnd(reference), route.End) ||
                    !tag.HasLeaderElbow(reference) || !Same(tag.GetLeaderElbow(reference), route.Bend))
                    throw new InvalidOperationException($"Revit изменил положение полки · ID {tag.Id}.");
            }
        })) return;

        for (int i = 0; i < items.Count; i++)
        {
            var choice = result![i];
            if (!field!.Clear(choice) || !field.LabelClear(choice) || field.Touching(result, i))
                plan.Issues.Add($"Проверьте пересечение выноски или полки марки отверстия · ID {items[i].Tag.Id}.");
            if (choice.Route == items[i].Route) continue;
            plan.Layout.Reserve(choice.Label);
            plan.Layout.Reserve(choice.Shelf);
            plan.Layout.Leader(choice.Route.End, choice.Route.Bend);
        }
    }

    private void IndexCoveredWalls()
    {
        using var range = plan.View.GetViewRange();
        if (plan.Document.GetElement(range.GetLevelId(PlanViewPlane.CutPlane)) is not Level level) return;
        var cut = level.ProjectElevation + range.GetOffset(PlanViewPlane.CutPlane);
        foreach (var wall in plan.Walls)
        {
            if ((modelPrint == null && printedWalls.Contains(wall.Id)) || plan.Bounds(wall) is not { } box ||
                Math.Abs(Math.Min(box.Right - box.Left, box.Top - box.Bottom) - wall.Width) > 0.001 * Paper ||
                wall.get_BoundingBox(plan.View) is not { } bounds || bounds.Max.Z >= cut - Paper) continue;
            if (modelPrint != null)
            {
                // A low wall may reappear beyond the floor covering. Require
                // one fully hidden wall and check the neighbouring edges locally.
                modelPrint.LowWalls.Add(box);
                if (!printedWalls.Contains(wall.Id)) modelPrint.Covered.Add(box);
            }
            else map.CoveredWall(box);
        }
    }

    private static PlanBox? CurtainBounds(PlanContext plan, PlanBox box)
    {
        var matches = plan.Walls.Where(w => plan.Bounds(w) == box).Take(2).ToList();
        if (matches.Count != 1 || matches[0].CurtainGrid is not { } grid) return null;
        var panels = grid.GetPanelIds();
        if (panels.Count == 0) return null;
        PlanBox? envelope = null;
        foreach (var id in panels.Concat(grid.GetMullionIds()))
        {
            if (plan.Document.GetElement(id) is not { } part || plan.Bounds(part) is not { } bounds) return null;
            envelope = envelope is { } prior
                ? new PlanBox(Math.Min(prior.Left, bounds.Left), Math.Min(prior.Bottom, bounds.Bottom),
                    Math.Max(prior.Right, bounds.Right), Math.Max(prior.Top, bounds.Top))
                : bounds;
        }
        return envelope;
    }

    private static bool InsetNumber(PlanContext plan, PlanPoint[] blocked)
    {
        var original = new HashSet<ElementId>(plan.Dimensions.Select(d => d.Id));
        foreach (var dim in new FilteredElementCollector(plan.Document, plan.View.Id)
                     .OfClass(typeof(Dimension)).Cast<Dimension>().ToList())
        {
            if (dim is SpotDimension || original.Contains(dim.Id) || dim.NumberOfSegments < 2 ||
                dim.Curve is not Line line) continue;
            var horizontal = Math.Abs(line.Direction.DotProduct(plan.View.RightDirection)) > 0.999999;
            foreach (DimensionSegment s in dim.Segments)
            {
                if (s.Value == null || s.Value > plan.Paper || !s.IsTextPositionAdjustable()) continue;
                var text = plan.Project(s.TextPosition);
                if (!blocked.Any(p => Math.Abs(p.X - text.X) + Math.Abs(p.Y - text.Y) < 12 * plan.Paper) ||
                    plan.Layout.InsetNumber(text, plan.Project(s.Origin), horizontal) is not { } target) continue;
                s.TextPosition = plan.Point(target, s.TextPosition.Z);
                return true;
            }
        }
        return false;
    }

    private static bool PrintsEdges(Element? element) => element != null &&
        PlanContext.CategoryOf(element) is BuiltInCategory.OST_Walls or BuiltInCategory.OST_Floors
            or BuiltInCategory.OST_Stairs or BuiltInCategory.OST_StairsRuns or BuiltInCategory.OST_StairsLandings
            or BuiltInCategory.OST_StairsRailing or BuiltInCategory.OST_StructuralColumns
            or BuiltInCategory.OST_StructuralFraming;

    // The 2D exporter can omit hatch strokes. A thin wall can still
    // contain an entire number at a larger drawing scale. Confirm a
    // visible edge before reserving the body of a straight linked wall.
    private List<PlanBox> LinkedCuts(ElementId id)
    {
        if (linkedCuts.TryGetValue(id, out var cuts)) return cuts;
        linkedCuts[id] = cuts = [];
        foreach (var link in plan.Links)
        {
            if (link.GetLinkDocument()?.GetElement(id) is not Wall wall ||
                wall.Width < 2.615 * Paper || wall.Location is not LocationCurve { Curve: Line line }) continue;
            var transform = link.GetTotalTransform();
            var direction = plan.Project(transform.OfVector(line.Direction));
            if (Math.Max(Math.Abs(direction.X), Math.Abs(direction.Y)) < 0.999999 ||
                wall.get_BoundingBox(null) is not { } box) continue;
            var a = plan.Project(transform.OfPoint(box.Min));
            var b = plan.Project(transform.OfPoint(box.Max));
            var bounds = PlanBox.Span(a, b);
            if (Math.Min(bounds.Right - bounds.Left, bounds.Top - bounds.Bottom) <= wall.Width + 0.1 * Paper)
                cuts.Add(bounds);
        }
        return cuts;
    }

    public RenderNodeAction OnElementBegin(ElementId id)
    {
        wallCuts = null;
        current = linkStack.Count > 0 ? linkStack.Peek().GetElement(id) : plan.Document.GetElement(id);
        if (ReadStroke != null)
            return linkStack.Count == 0 && current is Dimension or IndependentTag
                ? RenderNodeAction.Proceed : RenderNodeAction.Skip;
        // The number pass uses the model already indexed by PlanContext.
        // Only host dimensions contribute extra strokes in this pass.
        if (InternalNumbers != null)
            return linkStack.Count == 0 && current is Dimension ? RenderNodeAction.Proceed : RenderNodeAction.Skip;
        if (slabSymbols)
        {
            if (current != null || id == ElementId.InvalidElementId) return RenderNodeAction.Skip;
            links ??= plan.Links.Select(l => l.GetLinkDocument()).OfType<Document>().Distinct().ToArray();
            modelEdges = false;
            foreach (var link in links)
            {
                var element = link.GetElement(id);
                if (element is FamilyInstance item && Slab.Matches(item, Slab.Filter)) return RenderNodeAction.Proceed;
                if (element is Wall or Floor or CurveElement or FamilyInstance) modelEdges = true;
            }
            return modelEdges ? RenderNodeAction.Proceed : RenderNodeAction.Skip;
        }
        // The 2D pass can also report a linked element directly by id,
        // outside OnLinkBegin. Its id may exist in the host as well.
        // Test the visible strokes, not the rectangular area of a floor.
        modelEdges = false;
        if (current is RevitLinkInstance or Grid) return RenderNodeAction.Proceed;
        if (linkStack.Count == 0 && (current is Dimension || tags.Contains(id)))
            return RenderNodeAction.Proceed;
        modelEdges = PrintsEdges(current);
        if (!modelEdges && linkStack.Count == 0 && id != ElementId.InvalidElementId)
        {
            if (!linkedEdges.TryGetValue(id, out modelEdges))
            {
                links ??= plan.Links.Select(l => l.GetLinkDocument()).OfType<Document>().Distinct().ToArray();
                modelEdges = links.Any(d => PrintsEdges(d.GetElement(id)));
                linkedEdges.Add(id, modelEdges);
            }
        }
        if (modelEdges && (current == null || linkStack.Count > 0 && current is Wall || !PrintsEdges(current)))
            wallCuts = LinkedCuts(id);
        return modelEdges ? RenderNodeAction.Proceed : RenderNodeAction.Skip;
    }

    public void OnLineSegment(LineSegment line) => Read(line.StartPoint, line.EndPoint);
    public void OnPolylineSegments(PolylineSegments polyline)
    {
        var points = polyline.GetVertices();
        for (int i = 1; i < points.Count; i++) Read(points[i - 1], points[i]);
    }

    private void Read(XYZ from, XYZ to)
    {
        var a = plan.Project(from);
        var b = plan.Project(to);
        if (ReadStroke != null)
        {
            if (current != null) ReadStroke(current, a, b);
            return;
        }
        if (slabSymbols)
        {
            if (modelEdges) plan.Layout.LinkedInk(a, b);
            else if (Math.Abs(a.X - b.X) > 0.1 * Paper && Math.Abs(a.Y - b.Y) > 0.1 * Paper)
                plan.Layout.Boundary(a, b);
        }
        else if (current is Grid grid)
            gridSegments.Add((grid, a, b));
        else if (modelEdges)
        {
            if (current is Wall && linkStack.Count == 0) printedWalls.Add(current.Id);
            if (modelPrint != null)
            {
                modelPrint.Edges.LinkedInk(a, b);
                return;
            }
            map.Edge(a, b);
            if (wallCuts is { Count: > 0 })
            {
                var span = PlanBox.Span(a, b).Expand(0.01 * Paper);
                foreach (var cut in wallCuts)
                    if (span.Intersects(cut) && indexedCuts.Add(cut)) map.Wall(cut);
            }
        }
        else if (current is Dimension dimension)
        {
            if (InternalNumbers != null)
            {
                InternalNumbers.Stroke(RevitElementIds.GetValue(dimension.Id), a, b);
                return;
            }
            measured.Add(dimension.Id);
            map.DimensionStroke(a, b);
        }
        else if (current is IndependentTag tag)
        {
            var head = plan.Project(tag.TagHeadPosition);
            if (Math.Abs(a.Y - head.Y) > 0.01 * Paper || Math.Abs(b.Y - head.Y) > 0.01 * Paper ||
                Math.Abs(a.X + b.X - 2 * head.X) > 0.01 * Paper) return;
            widths[tag.Id] = Math.Abs(b.X - a.X) / 2;
        }
    }

    public void OnText(TextNode node)
    {
        if (ReadLabel == null && (current is not Dimension || current is SpotDimension)) return;
        bool horizontal = Math.Abs(node.BaseDirection.DotProduct(plan.View.RightDirection)) > 0.999999;
        var point = plan.Project(node.Position);
        if (current != null && ReadLabel != null)
        {
            ReadLabel(current, point, node.Width, node.FontHeight, horizontal);
            return;
        }
        if (current == null) return;
        if (InternalNumbers != null)
            InternalNumbers.Text(RevitElementIds.GetValue(current.Id), point, node.Width, node.FontHeight, horizontal);
        else map.Text(point, node.Width, node.FontHeight, horizontal);
    }

    public bool Start() => true;
    public void Finish() { }
    public bool IsCanceled() => false;
    public RenderNodeAction OnViewBegin(ViewNode node) => RenderNodeAction.Proceed;
    public void OnViewEnd(ElementId id) { }
    public RenderNodeAction OnElementBegin2D(ElementNode node) => OnElementBegin(node.ElementId);
    public void OnElementEnd2D(ElementNode node) => OnElementEnd(node.ElementId);
    public void OnElementEnd(ElementId id) { current = null; modelEdges = false; }
    public RenderNodeAction OnInstanceBegin(InstanceNode node) => RenderNodeAction.Proceed;
    public void OnInstanceEnd(InstanceNode node) { }
    public RenderNodeAction OnLinkBegin(LinkNode node)
    {
        if (!slabSymbols) linkStack.Push(node.GetDocument() ?? plan.Document);
        return RenderNodeAction.Proceed;
    }
    public void OnLinkEnd(LinkNode node) { if (linkStack.Count > 0) linkStack.Pop(); }
    public RenderNodeAction OnFaceBegin(FaceNode node) => RenderNodeAction.Skip;
    public void OnFaceEnd(FaceNode node) { }
    public void OnLight(LightNode node) { }
    public void OnMaterial(MaterialNode node) { }
    public void OnPolymesh(PolymeshTopology node) { }
    public void OnRPC(RPCNode node) { }
    public RenderNodeAction OnFaceEdge2D(FaceEdgeNode node) => RenderNodeAction.Proceed;
    public RenderNodeAction OnFaceSilhouette2D(FaceSilhouetteNode node) => RenderNodeAction.Proceed;
    public RenderNodeAction OnCurve(CurveNode node) => RenderNodeAction.Proceed;
    public RenderNodeAction OnPolyline(PolylineNode node) => RenderNodeAction.Proceed;
}
#endif
