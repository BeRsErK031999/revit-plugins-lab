using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Canvas = System.Windows.Controls.Canvas;
using Stroke = System.Windows.Shapes.Line;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Text = System.Windows.Controls.TextBlock;

namespace TrueBIM.Structures.Revit.Sheets
{
    // Geometry and references stay inside this command. No document calls from preview handlers.
    internal sealed partial class DetailPlanner
    {
        private const double Mm = 1.0 / 304.8;
        private const double Epsilon = 1e-7;
        private readonly Document doc;
        private readonly ViewPlan view;
        private readonly List<Element> selected;
        private readonly List<IssueRow> result = new List<IssueRow>();
        private readonly List<Axis> axes = new List<Axis>();
        private readonly HashSet<string> dimensions = new HashSet<string>();
        private readonly HashSet<long> tagged = new HashSet<long>(), spotted = new HashSet<long>();
        private readonly int scale;
        private readonly XYZ up, right, normal;
        private readonly double plane;

        private sealed class Axis
        {
            internal Grid Element;
            internal XYZ Start, End, Along;
            internal bool Vertical, Reverse;
        }

        private sealed class Station
        {
            internal double At;
            internal Reference Reference;
            internal bool Datum;
        }

        private sealed class Side
        {
            internal XYZ Origin, Normal, Interior;
            internal Reference Reference;
            internal double Area;
        }

        internal DetailPlanner(UIDocument ui)
            : this(ui.Document, ui.Document.ActiveView as ViewPlan, ui.Selection.GetElementIds()) { }

        internal DetailPlanner(Document document, ViewPlan plan, IEnumerable<ElementId> selection)
        {
            doc = document;
            view = plan;
            if (view == null || !view.IsValidObject || !view.Document.Equals(doc) ||
                view.IsTemplate || view.ViewType == ViewType.AreaPlan ||
                !FilteredElementCollector.IsViewValidForElementIteration(doc,view.Id))
                throw new InvalidOperationException("Откройте план этажа, перекрытия или конструкций.");
            scale = view.Scale;
            up = view.UpDirection;
            right = view.RightDirection;
            normal = right.CrossProduct(up).Normalize();
            plane = view.GenLevel == null ? 0 : normal.Z * view.GenLevel.ProjectElevation;
            selected = selection.Select(doc.GetElement).Where(e => e != null).ToList();
        }

        internal List<IssueRow> Read()
        {
            ReadAnnotations();
            var chosen = new HashSet<long>(selected.OfType<Grid>().Select(g => g.Id.NumericValue()));
            foreach (Grid g in new FilteredElementCollector(doc,view.Id).OfClass(typeof(Grid)))
            {
                if (g.IsCurved) continue;
                var curve = g.GetCurvesInView(DatumExtentType.ViewSpecific,view).OfType<Line>().FirstOrDefault();
                if (curve == null || !curve.IsBound) continue;
                var dir = curve.Direction.Normalize();
                if (Math.Abs(dir.DotProduct(normal)) > Epsilon) continue;
                bool vertical = Math.Abs(dir.DotProduct(up)) >= Math.Abs(dir.DotProduct(right));
                var model = g.Curve as Line;
                if (model == null) continue;
                axes.Add(new Axis {
                    Element = g, Start = curve.GetEndPoint(0), End = curve.GetEndPoint(1),
                    Along = dir, Vertical = vertical,
                    Reverse = model.Direction.DotProduct(vertical ? up : right) < 0
                });
            }
            if (selected.Count == 0 || chosen.Count > 0) GridActions(chosen);
            foreach (var e in selected.OrderBy(x => x.Id.NumericValue()))
            {
                var dim = e as Dimension;
                if (dim != null && !(dim is SpotDimension)) ShiftText(dim);
                else if (e is Floor || e is Wall || (e is FamilyInstance && e.Category != null &&
                    e.Category.Id.NumericValue() == (long)BuiltInCategory.OST_StructuralColumns)) Structure(e);
            }
            return result;
        }

        private void ReadAnnotations()
        {
            if (selected.OfType<Floor>().Any())
            {
                foreach (TextNote note in new FilteredElementCollector(doc,view.Id).OfClass(typeof(TextNote)))
                    foreach (var leader in note.GetLeaders()) Reserve(leader.End);
            }
            foreach (Dimension d in new FilteredElementCollector(doc,view.Id).OfClass(typeof(Dimension)))
            {
                if (!d.AreReferencesAvailable) continue;
                var refs = d.References;
                if (refs == null) continue;
                if (d is SpotDimension)
                {
                    foreach (Reference r in refs) spotted.Add(r.ElementId.NumericValue());
                }
                else if (refs.Size > 1)
                    dimensions.Add(Signature(refs.Cast<Reference>()));
            }
            foreach (IndependentTag tag in new FilteredElementCollector(doc,view.Id).OfClass(typeof(IndependentTag)))
                foreach (var id in tag.GetTaggedLocalElementIds()) tagged.Add(id.NumericValue());
        }

        private string Signature(IEnumerable<Reference> refs)
        {
            return string.Join("|", refs.Select(r => doc.GetElement(r.ElementId) is Grid
                ? "g" + r.ElementId.NumericValue() : r.ConvertToStableRepresentation(doc)).OrderBy(v => v, StringComparer.Ordinal));
        }

        private void GridActions(HashSet<long> chosen)
        {
            var applicable = axes.Where(a => chosen.Count == 0 || chosen.Contains(a.Element.Id.NumericValue())).ToList();
            while (applicable.Count > 0)
            {
                var seed = applicable[0];
                var along = Positive(seed.Along,seed.Vertical ? up : right);
                var across = Positive(along.CrossProduct(normal),seed.Vertical ? right : up);
                var family = applicable.Where(a => Parallel(a.Along,along)).ToList();
                applicable.RemoveAll(a => Parallel(a.Along,along));
                var stations = family.Select(a => new Station { Reference = new Reference(a.Element),
                    At = a.Start.DotProduct(across), Datum = true });
                double lo = family.Min(a => Math.Min(a.Start.DotProduct(along),a.End.DotProduct(along)));
                double hi = family.Max(a => Math.Max(a.Start.DotProduct(along),a.End.DotProduct(along)));
                string title = string.Join(", ", family.OrderBy(a => a.Start.DotProduct(across)).Select(a => a.Element.Name));
                Chain("Оси",title,stations,across,along,lo,hi,seed.Vertical);
                var marks = family.Where(a => !a.Element.Pinned &&
                    a.Element.HasBubbleInView(DatumEnds.End0,view) && a.Element.HasBubbleInView(DatumEnds.End1,view)).ToArray();
                if (marks.Length > 0)
                {
                    result.Add(new IssueRow {
                        Number = "Марки", Title = string.Join(", ", marks.Select(a => a.Element.Name)),
                        Hint = "Символы осей на активном плане. Закреплённые оси пропущены.",
                        Describe = s => new[] { "Обе стороны", "Слева и снизу", "Справа и сверху", "Скрыть" }[s.Ends],
                        Write = s => {
                            foreach (var mark in marks)
                            {
                                Bubble(mark.Element,mark.Reverse ? DatumEnds.End1 : DatumEnds.End0, s.Ends == 0 || s.Ends == 1);
                                Bubble(mark.Element,mark.Reverse ? DatumEnds.End0 : DatumEnds.End1, s.Ends == 0 || s.Ends == 2);
                            }
                        }
                    });
                }
            }
        }

        private void Bubble(Grid g, DatumEnds end, bool visible)
        {
            if (g.IsBubbleVisibleInView(end,view) == visible) return;
            if (visible) g.ShowBubbleInView(end,view);
            else g.HideBubbleInView(end,view);
        }

        private void Structure(Element host)
        {
            var box = host.get_BoundingBox(view);
            if (box == null) return;
            var center = 0.5 * (box.Min + box.Max);
            var solids = new List<Side>();
            using (var options = new Options { View = view, ComputeReferences = true })
            {
                var geometry = host.get_Geometry(options);
                if (geometry != null) ReadFaces(geometry, Transform.Identity, solids);
            }
            if (host is Floor) Openings((Floor)host);
            var flat = solids.Where(f => Math.Abs(f.Normal.DotProduct(normal)) < Epsilon).ToList();
            var top = solids.Where(f => f.Normal.Z > 1 - Epsilon && f.Interior != null)
                .OrderByDescending(f => f.Origin.Z).ThenByDescending(f => f.Area).FirstOrDefault();
            var point = top == null ? center : top.Interior;
            string label = host is Floor ? "Плита" : host is Wall ? "Стена" : "Колонна";
            string caption = label + " · " + host.Id.NumericValue();
            if (flat.Count != 0)
            {
                var first = flat.OrderByDescending(f => f.Area).First().Normal.Normalize();
                var other = first.CrossProduct(normal).Normalize();
                var x = Positive(Math.Abs(first.DotProduct(right)) >= Math.Abs(other.DotProduct(right))
                    ? first : other, right);
                var y = Positive(normal.CrossProduct(x), up);
                var xs = FaceStations(flat, x);
                var ys = FaceStations(flat, y);
                if (xs.Count >= 2 && ys.Count >= 2)
                {
                    var x0 = xs.Min(p => p.At); var x1 = xs.Max(p => p.At);
                    var y0 = ys.Min(p => p.At); var y1 = ys.Max(p => p.At);
                    NearestAxis(xs,x,y,x0,x1,y0,y1);
                    NearestAxis(ys,y,x,y0,y1,x0,x1);
                    Chain("Размеры",caption + " · X",xs,x,y,y0,y1,true);
                    Chain("Размеры",caption + " · Y",ys,y,x,x0,x1,false);
                }
            }
            if (!tagged.Contains(host.Id.NumericValue()))
                result.Add(new IssueRow {
                    Number = "Марка", Title = caption, Proposed = "По категории",
                    Hint = "В проекте должна быть загружена подходящая марка.",
                    Write = s => {
                        var head = point + right * (s.Distance * scale * Mm) + up * (s.Distance * scale * Mm);
                        if (IndependentTag.Create(doc,view.Id,new Reference(host),true,TagMode.TM_ADDBY_CATEGORY,
                                                  TagOrientation.Horizontal,head) == null)
                            throw new InvalidOperationException("Не создана марка " + caption);
                    }
                });
            if (host is Floor && top != null && !spotted.Contains(host.Id.NumericValue()))
                result.Add(new IssueRow {
                    Number = "Отметка", Title = caption, Proposed = "Верх плиты",
                    Hint = "Высотная отметка с выноской на горизонтальной верхней грани.",
                    Write = s => {
                        var bend = point - right * (s.Distance * scale * Mm) + up * (s.Distance * scale * Mm);
                        if (doc.Create.NewSpotElevation(view,top.Reference,point,bend,bend - right * (8 * scale * Mm),point,true) == null)
                            throw new InvalidOperationException("Не создана отметка " + caption);
                    }
                });
        }

        private static void ReadFaces(GeometryElement geometry, Transform tr, List<Side> output)
        {
            foreach (var obj in geometry)
            {
                var instance = obj as GeometryInstance;
                if (instance != null)
                {
                    var symbol = instance.GetSymbolGeometry();
                    if (symbol != null) ReadFaces(symbol,tr.Multiply(instance.Transform),output);
                    continue;
                }
                var solid = obj as Solid;
                if (solid == null || solid.Faces.Size < 4 || solid.Volume <= 0) continue;
                foreach (var face in solid.Faces.OfType<PlanarFace>())
                {
                    if (face.Reference == null) continue;
                    var n = tr.OfVector(face.FaceNormal).Normalize();
                    var f = new Side { Origin = tr.OfPoint(face.Origin), Normal = n, Reference = face.Reference, Area = face.Area };
                    if (n.Z > 1 - Epsilon)
                    {
                        var mesh = face.Triangulate();
                        double area = 0;
                        for (int i = 0; i < mesh.NumTriangles; ++i)
                        {
                            var t = mesh.get_Triangle(i);
                            var a = t.get_Vertex(0); var b = t.get_Vertex(1); var c = t.get_Vertex(2);
                            double size = (b-a).CrossProduct(c-a).GetLength();
                            if (size <= area) continue;
                            area = size;
                            f.Interior = tr.OfPoint((a+b+c) / 3.0);
                        }
                    }
                    output.Add(f);
                }
            }
        }

        private static List<Station> FaceStations(IEnumerable<Side> faces, XYZ direction)
        {
            return faces.Where(f => Parallel(f.Normal,direction)).Select(f =>
                new Station { Reference = f.Reference, At = f.Origin.DotProduct(direction) }).ToList();
        }

        private void NearestAxis(List<Station> points, XYZ direction, XYZ along,
                                 double start, double end, double low, double high)
        {
            const double range = 10000 * Mm;
            var axis = axes.Where(a => Parallel(a.Along,along) &&
                Math.Min(a.Start.DotProduct(along),a.End.DotProduct(along)) <= high &&
                Math.Max(a.Start.DotProduct(along),a.End.DotProduct(along)) >= low)
                .OrderBy(a => Math.Abs(a.Start.DotProduct(direction) - (start+end)*0.5)).FirstOrDefault();
            if (axis == null) return;
            double pos = axis.Start.DotProduct(direction);
            if (pos < start-range || pos > end+range || points.Any(p => Math.Abs(p.At-pos) <= 0.5*Mm)) return;
            points.Add(new Station { Reference = new Reference(axis.Element), At = pos, Datum = true });
        }

        private void Chain(string number, string label, IEnumerable<Station> input, XYZ across, XYZ along,
                           double lower, double upper, bool horizontal)
        {
            var points = SheetRules.DistinctStations(input, p => p.At, 0.5 * Mm);
            if (points.Count < 2) return;
            var refs = points.Select(p => p.Reference).ToList();
            if (!dimensions.Add(Signature(refs))) return;
            var first = points.First().At; var last = points.Last().At;
            if (last-first <= doc.Application.ShortCurveTolerance) return;
            double length = Math.Round((last - first) / Mm,1);
            result.Add(new IssueRow {
                Number = number, Title = label, Selected = true,
                Hint = "Цепочка по плоским параллельным граням или осям. Интервалов " + (points.Count-1) +
                    " · общий размер " + length + " мм · масштаб 1:" + scale,
                Describe = s => length + " мм · " + (horizontal ? (s.Opposite ? "снизу" : "сверху") :
                                                       (s.Opposite ? "справа" : "слева")),
                Draw = (canvas,s) => DrawChain(canvas, points, horizontal, s, upper-lower, scale),
                Write = s => {
                    double offset = s.Distance * scale * Mm;
                    double coord = horizontal != s.Opposite ? upper + offset : lower - offset;
                    var origin = along * coord + normal * plane;
                    var arr = new ReferenceArray();
                    foreach (var r in refs) arr.Append(r);
                    var line = Line.CreateBound(origin + across * first, origin + across * last);
                    var created = doc.Create.NewDimension(view, line, arr);
                    if (created == null || created.References.Size != refs.Count)
                        throw new InvalidOperationException("Проверьте привязки размера «" + label + "».");
                }
            });
        }

        private void ShiftText(Dimension dim)
        {
            var line = dim.Curve as Line;
            if (line == null || dim.Pinned || dim.OwnerViewId != view.Id) return;
            var moves = new List<Action<double>>();
            double threshold = 8.0 * scale * Mm;
            var direction = normal.CrossProduct(line.Direction).Normalize();
            var lift = Positive(direction,Math.Abs(direction.DotProduct(up)) >= 0.5 ? up : right);
            if (dim.NumberOfSegments == 0)
            {
                if (dim.IsTextPositionAdjustable() && dim.Value.HasValue && dim.Value.Value < threshold)
                    moves.Add(distance => dim.TextPosition = dim.Origin + lift * distance);
            }
            else
            {
                int step = 0;
                foreach (DimensionSegment piece in dim.Segments)
                {
                    if (!piece.IsTextPositionAdjustable() || !piece.Value.HasValue || piece.Value.Value >= threshold) continue;
                    var shift = lift * ((step++ % 2) == 0 ? 1 : -1);
                    moves.Add(distance => piece.TextPosition = piece.Origin + shift * distance);
                }
            }
            if (moves.Count == 0) return;
            result.Add(new IssueRow {
                Number = "Текст", Title = "Размер · " + dim.Id.NumericValue(), Proposed = "Сдвиг подписей · " + moves.Count,
                Hint = "Короткие интервалы до 8 мм на бумаге. Ручные позиции подписей заменяются.",
                Write = s => { foreach (var set in moves) set(s.Distance * scale * Mm); }
            });
        }

        private static XYZ Positive(XYZ direction, XYZ basis) { return direction.DotProduct(basis) >= 0 ? direction : -direction; }
        private static bool Parallel(XYZ a, XYZ b) { return a.CrossProduct(b).GetLength() < Epsilon; }

        private static void DrawChain(Canvas plot, List<Station> stations, bool horizontal, Settings s, double span, int viewScale)
        {
            double w = plot.ActualWidth, h = plot.ActualHeight;
            if (w < 80 || h < 80) return;
            double mid = horizontal ? h/2 : w/2;
            double sign = s.Opposite ? 1 : -1;
            double near = mid - sign * 7, far = mid - sign * 37;
            double length = horizontal ? w - 60 : h - 24;
            double start = horizontal ? 30 : 12;
            double first = stations[0].At, last = stations.Last().At;
            double shift = Math.Min(43,Math.Max(12,s.Distance * viewScale * Mm * 32 / Math.Max(span,0.001)));
            double level = near + sign * shift;
            Action<double,double,double,double,Brush> line = (x1,y1,x2,y2,stroke) =>
                plot.Children.Add(new Stroke { X1 = horizontal ? x1 : y1, X2 = horizontal ? x2 : y2,
                    Y1 = horizontal ? y1 : h-x1, Y2 = horizontal ? y2 : h-x2, Stroke = stroke, StrokeThickness = 1.25 });
            line(start,level,start+length,level,Brushes.RoyalBlue);
            line(start,near,start+length,near,Brushes.LightSlateGray);
            line(start,far,start+length,far,Brushes.LightSlateGray);
            foreach (Station station in stations)
            {
                double offset = start + length * (station.At-first) / (last-first);
                line(offset,far,offset,level + sign*5,station.Datum ? Brushes.Teal : Brushes.SlateGray);
                line(offset-3,level+3,offset+3,level-3,Brushes.RoyalBlue);
            }
            var legend = new Text { Text = s.Distance + " мм  ·  1:" + viewScale, Foreground = Brushes.MidnightBlue, FontSize = 12 };
            Canvas.SetLeft(legend, 8);
            Canvas.SetTop(legend, horizontal && sign < 0 ? h-20 : 2);
            plot.Children.Add(legend);
        }
    }
}
