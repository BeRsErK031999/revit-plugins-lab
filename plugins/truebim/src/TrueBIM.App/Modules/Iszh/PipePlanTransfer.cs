using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;

namespace TrueBIM.App.Modules.Iszh;

internal sealed partial class PipePlanTransfer
{
    private static readonly HashSet<ElementId> Parts = new()
    {
        new ElementId(BuiltInCategory.OST_PipeFitting),
        new ElementId(BuiltInCategory.OST_PipeAccessory),
        new ElementId(BuiltInCategory.OST_PlumbingFixtures),
        new ElementId(BuiltInCategory.OST_MechanicalEquipment)
    };

    private bool IsComponent(Element? e) => e is Pipe || e?.Category != null && Parts.Contains(e.Category.Id) ||
        e is Group group && group.GetMemberIds().Select(group.Document.GetElement)
            .Any(m => m is Pipe || m?.Category != null && Parts.Contains(m.Category.Id));

    private Element? Resolve(LinkElementId id)
    {
        if (id.LinkInstanceId == ElementId.InvalidElementId) return doc.GetElement(id.HostElementId);
        return (doc.GetElement(id.LinkInstanceId) as RevitLinkInstance)?.GetLinkDocument()?.GetElement(id.LinkedElementId);
    }

    internal PipePlanResult Execute(bool dimensionsOnly = false)
    {
        var visible = new HashSet<ElementId>(new FilteredElementCollector(doc, target.Id)
            .WhereElementIsNotElementType().ToElementIds());
        // Same-level annotations can reference only linked services. Other
        // floors still require matching pipes in the host model.
        if (pipes.Count == 0 && !dimensionsOnly && (!sameLevel ||
            !new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
                .Any(link => visible.Contains(link.Id) && link.GetLinkDocument() != null)))
        {
            result.Issues.Add(sameLevel
                ? "Нет видимых труб и загруженных связей. Проверьте видимость сетей на плане."
                : "Для переноса с другого этажа нужны видимые трубы основной модели. Для труб в связи выберите образец того же уровня.");
            return result;
        }
        var before = new FilteredElementCollector(doc).OwnedByView(target.Id).WhereElementIsNotElementType().ToList();
        var protectedHosts = new HashSet<string>(before.OfType<IndependentTag>().SelectMany(Hosts).Select(HostKey));
        var dimensionKeys = new HashSet<string>(before.OfType<Dimension>().Where(d => d is not SpotDimension)
            .Select(DimensionKey));
        var existingTexts = before.OfType<TextNote>().ToList();
        var originals = new FilteredElementCollector(doc, source.Id).OwnedByView(source.Id)
            .WhereElementIsNotElementType().ToList();
        var tags = dimensionsOnly ? [] : originals.OfType<IndependentTag>().Where(t => !t.IsMaterialTag).ToList();
        var notes = sameLevel && !dimensionsOnly ? PairNotes(tags, originals.OfType<TextNote>()) : new Dictionary<ElementId, List<TextNote>>();
        var units = new List<List<Element>>();
        var pendingTags = new List<(IndependentTag Tag, Pipe Pipe)>();
        foreach (var tag in tags)
        {
            progress($"Проверка марки {tag.Id}");
            var ids = Hosts(tag);
            if (tag.IsOrphaned || ids.Count == 0 || ids.Any(id => Resolve(id) == null))
            {
                var missingHost = ids.FirstOrDefault(id => id.LinkInstanceId != ElementId.InvalidElementId && Resolve(id) == null);
                var link = missingHost == null ? null : doc.GetElement(missingHost.LinkInstanceId) as RevitLinkInstance;
                result.Skip(tag, link == null ? "Не найдена основа марки. Проверьте привязку на образце."
                    : link.GetLinkDocument() == null ? $"Не загружена связь «{link.Name}»."
                    : $"В связи «{link.Name}» нет основы марки {missingHost!.LinkedElementId}.");
                continue;
            }
            if (!ids.All(id => IsComponent(Resolve(id)))) continue;
            if (tag.GroupId != ElementId.InvalidElementId)
            {
                result.Skip(tag, "Марка входит в группу.");
                continue;
            }
            if (!sameLevel)
            {
                if (ids.Count != 1 || ids[0].LinkInstanceId != ElementId.InvalidElementId || Resolve(ids[0]) is not Pipe pipe || IsShelf(tag))
                {
                    result.Skip(tag, "Для другого уровня требуется однозначная марка трубы без ручного текста.");
                    continue;
                }
                var matched = Match(pipe);
                if (matched == null) result.Skip(tag, "Не найдена единственная совпадающая труба.");
                else if (protectedHosts.Contains(matched.Id.ToString())) result.Existing++;
                else pendingTags.Add((tag, matched));
                continue;
            }
            if (ids.Any(id => !visible.Contains(id.LinkInstanceId == ElementId.InvalidElementId ? id.HostElementId : id.LinkInstanceId)))
            {
                result.Skip(tag, "Основа марки вне целевого вида.");
                continue;
            }
            notes.TryGetValue(tag.Id, out var texts);
            if (ids.Select(HostKey).Any(protectedHosts.Contains))
            {
                result.Existing++;
                if (texts != null)
                    foreach (var text in texts)
                        if (existingTexts.Any(t => Signature(t) == Signature(text))) result.Existing++;
                        else result.Skip(text, "Сохранено существующее оформление. Проверьте подпись.");
                continue;
            }
            var unit = new List<Element> { tag };
            if (texts != null)
                foreach (var text in texts)
                    if (existingTexts.Any(t => Signature(t) == Signature(text))) result.Existing++;
                    else unit.Add(text);
            units.Add(unit);
        }

        if (sameLevel)
        {
            // A native dimension can reference a segment above the cut plane. Preserve
            // it only when that segment has the same visibility in the sample and target.
            var sampleIds = new HashSet<ElementId>(new FilteredElementCollector(doc, source.Id)
                .WhereElementIsNotElementType().ToElementIds());
            foreach (var dim in originals.OfType<Dimension>().Where(d => d is not SpotDimension && d.Curve is Line))
            {
                var references = dim.References.Cast<Reference>().ToList();
                var hosts = references.Select(r => doc.GetElement(r.ElementId)).ToList();
                if (dimensionsOnly && hosts.All(h => h is Grid)) continue;
                var missing = references.FirstOrDefault(r => doc.GetElement(r.ElementId) is RevitLinkInstance link &&
                    (link.GetLinkDocument() == null || link.GetLinkDocument().GetElement(r.LinkedElementId) == null));
                if (missing != null)
                {
                    var link = (RevitLinkInstance)doc.GetElement(missing.ElementId);
                    result.Skip(dim, link.GetLinkDocument() == null
                        ? $"Связь «{link.Name}» не загружена. Загрузите её и повторите команду для опоры {missing.LinkedElementId}."
                        : $"В связи «{link.Name}» не найдена опора {missing.LinkedElementId}. Проверьте версию модели.");
                    continue;
                }
                bool hasPipe = hosts.Any(h => h is Pipe);
                if (hosts.Count < 2 || !references.All(r =>
                {
                    var host = doc.GetElement(r.ElementId);
                    if (host is RevitLinkInstance link)
                    {
                        host = link.GetLinkDocument()?.GetElement(r.LinkedElementId);
                        if (hasPipe && host is CurveElement boundary &&
                            boundary.Category?.Id == new ElementId(BuiltInCategory.OST_RoomSeparationLines))
                            return boundary.GeometryCurve is Line;
                    }
                    return host is Grid || IsComponent(host);
                })) continue;
                if (dimensionKeys.Contains(DimensionKey(dim))) result.Existing++;
                else if (dim.GroupId != ElementId.InvalidElementId ||
                    hosts.Any(h => sampleIds.Contains(h.Id) != visible.Contains(h.Id)))
                    result.Skip(dim, "Размер в группе или видимость основы отличается от образца.");
                else if (hosts.Any(h => h is Group group && hosts.Any(other => other.GroupId == group.Id)))
                {
                    if (!TryIsolatedCopy(dim) && !TryGroupedSurface(dim))
                        result.Skip(dim, "Revit не сохранил привязку к группе и её компоненту.");
                }
                else units.Add(new List<Element> { dim });
            }
            CopyChecked(units);
        }
        for (int i = 0; i < pendingTags.Count; i++)
        {
            var item = pendingTags[i];
            progress($"Марка {i + 1} из {pendingTags.Count} · ID {item.Tag.Id}");
            Queue(item.Tag, () => CreateTag(item.Tag, item.Pipe));
        }
        ValidateCreated();
        if (result.Created == 0 && result.Existing == 0)
            result.Issues.Add("Проверьте образец, видимость и совпадение труб.");
        return result;
    }

    private static bool IsShelf(IndependentTag tag) => tag.Category?.Id ==
        new ElementId(BuiltInCategory.OST_MultiCategoryTags) && tag.HasLeader && string.IsNullOrWhiteSpace(tag.TagText);

    // Empty multi-category tags carry the shelf. The model's separate text is
    // above its horizontal leader, near the head or between the head and elbow.
    private Dictionary<ElementId, List<TextNote>> PairNotes(List<IndependentTag> tags, IEnumerable<TextNote> notes)
    {
        var pairs = new Dictionary<ElementId, List<TextNote>>();
        var shelves = tags.Where(IsShelf).Select(tag =>
        {
            XYZ head = tag.TagHeadPosition;
            XYZ end = head;
#if REVIT2022_OR_GREATER
            var reference = tag.GetTaggedReferences().FirstOrDefault();
            if (reference != null && tag.HasLeaderElbow(reference)) end = tag.GetLeaderElbow(reference);
#else
            if (tag.HasElbow) end = tag.LeaderElbow;
#endif
            return (tag, head, end);
        }).ToList();
        foreach (var note in notes.Where(t => t.GroupId == ElementId.InvalidElementId && t.LeaderCount == 0))
        {
            var options = shelves.Select(s =>
            {
                var a = s.head - note.Coord;
                var b = s.end - note.Coord;
                var score = PipePlanGeometry.ShelfScore(a.DotProduct(source.RightDirection), b.DotProduct(source.RightDirection),
                    -a.DotProduct(source.UpDirection), source.Scale);
                return (s.tag, score);
            }).Where(x => !double.IsInfinity(x.score)).OrderBy(x => x.score).ToList();
            if (options.Count == 0)
            {
                result.Skip(note, "Нет видимой выноски для отдельного текста.");
                continue;
            }
            var id = options[0].tag.Id;
            if (!pairs.TryGetValue(id, out var list)) pairs[id] = list = new List<TextNote>();
            list.Add(note);
        }
        return pairs;
    }
}
