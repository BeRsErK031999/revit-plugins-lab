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

    internal static void CheckCompatibility(Pipe pipe)
    {
        var flag = pipe.GetParameters("• Тип подсчета");
        if (flag.Count != 0 && (flag.Count != 1 || flag[0].StorageType != StorageType.Integer || flag[0].AsInteger() != 0))
            throw new InvalidOperationException("Проверьте поле «• Тип подсчета».");
        var linear = pipe.GetParameters(Linear);
        if (linear.Count != 0 && (linear.Count != 1 || linear[0].IsReadOnly ||
            linear[0].StorageType != StorageType.Double || linear[0].Definition.ParameterType != ParameterType.Length))
            throw new InvalidOperationException("Проверьте длину экземпляра «" + Linear + "».");
    }

    internal static void Mark(Pipe p, Section s, int index, Piece item, string? direction = null)
    {
        Parameter Get(string key)
        {
            var value = p.get_Parameter(Ids[key]);
            if (value == null || value.IsReadOnly)
                throw new InvalidOperationException("Недоступен параметр " + key + " у " + p.Id);
            return value;
        }
        Get(Run).Set(s.Key);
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
        Get(Status).Set(direction != null ? "Проверено при записи" : "Проверено при нарезке");
        Get(Created).Set(1);
        p.GetParameters(Linear).Single().Set(item.Stock.Length / 304.8);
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
}
#endif
