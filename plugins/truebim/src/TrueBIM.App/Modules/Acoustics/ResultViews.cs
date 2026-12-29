using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Color = Autodesk.Revit.DB.Color;

namespace TrueBIM.App.Modules.Acoustics;

internal static class ResultViews
{
    // Tessellated Room boundaries contain arbitrary splits at the ends of finish walls.
    // Remove redundant vertices on straight runs before asking Revit to validate the sketch.
    private static CurveLoop? Outline(IEnumerable<XYZ> points, double tolerance)
    {
        var verts = points.ToList();
        for (int i = verts.Count - 1; i >= 0 && verts.Count >= 3; i--)
        {
            XYZ a = verts[(i + verts.Count - 1) % verts.Count], p = verts[i], b = verts[(i + 1) % verts.Count];
            var ap = p - a;
            var pb = b - p;
            if (ap.GetLength() < tolerance || pb.GetLength() < tolerance ||
                (ap.DotProduct(pb) > 0 && ap.CrossProduct(pb).GetLength() < 1e-6 * (ap + pb).GetLength()))
                verts.RemoveAt(i);
        }
        if (verts.Count < 3) return null;
        var loop = new CurveLoop();
        for (int i = 0; i < verts.Count; i++)
        {
            var a = verts[i];
            var b = verts[(i + 1) % verts.Count];
            if (a.DistanceTo(b) < tolerance) return null;
            loop.Append(Line.CreateBound(a, b));
        }
        return loop;
    }

    // Dedicated plan when a host level exists, otherwise a scaled drafting diagram for linked levels.
    public static string Create(UIDocument ui, Study study, List<Assessment> results, Action<string> progress)
    {
        Document doc = ui.Document;
        var rooms = study.Rooms.ToDictionary(x => x.Key);
        var groups = results.GroupBy(x => x.Pair.To).Select(g => (room: rooms[g.Key], worst: g.OrderByDescending(x => x.Verdict).First()))
            .GroupBy(x => (x.room.Level, z: Math.Round(x.room.Base, 2))).ToList();
        if (groups.Count == 0) throw new FormatException("Нет помещений для окраски.");
        var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToArray();
        var types = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().ToList();
        var plan = types.FirstOrDefault(x => x.ViewFamily == ViewFamily.FloorPlan);
        var draft = types.FirstOrDefault(x => x.ViewFamily == ViewFamily.Drafting);
        var baseFill = new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>().FirstOrDefault()
            ?? throw new InvalidOperationException("В проекте нет типа цветовой области.");
        var solid = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>()
            .First(x => x.GetFillPattern().IsSolidFill);
        var text = doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
        var views = new List<View>();
        var exceptions = new List<string>();
        using var tx = new Transaction(doc, "TrueBIM · планы звукоизоляции");
        tx.Start();
        try
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var fills = new Dictionary<Verdict, ElementId>();
            foreach (var v in new[] { Verdict.Pass, Verdict.Review, Verdict.Exceeded })
            {
                var t = (FilledRegionType)baseFill.Duplicate($"TrueBIM Acoustic {stamp} {v}");
                t.ForegroundPatternId = solid.Id;
                t.ForegroundPatternColor = v == Verdict.Pass ? new Color(146, 219, 182) : v == Verdict.Review ? new Color(255, 215, 120) : new Color(252, 145, 145);
                t.IsMasking = false;
                fills[v] = t.Id;
            }
            foreach (var g in groups)
            {
                var lev = levels.OrderBy(x => Math.Abs(x.ProjectElevation * .3048 - g.Key.z)).FirstOrDefault();
                View view = lev != null && plan != null && Math.Abs(lev.ProjectElevation * .3048 - g.Key.z) < .5
                    ? ViewPlan.Create(doc, plan.Id, lev.Id)
                    : ViewDrafting.Create(doc, draft?.Id ?? throw new InvalidOperationException("Нет уровня или типа чертёжного вида."));
                view.Name = $"Звукоизоляция {stamp} · {views.Count + 1:D2} · {g.Key.z:0.##} м";
                view.ViewTemplateId = ElementId.InvalidElementId;
                view.Scale = 100;
                views.Add(view);
                double z = view is ViewPlan ? lev!.ProjectElevation : 0;
                XYZ Place(XY p) => new(p.X / .3048, p.Y / .3048, z);
                foreach (var (room, r) in g)
                {
                    progress($"План {views.Count} · {room.Name}");
                    bool TryFill(IEnumerable<IEnumerable<XY>> contours)
                    {
                        using var sub = new SubTransaction(doc);
                        sub.Start();
                        try
                        {
                            var loops = contours.Select(l => Outline(l.Select(Place), doc.Application.ShortCurveTolerance)).ToList();
                            if (loops.Count == 0 || loops.Any(l => l == null)) return false;
                            FilledRegion.Create(doc, fills[r.Verdict], view.Id, loops.Cast<CurveLoop>().ToList());
                            return sub.Commit() == TransactionStatus.Committed;
                        }
                        catch (Autodesk.Revit.Exceptions.ArgumentException) { return false; }
                        finally { if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack(); }
                    }
                    var tri = room.Footprint.OrderByDescending(t => Tri.Area(t.Points())).First();
                    bool full = TryFill(room.Loops);
                    if (!full)
                    {
                        // Keep the remaining rooms usable even when a self-touching outline fails.
                        // Only an interior symbol is drawn, never a misleading bounding rectangle.
                        var center = (tri.A + tri.B + tri.C) * (1.0 / 3);
                        var symbol = tri.Points().Select(p => center + (p - center) * .35).ToArray();
                        bool marked = TryFill(new[] { symbol });
                        exceptions.Add(room.Label + (marked ? " (цветовая метка)" : " (только подпись)"));
                    }
                    var anchor = Place((tri.A + tri.B + tri.C) * (1.0 / 3));
                    var label = room.Name + "\n" + r.Status + (r.Total.HasValue ? " · " + Spectrum.F(r.Total) + " дБА" : "");
                    TextNote.Create(doc, view.Id, anchor, label + (full ? "" : "\nПроверить контур"), text);
                }
            }
            if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit не принял изменения.");
        }
        catch
        {
            if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
            throw;
        }
        var names = string.Join(Environment.NewLine, views.Select(v => v.Name));
        if (exceptions.Count > 0)
            names += $"\nНеполная заливка ({exceptions.Count}) · " + string.Join(", ", exceptions.Take(3));
        return names;
    }
}
