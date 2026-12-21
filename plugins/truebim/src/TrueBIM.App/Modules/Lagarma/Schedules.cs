#if REVIT2021_OR_GREATER && !REVIT2022_OR_GREATER
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using System;
using System.Collections.Generic;
using System.Linq;

namespace TrueBIM.App.Modules.Lagarma;

internal enum ScheduleKind { Pipes, Elbows, Installation }

internal static class Schedules
{
    internal const string Pipes = "ЛАГАРМА Р11", Elbows = "ЛАГАРМА Р20", Install = "ЛАГАРМА Р11 • Монтаж";
    internal const string Sample = "ЛАГАРМА • Образец каталога";

    internal static bool IsSample(Pipe pipe) =>
        pipe.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() == Sample;

    // Recording a manual split is explicit. Never mark other pipes in the project.
    internal static void RecordManual(Document doc, IReadOnlyList<Pipe> input)
    {
        if (input.Count == 0) return;
        var rows = new List<(Pipe pipe, Section section, Piece piece, string direction)>();
        foreach (var p in input)
        {
            void Check(bool ok, string issue)
            {
                if (!ok) throw new InvalidOperationException("Труба " + p.Id + " • " + issue);
            }
            var s = Section.Inspect(doc, p.Id, forOrder: true);
            Check(s.Issue.Length == 0, s.Issue);
            Check(string.IsNullOrEmpty(p.get_Parameter(Register.Ids[Register.Audit])?.AsString()),
                "Участок уже имеет данные нарезки.");
            bool? forward = null;
            foreach (var port in CutEngine.Ends(p))
            {
                if (CutEngine.Neighbours(port).SingleOrDefault()?.Owner is not FamilyInstance fit ||
                    fit.Symbol.Family.Name != SocketFactory.Name) continue;
                var frame = fit.GetTransform();
                double axis = frame.BasisX.DotProduct(s.U);
                var pair = fit.MEPModel.ConnectorManager.Connectors.Cast<Connector>()
                    .Where(c => c.ConnectorType == ConnectorType.End).ToArray();
                Check(fit.Symbol.Id == s.SocketId && Math.Abs(axis) > .999999 && pair.Length == 2 &&
                    pair.All(c => c.IsConnected && CutEngine.Neighbours(c).Length == 1 &&
                        Math.Abs(609.6 * c.Radius - s.Diameter) < .001 && c.Origin.DistanceTo(port.Origin) * 304.8 < .001),
                    "Проверьте подключение и версию раструба " + fit.Id);
                Check(!forward.HasValue || forward.Value == (axis > 0), "Встречные раструбы.");
                forward = axis > 0;
            }
            var part = Planner.ForOrder(s.Length, s.Diameter, s.Steel);
            Check(part != null, "Длина превышает 3000 мм. Сначала выполните нарезку.");
            rows.Add((p, s, part!, forward == null ? "Без стыков" : forward.Value ? "К концу" : "К началу"));
        }
        Register.Bind(doc, addLinear: input.All(p => p.GetParameters(Register.Linear).Count == 0));
        foreach (var row in rows) Register.Mark(row.pipe, row.section, 0, row.piece, row.direction);
        doc.Regenerate();
    }

    internal static void ValidatePipes(Document doc)
    {
        var marked = new FilteredElementCollector(doc).OfClass(typeof(Pipe)).Cast<Pipe>()
            .Where(p => p.get_Parameter(Register.Ids[Register.Created])?.AsInteger() == 1).ToList();
        if (marked.Count == 0)
            throw new InvalidOperationException("Сначала нарежьте трубы по каталогу или выделите отрезки после ручного разделения.");
        foreach (var p in marked)
        {
            Parameter Get(string key) => p.get_Parameter(Register.Ids[key]);
            if (Get(Register.Audit)?.AsString() != Register.Stamp(p) ||
                Math.Abs(p.get_Parameter(BuiltInParameter.CURVE_ELEM_LENGTH).AsDouble() - Get(Register.Length).AsDouble()) * 304.8 >= .001)
                throw new InvalidOperationException("Изменилась длина или подключение трубы " + p.Id +
                    ". Проверьте участок перед созданием спецификации.");
        }
    }

    internal static ViewSchedule Create(Document doc, ScheduleKind kind, string name)
    {
        bool elbows = kind == ScheduleKind.Elbows;
        bool installation = kind == ScheduleKind.Installation;
        if (!elbows) ValidatePipes(doc);
        var category = elbows ? BuiltInCategory.OST_PipeFitting : BuiltInCategory.OST_PipeCurves;
        var view = ViewSchedule.CreateSchedule(doc, new ElementId(category));
        view.Name = name;
        var def = view.Definition;
        var fields = def.GetSchedulableFields();
        ScheduleField Add(ElementId id, string heading, int width = 25)
        {
            var field = fields.FirstOrDefault(x => x.ParameterId == id)
                ?? throw new InvalidOperationException("Недоступно поле «" + heading + "». Проверьте семейство ЛАГАРМА.");
            var f = def.AddField(field);
            f.ColumnHeading = heading;
            f.GridColumnWidth = width / 304.8;
            return f;
        }
        ScheduleField Shared(string key, string heading, int width = 25)
        {
            var p = SharedParameterElement.Lookup(doc, Register.Ids[key]) ??
                throw new InvalidOperationException("Нет поля «" + key + "». Загрузите семейство ЛАГАРМА.");
            return Add(p.Id, heading, width);
        }
        void Sort(ScheduleField field) => def.AddSortGroupField(new ScheduleSortGroupField(field.FieldId));
        void Millimeters(ScheduleField field) => field.SetFormatOptions(new FormatOptions(UnitTypeId.Millimeters) { Accuracy = .1 });
        void Filter(ScheduleField field, ScheduleFilter filter)
        {
            field.IsHidden = true;
            def.AddFilter(filter);
        }
        if (installation)
        {
            Sort(Shared(Register.Run, "Участок", 34));
            Sort(Shared(Register.No, "№", 14));
        }
        var code = Shared(elbows ? "Артикул" : Register.Code, "Артикул", 38);
        if (!installation) Sort(code);
        Millimeters(Shared(Register.Diameter, "Ø, мм", 18));
        Shared(elbows ? "Материал" : Register.Steel, "Сталь", elbows ? 54 : 26);
        if (elbows)
        {
            var angle = Shared("Поворот", "Угол");
            angle.SetFormatOptions(new FormatOptions(UnitTypeId.Degrees) { Accuracy = .1 });
            def.AddFilter(new ScheduleFilter(code.FieldId, ScheduleFilterType.BeginsWith, "Р20."));
            var samples = Add(new ElementId(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS), "Комментарии");
            Filter(samples, new ScheduleFilter(samples.FieldId, ScheduleFilterType.NotEqual, Sample));
        }
        else
        {
            if (installation) Millimeters(Add(new ElementId(BuiltInParameter.CURVE_ELEM_LENGTH), "Длина, мм"));
            Millimeters(Shared(Register.Blank, "Заготовка, мм", 30));
            if (installation)
            {
                Millimeters(Shared(Register.Waste, "Остаток, мм"));
                Shared(Register.Direction, "Раструб", 32);
                Shared(Register.Status, "Проверка", 48);
            }
        }
        var count = def.AddField(ScheduleFieldType.Count);
        count.ColumnHeading = "Количество, шт.";
        count.GridColumnWidth = 31 / 304.8;
        var weight = Shared(elbows ? "Масса, кг" : Register.Weight, "Масса всего, кг", 32);
        weight.DisplayType = ScheduleFieldDisplayType.Totals;
        weight.SetFormatOptions(new FormatOptions(UnitTypeId.Fixed) { Accuracy = .01 });
        var marker = Shared(elbows ? "Каталожное исполнение" : Register.Created, "В заказе");
        Filter(marker, new ScheduleFilter(marker.FieldId, ScheduleFilterType.Equal, 1));
        def.IsItemized = installation;
        return view;
    }
}
#endif
