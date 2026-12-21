using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.CurtainWallElevations;

internal static partial class CurtainAnnotation
{
    // One span per physical door. Nested leaves of a door never become independent passages.
    private static int Doors(Document doc, ViewSection view, HashSet<ElementId> keep, HashSet<ElementId> visible,
        CurtainSafety safety, IReadOnlyList<CurtainSample> samples, CurtainResult result, List<MeasuredRow> added,
        double left, double right, double bottom, double pitch, DimensionType? type)
    {
        double paper(double mm) => mm * view.Scale / Mm;
        double X(XYZ point) => (point - view.Origin).DotProduct(view.RightDirection);
        var occupied = new List<List<(double Left, double Right)>>();
        var manual = safety.Manual.OfType<Dimension>().Where(CurtainSample.Manual).ToList();
        var candidates = keep.Select(doc.GetElement).Where(CurtainSample.IsDoor).Cast<FamilyInstance>()
            .OrderBy(d => X(d.GetTransform().Origin)).ThenBy(d => d.UniqueId, StringComparer.Ordinal);
        foreach (var door in candidates)
        {
            bool nested = false;
            for (Element parent = door.SuperComponent; parent is FamilyInstance fi; parent = fi.SuperComponent)
                if (CurtainSample.IsDoor(fi) && keep.Contains(fi.Id)) { nested = true; break; }
            if (nested) continue;
            string label = "Дверь " + CurtainSample.Name(door);
            string role = CurtainRules.Door + door.UniqueId;
            try
            {
                if (!visible.Contains(door.Id) || door.IsHidden(view) || door.DesignOption != null ||
                    (view.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId() is ElementId phase &&
                     door.GetPhaseStatus(phase) is not (ElementOnPhaseStatus.Existing or ElementOnPhaseStatus.New)))
                    throw new InvalidOperationException("Проверьте фазу, вариант и видимость двери.");
                var existing = manual.FirstOrDefault(d => d.References.Cast<Reference>().Any(r => r.ElementId == door.Id));
                if (existing != null)
                {
                    if (occupied.Count == 0) occupied.Add(new());
                    occupied[0].Add((left,right));
                    throw new InvalidOperationException($"На виде сохранён ручной размер {existing.Id}. Сверьте его с планом.");
                }
                var key = CurtainSample.Configuration(door);
                var matching = samples.Where(s => s.Signature == key).ToList();
                var exact = matching.Where(s => s.Door.Id == door.Id).ToList();
                if (exact.Count > 0) matching = exact;
                if (matching.Count == 0)
                    throw new InvalidOperationException("Нет подтверждённого образца обеих границ для этой конфигурации при 90°.");
                var sample = matching.OrderByDescending(s => s.References.All(r => r.ElementId == s.Door.Id)).First();
                if (matching.Any(s => Math.Abs(s.A - sample.A) > CurtainAxisPlan.CheckMm || Math.Abs(s.B - sample.B) > CurtainAxisPlan.CheckMm))
                    throw new InvalidOperationException("Выбранные образцы задают разные границы. Уточните проход.");
                var transform = door.GetTransform();
                var profile = LocalGeometry(door);
                if (sample.Door.Id != door.Id && !profile.SequenceEqual(LocalGeometry(sample.Door)))
                    throw new InvalidOperationException("Геометрия отличается от образца. Подтвердите границы этого экземпляра.");
                if (profile.Length == 0 || sample.A < profile.Min(p => p.X) - 0.5 || sample.B > profile.Max(p => p.X) + 0.5)
                    throw new InvalidOperationException("Не подтверждены пределы двери по геометрии.");
                var bounds = CurtainRules.Project(sample.A, sample.B, X(transform.Origin) * Mm,
                    transform.BasisX.DotProduct(view.RightDirection), left * Mm, right * Mm);
                double a = bounds.Left / Mm, b = bounds.Right / Mm;
                int index = occupied.FindIndex(row => row.All(span => b + paper(4) <= span.Left || span.Right + paper(4) <= a));
                if (index < 0) index = occupied.Count;
                if (index >= 3) throw new InvalidOperationException("Нет свободного ряда под проходом.");
                double at = bottom - paper(5 + pitch * index);
                MeasuredRow? measured = null;
                string method = "прямые ссылки двери";
                try
                {
                    var pair = sample.References.Select(r => Resolve(r, sample.Door, door)).ToArray();
                    measured = TryMeasure(new[] { new Candidate(pair[0], a), new Candidate(pair[1], b) });
                }
                catch (Exception ex) when (CurtainTransactions.Local(ex))
                {
                    // The sample supplies both coordinates independently of whether a family reference transfers.
                    var ticks = new List<DetailCurve>();
                    CurtainTransactions.Trial(doc, () =>
                    {
                        foreach (double x in new[] { a, b })
                        {
                            XYZ center = view.Origin + view.RightDirection.Multiply(x) + view.UpDirection.Multiply(at);
                            var dy = view.UpDirection.Multiply(Math.Max(1 / Mm, doc.Application.ShortCurveTolerance));
                            ticks.Add(doc.Create.NewDetailCurve(view, Line.CreateBound(center - dy, center + dy)));
                        }
                        doc.Regenerate();
                        measured = Measure(doc, view, type, new[] { OnLine(ticks[0],a), OnLine(ticks[1],b) },
                            true, at, role, CurtainSample.Caption);
                        doc.Regenerate();
                        measured.Check(view);
                    });
                    safety.Add(ticks[0], CurtainRules.Tick + door.UniqueId + " L");
                    safety.Add(ticks[1], CurtainRules.Tick + door.UniqueId + " R");
                    method = "две вспомогательные линии";
                    result.Warnings.Add($"{label} — {method} ({ex.Message}). После изменений повторите обновление.");
                }
                MeasuredRow TryMeasure(Candidate[] nodes)
                {
                    MeasuredRow? row = null;
                    CurtainTransactions.Trial(doc, () =>
                    {
                        row = Measure(doc, view, type, nodes, true, at, role, CurtainSample.Caption);
                        doc.Regenerate();
                        row.Check(view);
                    });
                    return row!;
                }
                safety.Add(measured!.Dimension, role);
                added.Add(measured);
                if (index == occupied.Count) occupied.Add(new());
                occupied[index].Add((a,b));
                result.MeasuredDoors++;
                result.Details.Add($"{label} — {measured.Dimension.ValueString} ({method}, образец {sample.Source.Id}). Границы от левого края витража {(a-left)*Mm:F2} и {(b-left)*Mm:F2} мм.");
            }
            catch (Exception ex) when (CurtainTransactions.Local(ex))
            {
                if (safety.Previous.Contains(role)) throw new CurtainDoorConflict(label + " — " + ex.Message);
                result.SkippedDoors++;
                result.Warnings.Add(label + " — " + ex.Message);
            }
        }
        return occupied.Count;
    }

    private static (double X, double Y, double Z)[] LocalGeometry(FamilyInstance door)
    {
        var points = new List<XYZ>();
        var geometry = door.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine });
        if (geometry != null) ProfilePoints(geometry, door.GetTransform().Inverse, points);
        return points.Select(p => (Math.Round(p.X * Mm, 2), Math.Round(p.Y * Mm, 2), Math.Round(p.Z * Mm, 2)))
            .Distinct().OrderBy(p => p).ToArray();
    }

    private static Reference Resolve(Reference reference, FamilyInstance source, FamilyInstance target)
    {
        if (reference.ElementId != source.Id)
            throw new InvalidOperationException("В образце есть ручная линия");
        if (source.Id == target.Id) return reference;
        var name = source.GetReferenceName(reference);
        var kind = source.GetReferenceType(reference);
        if (!string.IsNullOrEmpty(name) && target.GetReferenceByName(name) is Reference named &&
            target.GetReferenceType(named) == kind) return named;
        var group = target.GetReferences(kind);
        if (group?.Count != 1 || source.GetReferences(kind)?.Count != 1)
            throw new InvalidOperationException("Нет однозначной ссылки того же назначения");
        return group[0];
    }
}
