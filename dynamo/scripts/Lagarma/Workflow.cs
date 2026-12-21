using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using TrueBIM.App.Modules.Lagarma;

namespace Lagarma.Dynamo;

public static class Workflow
{
    private static void Require(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    private static string Mm(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string? Read(Pipe p, string key) => p.get_Parameter(Register.Ids[key])?.AsString();

    // Selection comes only from the active document. Recording can also consume the pending queue.
    public static string[] Run(Document doc, int[] ids, string stage, string options, bool apply)
    {
        Require(doc.Application.VersionNumber == "2021" && !doc.IsFamilyDocument && !doc.IsLinked, "Нужен проект Revit 2021.");
        Require(!doc.IsModifiable && !doc.IsReadOnly, "Завершите редактирование модели.");
        var selected = ids.Distinct().Select(i => doc.GetElement(new ElementId(i))).OfType<Pipe>().ToList();
        var report = new List<string>();
        if (stage == "01.01") Cut(doc, selected, options, apply, report);
        else if (stage == "01.02")
        {
            if (options == "очередь")
                selected = new FilteredElementCollector(doc).OfClass(typeof(Pipe)).Cast<Pipe>()
                    .Where(p => Read(p, Register.Status) == Register.Pending).ToList();
            else Require(options == "выбор", "Область записи — очередь или выбор.");
            Record(doc, selected, apply, report);
        }
        else throw new ArgumentException("Неверный этап.");
        return report.ToArray();
    }

    private static void CheckFields(Pipe pipe)
    {
        var flag = pipe.GetParameters("• Тип подсчета");
        Require(flag.Count == 0 || flag.Count == 1 && flag[0].StorageType == StorageType.Integer && flag[0].AsInteger() == 0,
            "Проверьте поле «• Тип подсчета».");
        var existing = pipe.GetParameters(Register.Linear);
        Require(existing.Count == 0 || existing.Count == 1 && !existing[0].IsReadOnly &&
            existing[0].StorageType == StorageType.Double && existing[0].Definition.ParameterType == ParameterType.Length,
            "Требуется доступное для записи поле длины экземпляра «" + Register.Linear + "».");
    }

    private static void Cut(Document doc, List<Pipe> input, string options, bool apply, List<string> report)
    {
        Require(input.Count != 0, "Предварительно выделите прямые трубы ЛАГАРМА в Revit.");
        var args = options.Split('|');
        Require(args.Length == 4, "Проверьте входы 01.01.");
        var index = Array.IndexOf(new[] { "стыки", "остаток", "целые" }, args[0]);
        Require(index >= 0, "Режим — стыки, остаток или целые.");
        double minimum = double.Parse(args[1].Replace(',', '.'), CultureInfo.InvariantCulture);
        Require(minimum >= 1 && minimum <= 3000, "Минимум от 1 до 3000 мм.");
        Require(args[2] == "а" || args[2] == "б", "Отсчёт — А или Б.");
        Require(new[] { "а", "б", "авто" }.Contains(args[3]), "Раструб — А, Б или авто.");
        var sections = new List<Section>();
        foreach (var pipe in input)
        {
            var s = Section.Inspect(doc, pipe.Id);
            s.Minimum = minimum;
            s.Mode = (Mode)index;
            s.Reverse = args[2] == "б";
            if (args[3] != "авто") s.OpeningAtB = args[3] == "б";
            s.Recalculate();
            if (s.Problem.Length > 0 || s.Length > 100000 + Planner.Epsilon)
            {
                report.Add("Пропуск " + pipe.Id + " • " + (s.Problem.Length > 0 ? s.Problem : "Участок длиннее 100 м."));
                continue;
            }
            try { CheckFields(pipe); }
            catch (InvalidOperationException ex) { report.Add("Пропуск " + pipe.Id + " • " + ex.Message); continue; }
            var plan = s.Layout!;
            report.Add(s.Key + " • " + Mm(s.Length) + " мм • " + string.Join(" + ", plan.Parts.Select(p =>
                Mm(p.Mount) + (p.Waste > Planner.Epsilon ? " из " + p.Stock.Length : ""))) +
                " • стыков " + plan.Stations.Length + " • остаток " + Mm(plan.Parts.Sum(p => p.Waste)) +
                " • А " + Section.Position(s.A) + " • Б " + Section.Position(s.B) +
                (plan.Stations.Length == 0 ? "" : s.OpeningAtB == true ? " • раструбы к Б" : " • раструбы к А"));
            sections.Add(s);
        }
        if (!apply || sections.Count == 0)
        {
            report.Insert(0, "Без изменений. Подходящих участков " + sections.Count);
            return;
        }
        var result = CutEngine.Apply(doc, sections, pending: true);
        report.Insert(0, "Труб " + result.Sum(r => r.Segments.Count) + " • раструбов " +
            result.Sum(r => r.Sockets.Count) + ". Запустите 01.02 для записи в заказ.");
    }

    private static double Mount(Pipe pipe, Section s, out string direction)
    {
        var points = new List<XYZ>();
        bool? forward = null;
        foreach (var port in CutEngine.Ends(pipe))
        {
            var adjacent = CutEngine.Neighbours(port).SingleOrDefault();
            if (!(adjacent?.Owner is FamilyInstance fit) || fit.Symbol.Family.Name != SocketFactory.Name)
            {
                points.Add(port.Origin);
                continue;
            }
            var frame = fit.GetTransform();
            var axis = frame.BasisX.DotProduct(s.U);
            var pair = fit.MEPModel.ConnectorManager.Connectors.Cast<Connector>().Where(c => c.ConnectorType == ConnectorType.End).ToArray();
            Require(fit.Symbol.Id == s.SocketId && Math.Abs(axis) > .999999 && pair.Length == 2 &&
                pair.All(c => c.IsConnected && CutEngine.Neighbours(c).Length == 1 && Math.Abs(609.6 * c.Radius - s.Diameter) < .001) &&
                adjacent.Origin.DistanceTo(port.Origin) * 304.8 < .001 &&
                (frame.Origin - port.Origin).CrossProduct(s.U).GetLength() * 304.8 < .001, "Проверьте раструб " + fit.Id);
            Require(!forward.HasValue || forward.Value == (axis > 0), "Встречные раструбы.");
            forward = axis > 0;
            points.Add(frame.Origin);
        }
        direction = forward == null ? "Без стыков" : forward.Value ? "К концу" : "К началу";
        return points[0].DistanceTo(points[1]) * 304.8;
    }

    private static void Record(Document doc, List<Pipe> pipes, bool apply, List<string> report)
    {
        var rows = new List<(Pipe pipe, Section section, Piece piece, string run, int index, string direction)>();
        foreach (var pipe in pipes)
        {
            try
            {
                var s = Section.Inspect(doc, pipe.Id, forOrder: true);
                Require(s.Issue.Length == 0, s.Issue);
                string? old = Read(pipe, Register.Audit);
                Require(string.IsNullOrEmpty(old) || old == s.Original, "Геометрия или связи изменены. Перепроверьте участок.");
                CheckFields(pipe);
                double mount = Mount(pipe, s, out string direction);
                var part = Planner.ForOrder(mount, s.Diameter, s.Steel)
                    ?? throw new InvalidOperationException("Сначала разделите трубу. Длина превышает 3000 мм.");
                string run = s.Key;
                int index = 0;
                if (!string.IsNullOrEmpty(old))
                {
                    Require(Math.Abs(pipe.get_Parameter(Register.Ids[Register.Length]).AsDouble() * 304.8 - mount) < .001,
                        "Длина между основаниями изменилась.");
                    run = Read(pipe, Register.Run)!;
                    index = pipe.get_Parameter(Register.Ids[Register.No]).AsInteger() - 1;
                    direction = Read(pipe, Register.Direction)!;
                    Require(!string.IsNullOrEmpty(run) && index >= 0, "Нет номера участка или отрезка.");
                }

                rows.Add((pipe, s, part, run, index, direction));
                report.Add(pipe.Id + " • " + Mm(mount) + " из " + part.Stock.Length + " мм • " + part.Stock.Code +
                    " • остаток " + Mm(part.Waste) + " мм");
            }
            catch (InvalidOperationException ex) { report.Add("Пропуск " + pipe.Id + " • " + ex.Message); }
        }
        if (!apply || rows.Count == 0 || rows.Count != pipes.Count)
        {
            report.Insert(0, "Без записи. Готово " + rows.Count + " из " + pipes.Count +
                (pipes.Count == 0 ? ". Для ручных стыков укажите «выбор»." : rows.Count != pipes.Count ? ". Исправьте пропуски." : "."));
            return;
        }
        using var tx = new Transaction(doc, "ЛАГАРМА Р11 • Записать длины");
        tx.Start();
        try
        {
            Register.Bind(doc, addLinear: rows.All(x => x.pipe.GetParameters(Register.Linear).Count == 0));
            foreach (var row in rows)
            {
                Register.Mark(row.pipe, row.section, row.index, row.piece, run: row.run, direction: row.direction);
                row.pipe.GetParameters(Register.Linear).Single().Set(row.piece.Stock.Length / 304.8);
            }
            Register.Schedules(doc);
            doc.Regenerate();
            foreach (var row in rows)
            {
                var pipe = row.pipe;
                Require(Read(pipe, Register.Code) == row.piece.Stock.Code &&
                    Math.Abs(pipe.GetParameters(Register.Linear).Single().AsDouble() * 304.8 - row.piece.Stock.Length) < .001 &&
                    Math.Abs(pipe.get_Parameter(Register.Ids[Register.Length]).AsDouble() * 304.8 - row.piece.Mount) < .001 &&
                    Read(pipe, Register.Audit) == row.section.Original, "Ошибка проверки " + pipe.Id);
            }
            Require(tx.Commit() == TransactionStatus.Committed, "Revit отменил запись.");
        }
        catch
        {
            if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
            throw;
        }
        report.Insert(0, "Записано " + rows.Count + " • масса заготовок " +
            Mm(rows.Sum(x => x.piece.Stock.Grams) / 1000.0) + " кг.");
    }
}
