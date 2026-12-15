using Autodesk.Revit.DB;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.RepeatSheets;

internal sealed class SheetPart
{
    public string Name { get; }
    public bool Selected { get; set; } = true;
    public Element Element { get; }

    public SheetPart(string name, Element element)
    {
        Name = name;
        Element = element;
    }
}

internal sealed class SheetField
{
    private readonly Parameter source;
    public string Name => source.Definition.Name;
    public string Value { get; set; }
    public bool Selected { get; set; }

    public SheetField(Parameter parameter, string mark)
    {
        source = parameter;
        Value = SheetRules.Rename(parameter.AsString() ?? "", mark, "{марка}");
        Selected = RevitElementIds.GetValue(parameter.Id) > 0 && Value.Length > 0;
    }

    public void Apply(ViewSheet sheet, string mark)
    {
        var target = sheet.get_Parameter(source.Definition);
        string value = Value.Replace("{марка}", mark);
        if (target == null || target.IsReadOnly || (target.AsString() != value && !target.Set(value)))
            throw new InvalidOperationException($"Не удалось записать параметр листа «{Name}».");
    }
}

internal sealed class SheetLayout
{
    public SheetSample Sample { get; }
    public ViewSheet Source => Sample.Sheet;
    public List<SheetPart> Parts { get; } = new();
    public List<SheetField> Fields { get; }
    public List<FamilyInstance> Frames { get; }
    public List<Viewport> Sections { get; } = new();
    public List<ElementId> Notes { get; }
    public bool CopyNotes { get; set; } = true;
    public bool PlaceViews { get; set; } = true;
    public bool CreateMissing { get; set; }
    public bool StyleViews { get; set; } = true;
    public string Problem { get; } = "";

    public SheetLayout(SheetSample sample, SheetCatalog catalog)
    {
        Sample = sample;
        var doc = Source.Document;
        var items = Items(Source);
        Frames = TitleBlocks(items);
        Notes = Annotations(items);
        Fields = Source.Parameters.Cast<Parameter>()
            .Where(p => p.StorageType == StorageType.String && !p.IsReadOnly &&
                        !p.Id.Equals(new ElementId(BuiltInParameter.SHEET_NUMBER)) &&
                        !p.Id.Equals(new ElementId(BuiltInParameter.SHEET_NAME)))
            .Select(p => new SheetField(p, Sample.Mark)).OrderByDescending(f => f.Selected).ThenBy(f => f.Name).ToList();
        var ports = items.OfType<Viewport>().ToList();
        foreach (var port in ports)
        {
            if (doc.GetElement(port.ViewId) is View { ViewType: ViewType.Legend } legend)
                Parts.Add(new SheetPart("Легенда   " + legend.Name, port));
        }
        foreach (var group in items.OfType<ScheduleSheetInstance>().Where(s => !s.IsTitleblockRevisionSchedule).GroupBy(s => s.ScheduleId))
        {
            var schedule = (ViewSchedule)doc.GetElement(group.Key);
            var count = catalog.Tables[group.Key].Count(t => t.OwnerViewId == Source.Id);
            var suffix = count > 1 ? $"   ({count} части)" : "";
            Parts.Add(new SheetPart("Таблица   " + schedule.Name + suffix, schedule));
        }
        for (int i = 0; i < 3; i++)
        {
            string name = SheetRules.ViewName(Sample.Mark, i);
            var candidates = ports.Where(p => doc.GetElement(p.ViewId) is ViewSection v &&
                                               string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (candidates.Count == 1) Sections.Add(candidates[0]);
            else Problem = $"В образце нужен один разрез «{name}».";
        }
    }

    public static List<Element> Items(ViewSheet sheet) => new FilteredElementCollector(sheet.Document)
        .OwnedByView(sheet.Id).WhereElementIsNotElementType().ToList();

    public static List<FamilyInstance> TitleBlocks(List<Element> items) => items.OfType<FamilyInstance>()
        .Where(f => f.Category?.Id == new ElementId(BuiltInCategory.OST_TitleBlocks)).ToList();

    public static List<ElementId> Annotations(List<Element> items) => items
        .Where(e => e is TextNote || e is DetailCurve || e is FilledRegion || e is Group ||
                    e.Category?.Id == new ElementId(BuiltInCategory.OST_GenericAnnotation))
        .Where(e => e.GroupId == ElementId.InvalidElementId).Select(e => e.Id).ToList();
}
