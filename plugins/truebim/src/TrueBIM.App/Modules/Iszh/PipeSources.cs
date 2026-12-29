using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using TrueBIM.App.Modules.PlanAnnotations;

namespace TrueBIM.App.Modules.Iszh;

// The user chooses every non-central or replacement witness explicitly.
// No dimension or group is edited to obtain a reference.
internal sealed class PipeSources(PlanContext plan, XYZ origin, XYZ normal,
    Func<Pipe, double, double, int> chooseEnd, Func<string, string[], bool, int[]> choose)
{
    private readonly HashSet<ElementId> visible = new(new FilteredElementCollector(plan.Document, plan.View.Id)
        .WherePasses(new ElementMulticategoryFilter(PipeWitness.Categories)).WhereElementIsNotElementType().ToElementIds());

    private double Station(XYZ p) => (p - origin).DotProduct(normal);
    private static double Mm(double v) => Math.Abs(v) * 304.8;

    public IEnumerable<Element> Members(IEnumerable<Element> selected)
    {
        foreach (var e in selected)
        {
            if (e is not Group group)
            {
                if (e is not RevitLinkInstance) yield return e;
                continue;
            }

            var members = group.GetMemberIds().Where(visible.Contains).Select(plan.Document.GetElement)
                .Where(PipeWitness.Supports).Select(m =>
                {
                    var p = m.Location switch
                    {
                        LocationPoint location => location.Point,
                        LocationCurve curve => curve.Curve.Evaluate(0.5, true),
                        _ => null
                    };
                    string name = m is FamilyInstance fi ? fi.Symbol.FamilyName : m.Name;
                    return (Element: m, Point: p, Name: name);
                }).Where(t => t.Point != null).OrderBy(t => Station(t.Point!)).ToList();
            if (members.Count == 0)
            {
                plan.Issues.Add($"В группе {group.Id} нет видимых элементов ВК.");
                continue;
            }
            var options = members.Select(t =>
                $"{t.Element.Id} · {t.Name} · от оси ≈ {Mm(Station(t.Point!)):0.##} мм · Z {t.Point!.Z * 304.8:0.#} мм").ToArray();
            foreach (int i in choose($"Группа {group.Id} · выберите элементы ВК", options, true))
                yield return members[i].Element;
        }
    }

    public PipeWitness? Local(Element e)
    {
        if (!visible.Contains(e.Id))
        {
            if (e is Pipe pipe && pipe.Location is LocationCurve { Curve: Line axis } &&
                Math.Abs(axis.Direction.DotProduct(plan.View.ViewDirection)) > 0.99999)
                return Alternative(e, axis.Evaluate(0.5, true), pipe);
            plan.Issues.Add($"Элемент {e.Id} не виден на плане.");
            return null;
        }
        var anchor = PipeWitness.Resolve(e, plan.View, origin, normal, chooseEnd);
        if (anchor != null) return anchor;
        if (e is FamilyInstance family && family.Location is LocationPoint location)
            return Alternative(family, location.Point, null);
        plan.Issues.Add($"Нет подходящей привязки к центру элемента {e.Id}.");
        return null;
    }

    private PipeWitness? Alternative(Element source, XYZ at, Pipe? hidden)
    {
        var choices = new List<(PipeWitness Anchor, string Description)>();
        foreach (var id in visible.OrderBy(TrueBIM.App.Services.RevitElementIds.GetValue))
        {
            if (plan.Document.GetElement(id) is not Pipe pipe || pipe.Location is not LocationCurve { Curve: Line axis } ||
                Math.Abs(axis.Direction.DotProduct(plan.View.ViewDirection)) < 0.99999) continue;
            if (PipeDimensionRules.NeedsEnd(Station(axis.GetEndPoint(0)), Station(axis.GetEndPoint(1)))) continue;
            var delta = axis.Evaluate(0.5, true) - at;
            var distance = delta.CrossProduct(plan.View.ViewDirection).GetLength();
            if (hidden != null)
            {
                if (distance > PipeDimensionRules.Tolerance || pipe.GetTypeId() != hidden.GetTypeId() ||
                    Math.Abs(pipe.Diameter - hidden.Diameter) > PipeDimensionRules.Tolerance ||
                    pipe.MEPSystem?.Id != hidden.MEPSystem?.Id) continue;
            }
            else if (distance > pipe.Diameter / 2) continue;
            if (PipeWitness.Resolve(pipe, plan.View, origin, normal, chooseEnd) is not { } target) continue;
            choices.Add((target, $"Стояк {pipe.Id} · от оси {Mm(target.Station):0.###} мм · смещение в плане {Mm(distance):0.###} мм"));
        }
        if (source is FamilyInstance fitting)
            choices.AddRange(Tangents(fitting));
        string why = hidden != null ? $"Стояк {source.Id} вне плана" : $"У детали {source.Id} нет центральной привязки";
        if (choices.Count == 0)
        {
            plan.Issues.Add(why + ". Выберите видимую трубу.");
            return null;
        }
        int[] picked = choose(why, choices.Select(o => o.Description).ToArray(), false);
        if (picked.Length == 0)
        {
            plan.Issues.Add(why + ". Пропущено.");
            return null;
        }
        var chosen = choices[picked.Single()];
        plan.Issues.Add($"{source.Id} → {chosen.Description}");
        return chosen.Anchor;
    }

    private IEnumerable<(PipeWitness, string)> Tangents(FamilyInstance fitting)
    {
        using var options = new Options { ComputeReferences = true, View = plan.View };
        if (fitting.get_Geometry(options) is not { } geometry) yield break;
        var seen = new HashSet<(int, double)>();
        foreach (var instance in geometry.OfType<GeometryInstance>())
        foreach (var solid in instance.GetSymbolGeometry().OfType<Solid>())
        foreach (Face face in solid.Faces)
        {
            if (face is not CylindricalFace cylinder || face.Reference == null) continue;
            var t = instance.Transform;
            var axis = t.OfVector(cylinder.Axis);
            if (Math.Abs(axis.DotProduct(plan.View.ViewDirection)) < 1 - 1e-8) continue;
            double radius = t.OfVector(cylinder.get_Radius(0)).GetLength();
            double center = Station(t.OfPoint(cylinder.Origin));
            foreach (int sign in new[] { -1, 1 })
            {
                double offset = center + sign * radius;
                if (!seen.Add((sign, Math.Round(offset * 304.8, 3)))) continue;
                string edge = Math.Abs(offset) > Math.Abs(center) ? "дальняя" : "ближняя";
                yield return (new(fitting, offset, face.Reference, sign),
                    $"Касательная · {edge} сторона Ø{Mm(radius * 2):0.##} · от оси {Mm(offset):0.###} мм");
            }
        }
    }

    public PipeWitness? Linked(Reference picked)
    {
        var link = plan.Links.FirstOrDefault(l => l.Id == picked.ElementId);
        if (link?.GetLinkDocument() is not { } doc || doc.GetElement(picked.LinkedElementId) is not Pipe pipe ||
            pipe.Location is not LocationCurve { Curve: Line axis })
        {
            plan.Issues.Add($"Проверьте видимость связи {picked.ElementId} и выбранную трубу.");
            return null;
        }
        var transform = link.GetTotalTransform();
        double a = Station(transform.OfPoint(axis.GetEndPoint(0)));
        double b = Station(transform.OfPoint(axis.GetEndPoint(1)));
        if (PipeDimensionRules.NeedsEnd(a, b))
        {
            plan.Issues.Add($"Проекция трубы {pipe.Id} в связи не параллельна оси.");
            return null;
        }
        // An element-only link reference is silently dropped by NewDimension.
        // Resolve the centreline in its own document before mapping the instance.
        try
        {
            var local = Reference.ParseFromStableRepresentation(doc, pipe.UniqueId + ":0:LINEAR");
            var reference = local.CreateLinkReference(link);
            if (reference.ElementId == link.Id && reference.LinkedElementId == pipe.Id)
                return new(link, a, reference);
        }
        catch (Autodesk.Revit.Exceptions.ArgumentException) { }
        plan.Issues.Add($"Не удалось привязаться к трубе {pipe.Id} в связи {link.Id}.");
        return null;
    }
}
