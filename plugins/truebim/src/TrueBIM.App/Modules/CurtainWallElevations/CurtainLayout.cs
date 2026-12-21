using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.CurtainWallElevations;

internal static class CurtainLayout
{
    private const double Mm = 304.8;
    private static double Height(DimensionType? style) => Math.Max(1, (style?.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() ?? 2.5 / Mm) * Mm);
    private static double Offset(DimensionType? style) => Math.Abs(style?.get_Parameter(BuiltInParameter.TEXT_DIST_TO_LINE)?.AsDouble() ?? 0) * Mm;
    internal static double Pitch(DimensionType? style) => Math.Max(7, 2 * Height(style) + Offset(style) + 1.5);

    private sealed class Label
    {
        public readonly MeasuredRow Row;
        public readonly int Index;
        public readonly string Text;
        public readonly XYZ Origin;
        public readonly double Length;
        public readonly bool Movable;
        public string? Problem;
        public int Edge;
        private DimensionSegment? Segment => Index < 0 ? null : Row.Dimension.Segments.get_Item(Index);
        public Label(MeasuredRow row, int i, int scale)
        {
            Row = row;
            Index = i;
            var d = row.Dimension;
            var s = Segment;
            Origin = s == null ? d.Origin : s.Origin;
            Length = Math.Abs((s == null ? d.Value : s.Value) ?? 0) * Mm / scale;
            Text = s == null ? Join(d.Above, d.Prefix + d.ValueString + d.Suffix, d.Below)
                : Join(s.Above, s.Prefix + s.ValueString + s.Suffix, s.Below);
            try { Movable = s == null ? d.IsTextPositionAdjustable() : s.IsTextPositionAdjustable(); }
            catch (Exception ex) when (CurtainTransactions.Local(ex)) { Problem = ex.Message; }
        }
        private static string Join(params string[] lines) => string.Join("\n", lines.Where(x => !string.IsNullOrEmpty(x)));
        public XYZ? Leader
        {
            get
            {
                if (!Movable) return null;
                var s = Segment;
                return s == null ? Row.Dimension.LeaderEndPosition : s.LeaderEndPosition;
            }
        }
        public XYZ Position
        {
            get
            {
                if (!Movable) return Origin;
                var s = Segment;
                return (s == null ? Row.Dimension.TextPosition : s.TextPosition) ?? Origin;
            }
            set
            {
                var s = Segment;
                if (s == null) Row.Dimension.TextPosition = value;
                else s.TextPosition = value;
            }
        }
    }

    internal static void Arrange(Document doc, ViewSection view, List<MeasuredRow> rows, CurtainSafety safety,
        TextNote note, double left, double right, double bottom, double top, CurtainResult result)
    {
        double k = Mm / view.Scale;
        double X(XYZ point) => (point - view.Origin).DotProduct(view.RightDirection) * k;
        double Y(XYZ point) => (point - view.Origin).DotProduct(view.UpDirection) * k;
        XYZ Point(double x, double y) => view.Origin + view.RightDirection.Multiply(x / k) + view.UpDirection.Multiply(y / k);
        var labels = new List<Label>();
        var lines = new List<(PaperBox Box, MeasuredRow Owner)>();
        var frame = PaperBox.Bounds(left*k,bottom*k,right*k,top*k);
        var fixedBoxes = new List<PaperBox> { frame };
        var extents = new List<PaperBox> { frame };

        PaperBox? Box(Element e)
        {
            var bb = e.get_BoundingBox(view);
            if (bb == null) return null;
            var corners = (from x in new[] { bb.Min.X, bb.Max.X }
                           from y in new[] { bb.Min.Y, bb.Max.Y }
                           from z in new[] { bb.Min.Z, bb.Max.Z }
                           select bb.Transform.OfPoint(new XYZ(x,y,z))).ToList();
            return PaperBox.Bounds(corners.Min(X),corners.Min(Y),corners.Max(X),corners.Max(Y));
        }
        if (Box(note) is PaperBox title)
        {
            fixedBoxes.Add(title);
            extents.Add(title);
        }
        foreach (var e in safety.Manual)
            if (!e.IsHidden(view) && Box(e) is PaperBox box) fixedBoxes.Add(box);

        foreach (var row in rows)
        {
            var d = row.Dimension;
            if (d.NumberOfSegments == 0) labels.Add(new Label(row,-1,view.Scale));
            else for (int i = 0; i < d.NumberOfSegments; i++) labels.Add(new Label(row,i,view.Scale));
            double lo = row.Nodes[0] / view.Scale, hi = row.Nodes[row.Nodes.Length - 1] / view.Scale, at = row.At * k;
            lines.Add((row.Horizontal ? PaperBox.Bounds(lo,at,hi,at) : PaperBox.Bounds(at,lo,at,hi), row));
            foreach (double value in row.Nodes)
            {
                double x = value / view.Scale;
                lines.Add((row.Horizontal ? PaperBox.Bounds(x,at-0.8,x,bottom*k) : PaperBox.Bounds(right*k,x,at+0.8,x), row));
            }
        }

        PaperBox Read(Label item, XYZ anchor)
        {
            var style = item.Row.Dimension.DimensionType;
            bool On(BuiltInParameter id) => (style.get_Parameter(id)?.AsInteger() ?? 0) != 0;
            double height = Height(style);
            double width = Math.Max(0.7, style.get_Parameter(BuiltInParameter.TEXT_WIDTH_SCALE)?.AsDouble() ?? 1);
            if (On(BuiltInParameter.TEXT_STYLE_BOLD)) width *= 1.12;
            if (On(BuiltInParameter.TEXT_STYLE_ITALIC)) width *= 1.08;
            bool horizontal = item.Row.Horizontal;
            double offset = Offset(style);
            var box = PaperBox.Label(X(anchor),Y(anchor),horizontal,height,width,item.Text,On(BuiltInParameter.ALTERNATE_UNITS));
            return new PaperBox(box.X,box.Y,box.W + (horizontal ? 0 : offset / 2),box.H + (horizontal ? offset / 2 : 0));
        }

        var boxes = new Dictionary<Label,PaperBox>();
        void Refresh()
        {
            foreach (var item in labels)
            {
                XYZ point;
                try { point = item.Position; }
                catch (Exception ex) when (CurtainTransactions.Local(ex)) { item.Problem = ex.Message; point = item.Origin; }
                boxes[item] = Read(item, point);
                double center = item.Row.Horizontal ? X(item.Origin) : Y(item.Origin);
                double lo = item.Row.Nodes[0] / view.Scale, hi = item.Row.Nodes[item.Row.Nodes.Length - 1] / view.Scale;
                item.Edge = item.Index < 0 ? 0 : Math.Abs(center-item.Length/2-lo) < 0.1 ? -1 :
                    Math.Abs(center+item.Length/2-hi) < 0.1 ? 1 : 0;
            }
        }
        bool Collides(Label item, PaperBox box)
        {
            bool h = item.Row.Horizontal;
            double delta = h ? Math.Abs(box.X-X(item.Origin)) : Math.Abs(box.Y-Y(item.Origin));
            double along = h ? box.W : box.H;
            double cross = h ? Math.Abs(box.Y-Y(item.Origin)) : Math.Abs(box.X-X(item.Origin));
            if (item.Index >= 0 && along * 2 + 1 > item.Length && delta < item.Length/2+along+0.5 &&
                cross < (h ? box.H : box.W)+1) return true;
            return fixedBoxes.Any(x => x.Hits(box)) || boxes.Any(x => x.Key != item && x.Value.Hits(box)) ||
                lines.Any(x => x.Owner != item.Row && x.Box.Hits(box,0.5));
        }
        Refresh();
        foreach (var item in labels.OrderBy(l => l.Length).ThenBy(l => l.Row.Horizontal ? 0 : 1))
        {
            if (!item.Movable || item.Problem != null || !Collides(item,boxes[item])) continue;
            bool h = item.Row.Horizontal;
            bool door = item.Row.Role.StartsWith(CurtainRules.Door,StringComparison.Ordinal);
            var start = Read(item,item.Origin);
            int attempts = 0;
            foreach (var pos in start.Candidates(h,item.Edge,item.Length,door))
            {
                if (Collides(item,pos)) continue;
                if (++attempts > 6) break;
                var before = boxes.ToDictionary(p => p.Key, p => p.Value);
                try
                {
                    bool leader = false;
                    CurtainTransactions.Trial(doc, () =>
                    {
#if REVIT2022_OR_GREATER
                        try { item.Row.Dimension.HasLeader = true; leader = item.Row.Dimension.HasLeader; }
                        catch (Exception ex) when (CurtainTransactions.Local(ex)) { leader = false; }
#endif
                        item.Position = Point(pos.X,pos.Y);
                        doc.Regenerate();
                        Refresh();
                        var actual = boxes[item];
                        if (Math.Abs(actual.X-pos.X) > 0.25 || Math.Abs(actual.Y-pos.Y) > 0.25 || Collides(item,actual) ||
                            before.Any(p => p.Key != item && (Math.Abs(p.Value.X-boxes[p.Key].X)>0.1 ||
                                                               Math.Abs(p.Value.Y-boxes[p.Key].Y)>0.1)))
                            throw new InvalidOperationException("Revit изменил позицию текста или соседних значений.");
                        item.Row.Check(view);
                    });
                    try { item.Problem = leader && item.Leader != null ? null : "Не удалось подтвердить штатную выноску."; }
                    catch (Exception ex) when (CurtainTransactions.Local(ex)) { item.Problem = ex.Message; }
                    break;
                }
                catch (Exception ex) when (CurtainTransactions.Local(ex))
                {
                    item.Problem = ex.Message;
                    Refresh();
                }
            }
        }
        Refresh();
        foreach (var item in labels)
        {
            extents.Add(boxes[item]);
            try
            {
                if (item.Movable && item.Position.DistanceTo(item.Origin) > 1 / k && item.Leader is XYZ end)
                    extents.Add(new PaperBox(X(end), Y(end), 0, 0));
            }
            catch (Exception ex) when (CurtainTransactions.Local(ex))
            { item.Problem = "Выноска недоступна. " + ex.Message; }
            if (item.Problem == null && !Collides(item,boxes[item])) continue;
            result.TextConflicts++;
            result.Warnings.Add($"{item.Row.Role}, сегмент {Math.Max(1,item.Index+1)} «{item.Text.Replace("\n"," ")}». " +
                (item.Problem ?? (item.Movable ? "Возможно наложение." : "Для типа недоступен перенос текста.")) +
                " Проверьте и разнесите вручную.");
        }

        extents.AddRange(lines.Select(x => x.Box));
        var min = Point(extents.Min(x => x.X-x.W)-2,extents.Min(x => x.Y-x.H)-2);
        var max = Point(extents.Max(x => x.X+x.W)+2,extents.Max(x => x.Y+x.H)+2);
        CurtainAnnotation.ExpandCrop(view,min,max);
        doc.Regenerate();
        if (view.CropBoxActive)
        {
            var crop = view.CropBox;
            var a = crop.Transform.Inverse.OfPoint(min);
            var b = crop.Transform.Inverse.OfPoint(max);
            var mgr = view.GetCropRegionShapeManager();
            bool annotation = view.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE)?.AsInteger() == 1;
            bool Fits(double l,double r,double low,double high) => a.X >= crop.Min.X-l-1e-6 && a.Y >= crop.Min.Y-low-1e-6 &&
                b.X <= crop.Max.X+r+1e-6 && b.Y <= crop.Max.Y+high+1e-6;
            if (!Fits(0,0,0,0) || (annotation && !Fits(mgr.LeftAnnotationCropOffset,mgr.RightAnnotationCropOffset,
                    mgr.BottomAnnotationCropOffset,mgr.TopAnnotationCropOffset)))
                throw new InvalidOperationException("Проверьте границы обрезки модели и аннотаций.");
        }
    }
}
