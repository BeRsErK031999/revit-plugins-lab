using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.RepeatSheets;

internal sealed class SheetTarget
{
    public Element Host { get; }
    public string Mark { get; }
    public string Group { get; }
    public string Level => Host.Document.GetElement(Host.LevelId)?.Name ?? "";
    public string Element => $"{Host.Name}  ·  {Host.Id}";
    public ViewSheet? Existing { get; set; }
    public string Number { get; set; } = "";
    public string Problem { get; set; } = "";
    public string ViewStatus { get; set; } = "";
    public bool CanSelect => Problem.Length == 0;
    public bool Selected { get; set; }
    public string Action => !CanSelect ? Problem : Existing == null ? "Создать" : "Обновить";
    public ViewSection?[] Views { get; } = new ViewSection?[3];

    public SheetTarget(Element host)
    {
        Host = host;
        var fields = host.Parameters.Cast<Parameter>().Where(p => p.StorageType == StorageType.String)
            .ToLookup(p => SheetRules.Field(p.Definition.Name), StringComparer.OrdinalIgnoreCase);
        Group = Read(SheetRules.GroupField);
        Mark = Read(SheetRules.MarkField);

        string Read(string field)
        {
            var values = fields[field].ToList();
            if (values.Count > 1) Problem = $"Несколько параметров «{field}»";
            return values.FirstOrDefault()?.AsString() ?? "";
        }
    }
}

internal sealed class SheetSample
{
    public ViewSheet Sheet { get; }
    public string Mark { get; }
    public string Label => $"{Sheet.SheetNumber}   {Sheet.Name}";
    public SheetSample(ViewSheet sheet)
    {
        Sheet = sheet;
        Mark = SheetRules.Mark(sheet.Name);
    }
}

internal sealed class SheetCatalog
{
    public List<SheetSample> Samples { get; }
    public List<SheetTarget> Targets { get; }
    public List<string> Empty { get; } = new();
    public string[] Numbers { get; }
    public ILookup<string, View> Views { get; }
    public ILookup<ElementId, Viewport> Ports { get; }
    public ILookup<ElementId, ScheduleSheetInstance> Tables { get; }

    public SheetCatalog(Document doc)
    {
        var all = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v => !v.IsTemplate).ToList();
        var sheets = all.OfType<ViewSheet>().ToList();
        Numbers = sheets.Select(s => s.SheetNumber).ToArray();
        Samples = sheets.Where(s => !s.IsPlaceholder).Select(s => new SheetSample(s))
            .Where(s => s.Mark.Length != 0).OrderBy(s => SheetRules.IsWall(s.Mark)).ThenBy(s => SheetRules.Order(s.Mark)).ToList();
        Views = all.Where(v => v is not ViewSheet).ToLookup(v => v.Name, StringComparer.OrdinalIgnoreCase);
        Ports = new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>().ToLookup(p => p.ViewId);
        Tables = new FilteredElementCollector(doc).OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>()
            .Where(s => !s.IsTitleblockRevisionSchedule).ToLookup(s => s.ScheduleId);

        var categories = new[] { BuiltInCategory.OST_Walls, BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_Columns };
        var hosts = new FilteredElementCollector(doc).WherePasses(new ElementMulticategoryFilter(categories))
            .WhereElementIsNotElementType().Where(e => e is Wall || e is FamilyInstance);
        var targets = new List<SheetTarget>();
        foreach (var host in hosts)
        {
            var row = new SheetTarget(host);
            if (string.IsNullOrWhiteSpace(row.Mark) && row.Problem.Length == 0)
                Empty.Add($"{row.Element}   {row.Level}   {row.Group}");
            else
                targets.Add(row);
        }
        Targets = targets.OrderBy(r => SheetRules.IsWall(r.Mark)).ThenBy(r => SheetRules.Order(r.Mark)).ToList();
        var matches = Samples.ToLookup(s => s.Mark, StringComparer.OrdinalIgnoreCase);
        var duplicates = Targets.ToLookup(r => r.Mark, StringComparer.OrdinalIgnoreCase);
        foreach (var row in Targets)
        {
            var found = matches[row.Mark].ToList();
            if (row.Problem.Length > 0) continue;
            if (!SheetRules.Valid(row.Mark)) row.Problem = "Ожидается Пм-… или Стм-…";
            else if (duplicates[row.Mark].Count() > 1) row.Problem = "Повтор марки у нескольких элементов";
            else if (found.Count > 1) row.Problem = "Несколько листов с этой маркой";
            else
            {
                row.Existing = found.FirstOrDefault()?.Sheet;
                FindViews(row);
            }
        }
    }

    private void FindViews(SheetTarget row)
    {
        var status = new List<string>();
        for (int i = 0; i < row.Views.Length; i++)
        {
            string name = SheetRules.ViewName(row.Mark, i);
            var views = Views[name].ToList();
            if (views.Count == 0) status.Add("Нет «" + name + "»");
            else if (views.Count != 1 || views[0] is not ViewSection section ||
                     Ports[views[0].Id].Any(p => p.SheetId != row.Existing?.Id))
                status.Add("Проверьте вид «" + name + "»");
            else row.Views[i] = section;
        }
        row.ViewStatus = status.Count == 0 ? "3 вида" : string.Join(", ", status);
    }

    public void NumberTargets(string first)
    {
        using var numbers = SheetRules.NextNumbers(first, Numbers).GetEnumerator();
        foreach (var row in Targets)
        {
            row.Number = row.Existing?.SheetNumber ?? "";
            if (row.Selected && row.Existing == null && numbers.MoveNext()) row.Number = numbers.Current;
        }
    }
}
