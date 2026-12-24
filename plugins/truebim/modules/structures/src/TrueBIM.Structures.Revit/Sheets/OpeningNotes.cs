using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace TrueBIM.Structures.Revit.Sheets
{
    internal sealed partial class DetailPlanner
    {
        private readonly HashSet<Tuple<long,long>> leaders = new HashSet<Tuple<long,long>>();

        private bool Reserve(XYZ point)
        {
            return leaders.Add(Tuple.Create((long)Math.Round(point.DotProduct(right)/Mm),
                                          (long)Math.Round(point.DotProduct(up)/Mm)));
        }

        // Match top and bottom inner loops. A blind recess cannot be labelled as a through opening.
        private void Openings(Floor slab)
        {
            var top = Loops(slab,HostObjectUtils.GetTopFaces(slab));
            if (top.Count == 0) return;
            var bottom = Loops(slab,HostObjectUtils.GetBottomFaces(slab));
            ElementId style = doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
            foreach (var hole in top)
            {
                if (!bottom.Any(b => b.Matches(hole))) continue;
                var point = hole.Center + normal * (plane - hole.Center.DotProduct(normal));
                if (!Reserve(point)) continue;
                string label = "Отв. " + hole.Label;
                var at = Math.Round(point.DotProduct(right)/Mm) + " / " + Math.Round(point.DotProduct(up)/Mm);
                result.Add(new IssueRow {
                    Number = "Отверстие", Title = "Плита " + slab.Id.NumericValue() + " · " + at, Proposed = label,
                    Hint = "По контурам верха и низа, мм. Текстовая выноска. При изменении размеров исправьте текст вручную.",
                    Failure = style == ElementId.InvalidElementId ? "В проекте отсутствует тип текста." : null,
                    Write = s => {
                        var where = point + (right + up)*(s.Distance * scale * Mm + hole.Radius);
                        var note = TextNote.Create(doc,view.Id,where,label,style);
                        var tip = note.AddLeader(TextNoteLeaderTypes.TNLT_STRAIGHT_L);
                        tip.End = point;
                    }
                });
            }
        }

        private sealed class Opening
        {
            internal XYZ Center;
            internal double Radius;
            internal string Label;
            internal XYZ[] Corners;
            internal bool Matches(Opening other)
            {
                double x = Center.X - other.Center.X, y = Center.Y - other.Center.Y;
                const double tolerance = 0.1*Mm;
                if (x*x+y*y > tolerance*tolerance || Math.Abs(Radius-other.Radius) > tolerance ||
                    (Corners == null) != (other.Corners == null)) return false;
                return Corners == null || Corners.All(c => other.Corners.Any(p =>
                    Math.Abs(c.X-p.X) < tolerance && Math.Abs(c.Y-p.Y) < tolerance));
            }
        }

        private static List<Opening> Loops(Floor slab, IList<Reference> references)
        {
            var result = new List<Opening>();
            foreach (var reference in references)
            {
                var face = slab.GetGeometryObjectFromReference(reference) as PlanarFace;
                if (face == null || Math.Abs(face.FaceNormal.Z) < 1-Epsilon) continue;
                // Never label an external boundary even if face orientation is reversed.
                var contours = face.GetEdgesAsCurveLoops();
                if (contours.Count < 2) continue;
                var outer = contours.OrderByDescending(Area).First();
                foreach (var loop in contours)
                {
                    if (loop == outer || loop.IsOpen() || loop.IsCounterclockwise(face.FaceNormal)) continue;
                    var curves = loop.ToList();
                    if (curves.Count > 0 && curves.All(e => e is Arc))
                    {
                        var circle = (Arc)curves[0];
                        var r = circle.Radius;
                        if (!curves.Cast<Arc>().All(c => c.Center.DistanceTo(circle.Center) <= 0.1*Mm &&
                            Math.Abs(c.Radius-r) <= 0.1*Mm) ||
                            Math.Abs(curves.Sum(c=>c.Length)-2*Math.PI*r) > 0.1*Mm) continue;
                        result.Add(new Opening { Center = circle.Center, Radius = r,
                            Label = "Ø" + (2*r/Mm).ToString("0.#") });
                    }
                    else if (curves.Count == 4 && curves.All(e => e is Line))
                    {
                        var lines = curves.Cast<Line>().ToArray();
                        if (!Parallel(lines[0].Direction,lines[2].Direction) ||
                            !Parallel(lines[1].Direction,lines[3].Direction) ||
                            Math.Abs(lines[0].Direction.DotProduct(lines[1].Direction)) > Epsilon) continue;
                        var corners = lines.Select(c => c.GetEndPoint(0)).ToArray();
                        double min = Math.Min(lines[0].Length,lines[1].Length);
                        double max = Math.Max(lines[0].Length,lines[1].Length);
                        result.Add(new Opening { Center = 0.5 * (corners[0] + corners[2]), Corners = corners,
                            Radius = Math.Sqrt(min*min+max*max)*0.5,
                            Label = (min/Mm).ToString("0.#") + "×" + (max/Mm).ToString("0.#") });
                    }
                }
            }
            return result;
        }

        private static double Area(CurveLoop loop)
        {
            double area = 0;
            XYZ origin = null;
            foreach (var curve in loop)
            {
                var path = curve.Tessellate();
                if (path.Count == 0) continue;
                if (origin == null) origin = path[0];
                for (int i=1;i<path.Count;++i)
                    area += (path[i-1]-origin).CrossProduct(path[i]-origin).Z;
            }
            return Math.Abs(area)*0.5;
        }
    }
}
