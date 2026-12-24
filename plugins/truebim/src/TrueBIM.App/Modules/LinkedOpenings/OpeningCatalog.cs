#if REVIT2022_OR_GREATER
using System.IO;
using Autodesk.Revit.DB;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.LinkedOpenings;

internal sealed record OpeningItem(string Id, string Label)
{
    public override string ToString() => Label;
}

internal sealed record OpeningCategory(long Id, string Label, bool Default);
internal sealed record LinkContents(string Title, List<OpeningCategory> Categories);

internal sealed class OpeningCatalog
{
    // Revit may return a new managed wrapper each time for the same read-only linked document.
    // Keep only the most recent catalog. Geometry is always read again when creating openings.
    private static (Document Source, LinkContents Contents)? lastLink;
    public List<OpeningItem> Links { get; } = new();
    public List<OpeningCategory> Hosts { get; } = new();
    public List<OpeningItem> Scopes { get; } = new();
    public string? ActiveView { get; }
    public List<string> Parameters { get; }
    public Dictionary<Slot, List<FamilyChoice>> Families { get; } = new();
    public Dictionary<Slot, FamilyChoice> Defaults { get; } = new();

    public OpeningCatalog(Document doc)
    {
        foreach (var link in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance))
            .Cast<RevitLinkInstance>().OrderBy(l => l.Name))
            if (link.GetLinkDocument() is Document linked)
                Links.Add(new OpeningItem(link.UniqueId, $"{linked.Title}  (ID {link.Id})"));
        if (Links.Count == 0) throw new InvalidOperationException("В проекте нет загруженных связей Revit.");

        var names = new Dictionary<long, string>();
        foreach (HostObject host in new FilteredElementCollector(doc).OfClass(typeof(HostObject)).WhereElementIsNotElementType())
        {
            if (!OpeningHosts.Supports(host) || host.Category is not Category c || c.CategoryType != CategoryType.Model) continue;
            var id = RevitElementIds.GetValue(c.Id);
            if (!names.ContainsKey(id)) names[id] = c.Name;
        }
        foreach (var item in names.OrderBy(n => n.Value))
            Hosts.Add(new OpeningCategory(item.Key, item.Value, !OpeningHosts.Native(item.Key)));

        ActiveView = doc.ActiveView?.UniqueId;
        foreach (var level in new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.ProjectElevation))
            Scopes.Add(new OpeningItem(level.UniqueId, "Этаж — " + level.Name));
        foreach (var view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
            .Where(v => !v.IsTemplate && (v is ViewPlan or View3D or ViewSection) &&
                FilteredElementCollector.IsViewValidForElementIteration(doc, v.Id)).OrderBy(v => v.Name))
            Scopes.Add(new OpeningItem(view.UniqueId, $"Вид — {view.Name}  (ID {view.Id})"));

        Parameters = new FilteredElementCollector(doc).OfClass(typeof(ParameterElement)).Cast<ParameterElement>()
            .Where(p => p.GetDefinition()?.GetDataType() == SpecTypeId.String.Text)
            .Select(p => p.Name).Distinct().OrderBy(n => n).ToList();
        Parameters.Insert(0, OpeningPlacement.Comments);

        // Check the host once per family, before expanding any of its types.
        var types = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
            .Where(f => f.FamilyPlacementType == FamilyPlacementType.OneLevelBasedHosted)
            .Select(f => (Family: f, Host: f.get_Parameter(BuiltInParameter.FAMILY_HOSTING_BEHAVIOR)?.AsInteger()))
            .Where(f => f.Host is 1 or 2)
            .SelectMany(f => f.Family.GetFamilySymbolIds().Select(id =>
                (Host: f.Host, Family: f.Family.Name, Type: doc.GetElement(id))))
            .Select(t => (t.Host, t.Family, t.Type.Name, Choice: new FamilyChoice(
                t.Type.Name == "•" ? t.Family : $"{t.Family} — {t.Type.Name}", t.Type.UniqueId)))
            .OrderBy(t => t.Family).ThenBy(t => t.Name).ToList();
        foreach (Slot slot in Enum.GetValues(typeof(Slot)))
        {
            bool wall = slot is Slot.WallRound or Slot.WallRect;
            bool round = slot is Slot.WallRound or Slot.FloorRound;
            string expected = $"(Отверстие) {(wall ? "Стена" : "Перекрытие")} • {(round ? "Круглое" : "Прямоугольное")}";
            var choices = Families[slot] = new List<FamilyChoice> { new("Не создавать") };
            foreach (var type in types.Where(t => t.Host == (wall ? 1 : 2)))
            {
                choices.Add(type.Choice);
                if (type.Family == expected && (!Defaults.ContainsKey(slot) || type.Name == "Без заполнения"))
                    Defaults[slot] = type.Choice;
            }
        }
    }

    public static LinkContents ReadLink(Document doc, string id, bool refresh)
    {
        var source = ResolveLink(doc, id).GetLinkDocument();
        if (!refresh && lastLink is { } cached && cached.Source.IsValidObject && cached.Source.Equals(source))
            return cached.Contents;
        var contents = ReadCategories(source);
        lastLink = (source, contents);
        return contents;
    }

    public static RevitLinkInstance ResolveLink(Document doc, string id)
    {
        if (doc.GetElement(id) is not RevitLinkInstance link || link.GetLinkDocument() == null)
            throw new InvalidOperationException("Связь выгружена или удалена. Обновите список.");
        return link;
    }

    private static LinkContents ReadCategories(Document source)
    {
        // A quick bounding-box filter skips non-spatial records in Revit itself.
        using var world = new Outline(new XYZ(-1e6, -1e6, -1e6), new XYZ(1e6, 1e6, 1e6));
        var elements = new FilteredElementCollector(source).WhereElementIsNotElementType()
            .WhereElementIsViewIndependent().WherePasses(new BoundingBoxIntersectsFilter(world));
        var counts = new Dictionary<long, int>();
        var names = new Dictionary<long, string>();
        foreach (var e in elements)
        {
            if (e is View or BasePoint or InternalOrigin or RevitLinkInstance or InsulationLiningBase or Material or MEPSystem ||
                e.Category is not Category c) continue;
            long id = RevitElementIds.GetValue(c.Id);
            if (counts.TryGetValue(id, out int count)) { counts[id] = count + 1; continue; }
            if (c.CategoryType != CategoryType.Model || c.Parent != null || id == (long)BuiltInCategory.OST_Cameras) continue;
            counts[id] = 1;
            names[id] = c.Name;
        }
        var groups = names.OrderBy(n => n.Value).Select(n => new OpeningCategory(n.Key,
            $"{n.Value} ({counts[n.Key]})", (BuiltInCategory)n.Key is BuiltInCategory.OST_PipeCurves
                or BuiltInCategory.OST_DuctCurves or BuiltInCategory.OST_CableTray)).ToList();
        var title = source.Title.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(source.Title) : source.Title;
        return new LinkContents(title, groups);
    }
}
#endif
