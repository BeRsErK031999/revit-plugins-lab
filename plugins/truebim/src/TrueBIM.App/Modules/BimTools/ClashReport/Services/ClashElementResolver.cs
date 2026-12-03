using System.IO;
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
    private ILookup<string, RevitLinkInstance>? links;
    private HashSet<string> hostNames = new(StringComparer.OrdinalIgnoreCase);
    private Document? indexedDocument;

    public void Refresh(Document document)
    {
        indexedDocument = document;
        hostNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        hostNames.Add(ModelName(document.Title));
        hostNames.Add(ModelName(document.PathName));
        if (document.IsWorkshared && document.GetWorksharingCentralModelPath() is { } central)
            hostNames.Add(ModelName(ModelPathUtils.ConvertModelPathToUserVisiblePath(central)));

        links = new FilteredElementCollector(document).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
            .Where(link => link.GetLinkDocument() != null)
            .SelectMany(link => new[] { link.GetLinkDocument().Title, document.GetElement(link.GetTypeId()).Name }
                .Select(ModelName).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(name => new { Name = name, Link = link }))
            .ToLookup(pair => pair.Name, pair => pair.Link, StringComparer.OrdinalIgnoreCase);
    }

    public void Resolve(Document document, ClashItem item) => ResolvePair(document, item);

    internal IReadOnlyList<ClashEndpoint> ResolvePair(Document document, ClashItem item)
    {
        if (!ReferenceEquals(indexedDocument, document)) Refresh(document);
        ClashEndpoint? first = Find(document, item.ElementId1, item.LinkedElementId1, item.Element1SourceName);
        ClashEndpoint? second = Find(document, item.ElementId2, item.LinkedElementId2, item.Element2SourceName);
        item.IsElement1Resolved = first != null;
        item.IsElement2Resolved = second != null;
        item.SelectionId1 = first == null ? null : RevitElementIds.GetValue(first.HostId);
        item.SelectionId2 = second == null ? null : RevitElementIds.GetValue(second.HostId);
        item.UpdateElementInfo(Describe(first, item.ReportElement1), Describe(second, item.ReportElement2));
        item.Message = item.ResolvedDisplay + (first == null || second == null
            ? ". Проверьте имена моделей, загрузку и количество экземпляров связи."
            : ". Оба элемента найдены.");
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

    private ClashEndpoint? Find(Document host, long? id, long? linkedId, string source)
    {
        if (linkedId.HasValue)
        {
            if (Get(host, id) is RevitLinkInstance link && Get(link.GetLinkDocument(), linkedId) is { } child)
                return new ClashEndpoint(child, link);
            return null;
        }

        string name = ModelName(source);
        if (name.Length > 0 && !hostNames.Contains(name))
        {
            var candidates = links![name].Take(2).ToList();
            if (candidates.Count == 1 && Get(candidates[0].GetLinkDocument(), id) is { } linked)
                return new ClashEndpoint(linked, candidates[0]);
            if (candidates.Count > 0 || !string.IsNullOrEmpty(Path.GetExtension(source))) return null;
        }

        return Get(host, id) is { } element ? new ClashEndpoint(element, null) : null;
    }

    private static Element? Get(Document? document, long? id)
    {
        if (id is not > 0 || document == null) return null;
        try { return document.GetElement(RevitElementIds.Create(id.Value)); }
        catch (OverflowException) { return null; }
    }

    private static string ModelName(string path)
    {
        string name = path.Replace('\\', '/').Split('/').Last().Trim();
        foreach (string extension in new[] { ".nwc", ".rvt", ".ifc", ".dwg" })
            if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - extension.Length);
        return name;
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
