using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace TrueBIM.App.Modules.PlanAnnotations;

// Copy the drafting elements before rebuilding dimensions. A dimension may
// reference a filled region or an individual line inside a detail group.
internal sealed class PlanDetails(PlanContext plan, ViewPlan source)
{
    private Document Doc => plan.Document;
    private readonly Dictionary<ElementId, Element> replacements = [];

    private static List<Element> Items(ViewPlan view)
    {
        var callouts = new HashSet<ElementId>(view.GetReferenceCallouts());
        return new FilteredElementCollector(view.Document, view.Id).WhereElementIsNotElementType()
            .Where(e => e.OwnerViewId == view.Id && (callouts.Contains(e.Id) ||
                e is DetailCurve or Group or TextNote or FilledRegion or FamilyInstance or RevisionCloud or
                IndependentTag or RoomTag or Dimension)).ToList();
    }

    public static bool CanTransfer(ViewPlan view)
    {
        var callouts = new HashSet<ElementId>(view.GetReferenceCallouts());
        return Items(view).All(e => callouts.Contains(e.Id));
    }

    // A regular duplicate with detailing loses per-edge Linework overrides.
    // A dependent view initially shares all annotations with the source.
    // Never modify it until Revit confirms it is independent.
    public static ViewPlan Independent(ViewPlan sample)
    {
        var doc = sample.Document;
        var before = Items(sample);
        var clouds = before.OfType<RevisionCloud>().ToList();
        if (clouds.Any(c => doc.GetElement(c.RevisionId) is not Revision { Issued: false }))
            throw new InvalidOperationException("В образце есть утверждённые изменения. Используйте перенос без облаков.");

        void Change(string title, Action run)
        {
            using var transaction = new Transaction(doc, title);
            if (transaction.Start() != TransactionStatus.Started)
                throw new InvalidOperationException($"Не удалось начать операцию «{title}».");
            run();
            if (transaction.Commit() != TransactionStatus.Committed)
                throw new InvalidOperationException($"Revit отменил операцию «{title}».");
        }

        var id = ElementId.InvalidElementId;
        Change("Создать план с графикой образца", () => id = sample.Duplicate(ViewDuplicateOption.AsDependent));
        var copy = (ViewPlan)doc.GetElement(id);
        Change("Отделить план от образца", () => copy.ConvertToIndependent());
        if (id == sample.Id || copy.GetPrimaryViewId() != ElementId.InvalidElementId)
            throw new InvalidOperationException("Revit не создал независимый план.");
        // Converting a dependent view turns on the crop outline. It is
        // visible in Revit even though it does not appear on the sheet.
        if (copy.CropBoxVisible != sample.CropBoxVisible)
            Change("Повторить видимость границы подрезки", () => copy.CropBoxVisible = sample.CropBoxVisible);
        var after = Items(copy);
        IEnumerable<string> Inventory(IEnumerable<Element> items) => items.Select(e =>
            $"{e.GetType().Name}/{e.GetTypeId()}/{(e is Dimension d ? d.NumberOfSegments : 0)}").OrderBy(x => x);
        if (!Inventory(before).SequenceEqual(Inventory(after)) ||
            sample.GetReferenceCallouts().Count != copy.GetReferenceCallouts().Count)
            throw new InvalidOperationException("После отделения изменился состав оформления плана.");
        if (clouds.Count > 0)
        {
            Change("Восстановить марки изменений на новом плане", () =>
            {
                var targets = after.OfType<RevisionCloud>().ToList();
                foreach (var cloud in clouds)
                {
                    var box = cloud.get_BoundingBox(sample);
                    var found = targets.Where(t => t.OwnerViewId == copy.Id && t.RevisionId == cloud.RevisionId &&
                        t.get_BoundingBox(copy) is { } b && b.Min.IsAlmostEqualTo(box.Min) && b.Max.IsAlmostEqualTo(box.Max))
                        .ToList();
                    if (found.Count != 1) throw new InvalidOperationException($"Не удалось сопоставить облако {cloud.Id}.");
                    var value = cloud.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString();
                    if (!string.IsNullOrEmpty(value)) found[0].get_Parameter(BuiltInParameter.ALL_MODEL_MARK).Set(value);
                    targets.Remove(found[0]);
                }
            });
        }
        return copy;
    }

    private void MatchDetails(List<Element> items, List<Element> copied)
    {
        // CopyElements returns the group id, not its member ids. Resolve
        // actual targets on the new view, never assume equal traversal order.
        var targets = copied.Where(CanReference).ToLookup(e => Key(e, plan.View));
        foreach (var item in items.Where(CanReference))
        {
            var matches = targets[Key(item, source)].ToList();
            if (matches.Count == 1) replacements[item.Id] = matches[0];
        }
    }

    public void MatchExisting() => MatchDetails(Items(source), Items(plan.View));

    public void Transfer(bool includeRevisions)
    {
        if (source.GenLevel?.Id != plan.View.GenLevel?.Id || source.Scale != plan.View.Scale ||
            !source.RightDirection.IsAlmostEqualTo(plan.View.RightDirection))
            throw new InvalidOperationException("Для детализации нужны одинаковые уровень, масштаб и поворот плана.");
        if (!CanTransfer(plan.View))
            throw new InvalidOperationException("Для переноса детализации нужен чистый вид. Создайте копию без детализации или снимите флажок переноса.");
        var existing = new HashSet<ElementId>(plan.View.GetReferenceCallouts());
        var sourceCallouts = new HashSet<ElementId>(source.GetReferenceCallouts());
        if (existing.Count > 0)
        {
            IEnumerable<string> Keys(IEnumerable<ElementId> ids, ViewPlan view) =>
                ids.Select(Doc.GetElement).Select(e => e.Name + "/" + Key(e, view)).OrderBy(k => k);
            if (!Keys(existing, plan.View).SequenceEqual(Keys(sourceCallouts, source)))
                throw new InvalidOperationException("Ссылки на узлы различаются. Для переноса выберите чистый вид.");
        }
        var items = Items(source);
        var clouds = items.OfType<RevisionCloud>()
            .Where(c => includeRevisions && Doc.GetElement(c.RevisionId) is Revision { Issued: false }).ToList();
        bool Include(Element e)
        {
            if (existing.Count > 0 && sourceCallouts.Contains(e.Id)) return false;
            if (e.GroupId != ElementId.InvalidElementId) return false;
            if (e is RevisionCloud cloud) return clouds.Any(c => c.Id == cloud.Id);
            if (e is IndependentTag tag)
            {
                if (PlanContext.CategoryOf(tag) != BuiltInCategory.OST_RevisionCloudTags) return false;
#if REVIT2022_OR_GREATER
                return tag.GetTaggedLocalElementIds().Any(id => clouds.Any(c => c.Id == id));
#else
                return clouds.Any(c => c.Id == tag.TaggedLocalElementId);
#endif
            }
            return e is not (Dimension or RoomTag);
        }
        var ids = items.Where(Include).Select(e => e.Id).ToList();
        if (ids.Count == 0) return;
        plan.Progress?.Invoke("Перенос детализации");
        using var options = new CopyPasteOptions();
        ElementTransformUtils.CopyElements(source, ids, plan.View, Transform.Identity, options);
        Doc.Regenerate();
        var copied = Items(plan.View).Where(e => !existing.Contains(e.Id)).ToList();
        if (copied.Count(e => e.GroupId == ElementId.InvalidElementId) != ids.Count)
            throw new InvalidOperationException("Состав детализации после вставки отличается. Проверьте область подрезки и видимость.");
        plan.Details = copied.Count(e => e is not IndependentTag);
        plan.Tags += copied.OfType<IndependentTag>().Count();

        MatchDetails(items, copied);
        if (existing.Count == 0 && sourceCallouts.Count > 0)
            plan.Issues.Add("Проверьте положение подписей узлов. Revit может сдвинуть их при вставке на другой вид.");
        foreach (var cloud in clouds)
        {
            if (!replacements.TryGetValue(cloud.Id, out var match) ||
                match is not RevisionCloud target || target.RevisionId != cloud.RevisionId)
                throw new InvalidOperationException($"Не удалось сопоставить облако изменения {cloud.Id}.");
            var value = cloud.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString();
            if (!string.IsNullOrEmpty(value)) target.get_Parameter(BuiltInParameter.ALL_MODEL_MARK).Set(value);
        }
        Doc.Regenerate();
    }

    private static bool CanReference(Element e) => e is DetailCurve or FilledRegion or RevisionCloud or FamilyInstance;

    private string Key(Element element, ViewPlan view)
    {
        var box = element.get_BoundingBox(view) ??
            throw new InvalidOperationException($"Не удалось определить границы элемента {element.Id}.");
        var a = plan.Project(box.Min);
        var b = plan.Project(box.Max);
        return $"{element.GetType().Name}/{element.GetTypeId()}/{a.X:F5}/{a.Y:F5}/{b.X:F5}/{b.Y:F5}";
    }

    public Reference Map(Reference reference)
    {
        var host = Doc.GetElement(reference.ElementId);
        if (host is Grid grid) return new Reference(grid);
        if (!host.ViewSpecific) return reference;
        if (!replacements.TryGetValue(host.Id, out var other))
            throw new InvalidOperationException($"Нет однозначной замены для детали {host.Id}.");
        var stable = reference.ConvertToStableRepresentation(Doc);
        if (!stable.StartsWith(host.UniqueId, StringComparison.Ordinal))
            throw new InvalidOperationException($"Не распознана привязка детали {host.Id}.");
        return Reference.ParseFromStableRepresentation(Doc, other.UniqueId + stable.Substring(host.UniqueId.Length));
    }

    public bool HasMatch(Element element) => replacements.ContainsKey(element.Id);
}
