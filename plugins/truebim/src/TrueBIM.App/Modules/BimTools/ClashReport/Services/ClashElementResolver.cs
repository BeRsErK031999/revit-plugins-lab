using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.BimTools.ClashReport.Models;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.BimTools.ClashReport.Services;

internal sealed record ClashEndpoint(Element Element, RevitLinkInstance? Link)
{
    public ElementId HostId => Link?.Id ?? Element.Id;
}

public sealed class ClashElementResolver
{
    private RevitLinkInstance[] links = [];
    private ClashModelIndex models = new("", "");
    private Document? indexedDocument;

    public void Refresh(Document document)
    {
        ClashModelIndex index = new(document.Application.Username, Environment.UserName);
        index.Add(ClashModelIndex.Host, document.Title);
        index.Add(ClashModelIndex.Host, document.PathName);
        if (document.IsWorkshared && document.GetWorksharingCentralModelPath() is { } central)
            index.Add(ClashModelIndex.Host, ModelPathUtils.ConvertModelPathToUserVisiblePath(central));

        List<RevitLinkInstance> loaded = [];
        foreach (var link in new FilteredElementCollector(document).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
        {
            string linkName = document.GetElement(link.GetTypeId()).Name;
            if (link.GetLinkDocument() is not { } linked)
            {
                index.Add(ClashModelIndex.Unloaded, linkName);
                continue;
            }
            loaded.Add(link);
            index.Add(loaded.Count, linked.Title);
            index.Add(loaded.Count, linkName);
        }
        links = loaded.ToArray();
        models = index;
        indexedDocument = document;
    }

    public void Resolve(Document document, ClashItem item) => ResolvePair(document, item);

    internal IReadOnlyList<ClashEndpoint> ResolvePair(Document document, ClashItem item)
    {
        if (!ReferenceEquals(indexedDocument, document)) Refresh(document);
        ClashEndpoint? first = Find(document, item.ElementId1, item.LinkedElementId1, item.Element1SourceName, out string firstIssue);
        ClashEndpoint? second = Find(document, item.ElementId2, item.LinkedElementId2, item.Element2SourceName, out string secondIssue);
        item.IsElement1Resolved = first != null;
        item.IsElement2Resolved = second != null;
        item.SelectionId1 = first == null ? null : RevitElementIds.GetValue(first.HostId);
        item.SelectionId2 = second == null ? null : RevitElementIds.GetValue(second.HostId);
        item.UpdateElementInfo(Describe(first, item.ReportElement1), Describe(second, item.ReportElement2));
        if (first != null && second != null) item.Message = "Оба элемента найдены.";
        else if (firstIssue == secondIssue) item.Message = $"Оба участника. {firstIssue}";
        else if (first != null) item.Message = $"Элемент 2. {secondIssue}";
        else if (second != null) item.Message = $"Элемент 1. {firstIssue}";
        else item.Message = $"Элемент 1. {firstIssue}\nЭлемент 2. {secondIssue}";
        return new[] { first, second }.OfType<ClashEndpoint>().ToList();
    }

    internal static void Select(UIDocument ui, IReadOnlyList<ClashEndpoint> pair)
    {
#if REVIT2023_OR_GREATER
        ui.Selection.SetReferences(pair.Select(endpoint => endpoint.Link is { } link
            ? new Reference(endpoint.Element).CreateLinkReference(link) : new Reference(endpoint.Element)).ToList());
#else
        ui.Selection.SetElementIds(pair.Select(endpoint => endpoint.HostId).Distinct().ToList());
#endif
    }

    private ClashEndpoint? Find(Document host, long? id, long? linkedId, string source, out string issue)
    {
        issue = string.Empty;
        if (linkedId.HasValue)
        {
            if (Get(host, id) is not RevitLinkInstance link)
            {
                issue = $"В текущей модели отсутствует экземпляр связи с ID {id}.";
                return null;
            }
            return FindInDocument(link.GetLinkDocument(), link, linkedId, link.Name, out issue);
        }

        int? index = models.Resolve(source, out bool ambiguous);
        if (!index.HasValue)
        {
            issue = ambiguous
                ? $"Для «{source}» подходят несколько моделей или экземпляров связи. Однозначный выбор невозможен."
                : $"В отчёте указана модель «{source}». Имя открытой модели «{host.Title}» отличается. Подходящая RVT-связь не найдена. Проверьте имя модели и состав связей.";
            return null;
        }
        if (index.Value == ClashModelIndex.Host)
            return FindInDocument(host, null, id, source, out issue);
        var instance = index.Value == ClashModelIndex.Unloaded ? null : links[index.Value - 1];
        return FindInDocument(instance?.GetLinkDocument(), instance, id, source, out issue);
    }

    private static ClashEndpoint? FindInDocument(Document? document, RevitLinkInstance? link, long? id,
        string source, out string issue)
    {
        if (document == null) issue = $"Связь для «{source}» не загружена. Загрузите её и повторите выбор.";
        else if (id is not > 0) issue = $"Для «{document.Title}» в выбранном источнике нет числового ID.";
        else if (Get(document, id) is { } element)
        {
            issue = string.Empty;
            return new ClashEndpoint(element, link);
        }
        else issue = $"В модели «{document.Title}» не найден элемент с ID {id}. Проверьте версию модели и источник ID.";
        return null;
    }

    private static Element? Get(Document? document, long? id)
    {
        if (id is not > 0 || document == null) return null;
        try { return document.GetElement(RevitElementIds.Create(id.Value)); }
        catch (OverflowException) { return null; }
    }

    private static ClashElementInfo Describe(ClashEndpoint? endpoint, ClashElementInfo reported)
    {
        if (endpoint == null) return reported;
        Element element = endpoint.Element;
        return new ClashElementInfo(
            reported.Name.Length > 0 ? reported.Name : element.Name,
            reported.Type.Length > 0 ? reported.Type : element.Document.GetElement(element.GetTypeId())?.Name ?? element.Category?.Name ?? "",
            reported.Document.Length > 0 ? reported.Document : element.Document.Title);
    }
}
