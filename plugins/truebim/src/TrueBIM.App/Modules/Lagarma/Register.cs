#if REVIT2021_OR_GREATER && !REVIT2022_OR_GREATER
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace TrueBIM.App.Modules.Lagarma;

internal static class Register
{
    internal const string Install = "ЛАГАРМА Р11 • Монтаж";
    internal const string Purchase = "ЛАГАРМА Р11 • Закупка";
    internal const string Run = "Участок Р11", No = "Номер отрезка Р11", Diameter = "Размер D", Steel = "Сталь Р11";
    internal const string Length = "Монтажная длина Р11", Blank = "Заводская длина Р11", Code = "Артикул заготовки";
    internal const string Cut = "Подрезка Р11", Waste = "Остаток Р11", Status = "Проверка Р11", Weight = "Масса заготовки Р11, кг";
    internal const string Created = "Создано ЛАГАРМА Р11", Audit = "Контроль Р11", Direction = "Ориентация Р11";
    internal static readonly string[] Fields = { Run, No, Diameter, Steel, Length, Blank, Code, Cut, Waste, Status, Weight, Created, Audit, Direction };
    internal static readonly Dictionary<string, Guid> Ids = ReadIds();

    private static Dictionary<string, Guid> ReadIds()
    {
        using var resource = typeof(Register).Assembly.GetManifestResourceStream("Lagarma.Shared.txt")
            ?? throw new InvalidDataException("Нет таблицы общих параметров Р11.");
        using var reader = new StreamReader(resource);
        var map = new Dictionary<string, Guid>();
        while (reader.ReadLine() is string line)
        {
            var cells = line.Split('\t');
            if (cells[0] == "PARAM") map.Add(cells[2], Guid.Parse(cells[1]));
        }
        return map;
    }

    internal static string Stamp(Pipe p)
    {
        var line = ((LocationCurve)p.Location).Curve;
        var ends = Enumerable.Range(0, 2).Select(i => line.GetEndPoint(i))
            .Select(x => string.Join("/", new[] { x.X, x.Y, x.Z }.Select(n => (304.8 * n).ToString("F3", CultureInfo.InvariantCulture))))
            .OrderBy(x => x, StringComparer.Ordinal);
        var ids = CutEngine.Ends(p).SelectMany(c => CutEngine.Neighbours(c))
            .Select(c => c.Owner.Id.IntegerValue).OrderBy(n => n)
            .Select(id => id.ToString(CultureInfo.InvariantCulture)).DefaultIfEmpty("—");
        return string.Join(" → ", ends) + " | " + p.GetTypeId() + " | " +
            (p.Diameter * 304.8).ToString("F3", CultureInfo.InvariantCulture) + " | " + string.Join(",", ids);
    }

    internal const string Pending = "Ожидает записи 01.02";

    internal static void Mark(Pipe p, Section s, int index, Piece item, bool pending = false,
        string? run = null, string? direction = null)
    {
        Parameter Get(string key)
        {
            var value = p.get_Parameter(Ids[key]);
            if (value == null || value.IsReadOnly)
                throw new InvalidOperationException("Недоступен параметр " + key + " у " + p.Id);
            return value;
        }
        Get(Run).Set(run ?? s.Key);
        Get(No).Set(index + 1);
        Get(Diameter).Set(s.Diameter / 304.8);
        Get(Steel).Set(s.Steel == 316 ? "AISI 316L" : "AISI 304");
        Get(Length).Set(item.Mount / 304.8);
        Get(Blank).Set(item.Stock.Length / 304.8);
        Get(Code).Set(item.Stock.Code);
        Get(Cut).Set(item.Waste > Planner.Epsilon ? 1 : 0);
        Get(Waste).Set(item.Waste / 304.8);
        Get(Weight).Set(item.Stock.Grams / 1000.0);
        Get(Direction).Set(direction ?? (s.Layout!.Stations.Length == 0 ? "Без стыков" : s.MouthAlongCount ? "К концу" : "К началу"));
        Get(Status).Set(pending ? Pending : direction != null ? "Проверено при записи" : "Проверено при нарезке");
        Get(Created).Set(pending ? 0 : 1);
        Get(Audit).Set(Stamp(p));
    }

    internal const string Linear = "• Габарит • Линейная длина";

    internal static void Bind(Document doc, bool addLinear = false)
    {
        var app = doc.Application;
        string original = app.SharedParametersFilename;
        string temp = Path.GetTempFileName();
        try
        {
            SocketFactory.Export("Shared.txt", temp);
            app.SharedParametersFilename = temp;
            var group = app.OpenSharedParameterFile().Groups.get_Item("ЛАГАРМА");
            var cats = app.Create.NewCategorySet();
            var pipe = Category.GetCategory(doc, BuiltInCategory.OST_PipeCurves);
            cats.Insert(pipe);
            var map = doc.ParameterBindings;
            foreach (string key in addLinear ? Fields.Concat(new[] { Linear }) : Fields)
            {
                var def = (ExternalDefinition)group.Definitions.get_Item(key);
                var existing = SharedParameterElement.Lookup(doc, def.GUID);
                var bound = existing?.GetDefinition();
                if (bound != null && map.Contains(bound))
                {
                    if (bound.Name != key || bound.ParameterType != def.ParameterType ||
                        !(map.get_Item(bound) is InstanceBinding binding) || !binding.Categories.Contains(pipe))
                        throw new InvalidOperationException("Несовместимая привязка «" + key + "». Параметр не изменён.");
                    continue;
                }
                if (!map.Insert(def, app.Create.NewInstanceBinding(cats), BuiltInParameterGroup.PG_IDENTITY_DATA))
                    throw new InvalidOperationException("Не удалось добавить «" + key + "». Проверьте привязки и GUID.");
            }
        }
        finally { app.SharedParametersFilename = original; File.Delete(temp); }
        doc.Regenerate();
    }

    internal static void Schedules(Document doc)
    {
        foreach (bool purchase in new[] { false, true })
        {
            string name = purchase ? Purchase : Install;
            var old = new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>()
                .FirstOrDefault(v => v.Name == name);
            ElementId Id(string key) => SharedParameterElement.Lookup(doc, Ids[key]).Id;
            var columns = purchase ? new[] { Code, Diameter, Steel, Blank, Weight } :
                new[] { Run, No, Diameter, Steel, Length, Blank, Code, Cut, Waste, Direction, Status };
            if (old != null)
            {
                var order = old.Definition.GetFieldOrder().Select(i => old.Definition.GetField(i).ParameterId).ToArray();
                if (columns.Any(key => !order.Contains(Id(key))) || !order.Contains(Id(Created)) ||
                    old.Definition.IsItemized == purchase)
                    throw new InvalidOperationException("В проекте уже есть другая ведомость «" + name + "».");
                continue;
            }
            var view = ViewSchedule.CreateSchedule(doc, new ElementId(BuiltInCategory.OST_PipeCurves));
            view.Name = name;
            var definition = view.Definition;
            var fields = definition.GetSchedulableFields();
            ScheduleField Field(string key)
            {
                var f = definition.AddField(fields.First(x => x.ParameterId == Id(key)));
                f.ColumnHeading = key.Replace(" Р11", "");
                f.GridColumnWidth = (key == Code || key == Run ? 38 : key == Status ? 48 : 25) / 304.8;
                if (key == Length || key == Blank || key == Waste || key == Diameter)
                {
                    f.ColumnHeading += ", мм";
                    f.SetFormatOptions(new FormatOptions(UnitTypeId.Millimeters) { Accuracy = .001 });
                }
                return f;
            }
            foreach (string key in columns)
            {
                var field = Field(key);
                if (key == Code && purchase || key == Run || key == No)
                    definition.AddSortGroupField(new ScheduleSortGroupField(field.FieldId));
                if (key == Weight)
                {
                    field.ColumnHeading = "Масса заготовок, кг";
                    field.DisplayType = ScheduleFieldDisplayType.Totals;
                    var count = definition.AddField(ScheduleFieldType.Count);
                    count.ColumnHeading = "Количество, шт.";
                }
            }
            var marker = Field(Created);
            marker.IsHidden = true;
            definition.AddFilter(new ScheduleFilter(marker.FieldId, ScheduleFilterType.Equal, 1));
            definition.IsItemized = !purchase;
        }
    }
}
#endif
