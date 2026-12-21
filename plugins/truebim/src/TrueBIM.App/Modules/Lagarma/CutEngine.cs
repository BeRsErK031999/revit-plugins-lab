#if REVIT2021_OR_GREATER && !REVIT2022_OR_GREATER
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.DB.Mechanical;
using System;
using System.Collections.Generic;
using System.Linq;

namespace TrueBIM.App.Modules.Lagarma;

internal static class CutEngine
{
    internal static Connector[] Ends(Pipe p) => p.ConnectorManager.Connectors.Cast<Connector>()
        .Where(c => c.ConnectorType == ConnectorType.End).ToArray();
    internal static Connector[] Neighbours(Connector c) => c.AllRefs.Cast<Connector>()
        .Where(x => x.ConnectorType != ConnectorType.Logical && x.Owner.Id != c.Owner.Id &&
            x.Domain == Domain.DomainPiping && c.IsConnectedTo(x)).ToArray();
    private const double Tol = .001 / 304.8;
    private static bool Close(XYZ a, XYZ b) => a.DistanceTo(b) < Tol;
    private static void Check(bool ok, string issue)
    {
        if (!ok) throw new InvalidOperationException(issue);
    }
    private static Connector[] Ports(FamilyInstance f, Section s) => f.MEPModel.ConnectorManager.Connectors
        .Cast<Connector>().Where(x => x.ConnectorType == ConnectorType.End).OrderBy(x => x.Origin.DotProduct(s.U)).ToArray();
    private static Pipe PipeAt(Document doc, ElementId id) => (Pipe)doc.GetElement(id);
    private static Line Axis(Pipe p) => (Line)((LocationCurve)p.Location).Curve;
    private static FamilyInstance Fitting(Document doc, ElementId id) => (FamilyInstance)doc.GetElement(id);
    private static Connector PortAt(Pipe p, XYZ at) => Ends(p).SingleOrDefault(c => Close(c.Origin, at))
        ?? throw new InvalidOperationException("Не найден торец " + p.Id + " в " + Section.Position(at) +
            " • " + string.Join(" / ", Ends(p).Select(c => Section.Position(c.Origin))));

    internal sealed class ResultRow
    {
        internal readonly Section Source;
        internal readonly List<ElementId> Segments = new();
        internal readonly List<ElementId> Sockets = new();
        internal double Left, Right;
        internal readonly bool Pending;
        internal ResultRow(Section source, bool pending) { Source = source; Pending = pending; }
    }

    private sealed class StopOnError : IFailuresPreprocessor
    {
        internal string? Error;
        public FailureProcessingResult PreprocessFailures(FailuresAccessor fa)
        {
            var issues = fa.GetFailureMessages();
            if (issues.Count == 0) return FailureProcessingResult.Continue;
            Error = string.Join("\n", issues.Select(x => x.GetDescriptionText()).Distinct());
            return FailureProcessingResult.ProceedWithRollBack;
        }
    }

    internal static List<ResultRow> Apply(Document doc, IReadOnlyList<Section> sections, bool pending = false)
    {
        var rows = new List<ResultRow>();
        if (sections.Count == 0) return rows;
        foreach (Section s in sections)
        {
            s.Recalculate();
            Check(s.Problem.Length == 0, s.Id + " • " + s.Problem);
            var fresh = Section.Inspect(doc, s.Id);
            Check(fresh.Issue.Length == 0 && fresh.Original == s.Original && fresh.SocketId == s.SocketId &&
                fresh.RequiredOpening == s.RequiredOpening && fresh.SystemType == s.SystemType &&
                fresh.SegmentId == s.SegmentId && Close(s.A, fresh.A) && Close(s.B, fresh.B),
                "Обновите просмотр участка " + s.Id + ". " + fresh.Issue);
        }
        const string title = "ЛАГАРМА — Нарезать трубы";
        using var group = new TransactionGroup(doc, title);
        group.Start();
        try
        {
            using (var tx = new Transaction(doc, title))
            {
                tx.Start();
                var failures = new StopOnError();
                tx.SetFailureHandlingOptions(tx.GetFailureHandlingOptions()
                    .SetFailuresPreprocessor(failures).SetClearAfterRollback(true));
                try
                {
                    Register.Bind(doc);
                    foreach (var s in sections)
                    {
                        try { rows.Add(Process(doc, s, pending)); }
                        catch (Exception ex) { throw new InvalidOperationException("Труба " + s.Id + " • " + ex.Message, ex); }
                    }
                    Register.Schedules(doc);
                    doc.Regenerate();
                    foreach (var row in rows) Verify(doc, row);
                    Check(tx.Commit() == TransactionStatus.Committed, failures.Error ?? "Revit отменил нарезку.");
                }
                catch
                {
                    if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
                    throw;
                }
            }
            foreach (var row in rows) Verify(doc, row);
            Check(group.Assimilate() == TransactionStatus.Committed, "Не удалось завершить нарезку.");
            return rows;
        }
        catch
        {
            if (group.GetStatus() == TransactionStatus.Started) group.RollBack();
            throw;
        }
    }

    private static ResultRow Process(Document doc, Section s, bool pending)
    {
        var row = new ResultRow(s, pending);
        var plan = s.Layout!;
        row.Segments.Add(s.Id);
        // BreakCurve can keep either half under the original ID. Locate each station afresh.
        foreach (double station in plan.Stations.Reverse())
        {
            XYZ point = s.Point(station);
            var target = row.Segments.SingleOrDefault(id => Axis(PipeAt(doc, id)).Distance(point) < Tol)
                ?? throw new InvalidOperationException("Вне оси " + Section.Position(point) + " • " +
                    string.Join(", ", row.Segments.Select(id => Axis(PipeAt(doc, id)).Distance(point) * 304.8)));
            var added = PlumbingUtils.BreakCurve(doc, target, point);
            Check(added != ElementId.InvalidElementId, "Revit не смог разделить трубу.");
            row.Segments.Add(added);
            doc.Regenerate();
            // The disconnected half can lose its type before the next break.
            foreach (var id in new[] { target, added })
            {
                var half = PipeAt(doc, id);
                if (half.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM).AsElementId() == ElementId.InvalidElementId
                    && s.SystemType != ElementId.InvalidElementId)
                    half.SetSystemType(s.SystemType);
            }
            doc.Regenerate();
        }
        double Mid(ElementId id) => Axis(PipeAt(doc, id)).Evaluate(.5, true).DotProduct(s.U);
        row.Segments.Sort((a, b) => Mid(a).CompareTo(Mid(b)));

        foreach (double station in plan.Stations)
        {
            int j = row.Sockets.Count;
            var fit = Place(doc, s, s.Point(station), row.Segments[j], row.Segments[j + 1]);
            var cc = Ports(fit, s);
            Check(cc.Length == 2, "Требуется два порта.");
            var offset = cc.Select(c => 304.8 * (c.Origin - s.Point(station)).DotProduct(s.U)).ToArray();
            if (row.Sockets.Count == 0) { row.Left = offset[0]; row.Right = offset[1]; }
            Check(Math.Abs(row.Left - offset[0]) < .001 && Math.Abs(row.Right - offset[1]) < .001 &&
                offset[1] - offset[0] > .001 && offset[0] <= .001 && offset[1] >= -.001,
                "Несогласованные смещения портов.");
            row.Sockets.Add(fit.Id);
#if LAGARMA_QA
            if (FailSecond && j == 1) throw new InvalidOperationException("QA: отказ второго стыка");
#endif
        }
        for (int i = 0; i < row.Segments.Count; i++)
        {
            var p = PipeAt(doc, row.Segments[i]);
            foreach (var field in s.Values)
            {
                var v = p.Parameters.Cast<Parameter>().SingleOrDefault(x => x.Id == field.Key);
                Check(v != null && v.StorageType == field.Storage, "Не сохранён параметр " + field.Key);
                if (Equals(Section.ReadValue(v!), field.Value)) continue;
                Check(!v!.IsReadOnly, "Недоступен " + v.Definition.Name);
                switch (field.Value)
                {
                    case string text: v.Set(text); break;
                    case double n: v.Set(n); break;
                    case int n: v.Set(n); break;
                    case ElementId id: v.Set(id); break;
                }
            }
            Register.Mark(p, s, i, plan.Parts[i], pending);
        }
        doc.Regenerate();
        Verify(doc, row);
        return row;
    }
#if LAGARMA_QA
    internal static bool FailSecond { get; set; }
#endif

    private static FamilyInstance Place(Document doc, Section s, XYZ station, ElementId left, ElementId right)
    {
        var a = PipeAt(doc, s.MouthAlongCount ? left : right);
        var b = PipeAt(doc, s.MouthAlongCount ? right : left);
        var routing = a.PipeType.RoutingPreferenceManager;
        const RoutingPreferenceRuleGroupType group = RoutingPreferenceRuleGroupType.Unions;
        var rule = new RoutingPreferenceRule(s.SocketId!, "ЛАГАРМА • только для нарезки");
        rule.AddCriterion(new PrimarySizeCriterion(50 / 304.8, 110 / 304.8));
        bool temporary = routing.GetNumberOfRules(group) == 0 || routing.GetRule(group, 0).MEPPartId != s.SocketId;
        if (temporary) routing.AddRule(group, rule, 0);
        FamilyInstance instance;
        try
        {
            doc.Regenerate();
            // The first connector determines which way the open socket faces.
            // Revit trims both segments here. Verify the offsets without a second trim.
            instance = doc.Create.NewUnionFitting(PortAt(b, station), PortAt(a, station));
            doc.Regenerate();
        }
        finally { if (temporary) routing.RemoveRule(group, 0); }
        var frame = instance.GetTransform();
        var to = s.MouthAlongCount ? s.U : -s.U;
        Check(instance.MEPModel is MechanicalFitting fitting && fitting.PartType == PartType.Union &&
            instance.Symbol.get_Parameter(Register.Ids["Материал"])?.AsString() == SocketFactory.Metal(s.Steel) &&
            instance.Symbol.Id == s.SocketId && Close(frame.Origin, station) && Close(frame.BasisX, to),
            "Неверная вставка " + instance.Symbol.Family.Name + " " + instance.Symbol.Name +
            " • " + Section.Position(frame.Origin - station) + " • " + frame.BasisX + " вместо " + to);
        return instance;
    }

    internal static void Verify(Document d, ResultRow row)
    {
        var s = row.Source;
        var layout = s.Layout!;
        var spans = layout.Intervals(row.Left, row.Right);
        Check(row.Segments.Count == layout.Parts.Length && row.Sockets.Count == layout.Stations.Length, "Число элементов.");
        double total = 0;
        for (int i = 0; i < row.Segments.Count; i++)
        {
            var p = PipeAt(d, row.Segments[i]);
            var curve = Axis(p);
            total += curve.Length;
            Check(p.GetTypeId() == s.TypeId && p.PipeSegment.Id == s.SegmentId &&
                p.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM).AsElementId() == s.SystemType &&
                Math.Abs(p.Diameter * 304.8 - s.Diameter) < .001 && p.ReferenceLevel.Id == s.LevelId,
                $"Труба {p.Id}. Тип {p.GetTypeId()}/{s.TypeId}, уровень {p.ReferenceLevel.Id}/{s.LevelId}, " +
                $"сегмент {p.PipeSegment.Id}/{s.SegmentId}, Ø{p.Diameter * 304.8}/{s.Diameter}, " +
                $"система {p.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM).AsElementId()}/{s.SystemType}");
            Check(Ends(p).Length == 2 && Math.Abs(curve.Direction.DotProduct(s.U)) > 1 - 1e-10, "Изменился уклон • " + p.Id);
            foreach (var field in s.Values)
            {
                var v = p.Parameters.Cast<Parameter>().Single(x => x.Id == field.Key);
                Check(Equals(Section.ReadValue(v), field.Value), "Изменён параметр " + v.Definition.Name);
            }
            var part = layout.Parts[i];
            Parameter Get(string key) => p.get_Parameter(Register.Ids[key]);
            Check(Get(Register.Code).AsString() == part.Stock.Code && Get(Register.Run).AsString() == s.Key &&
                Get(Register.No).AsInteger() == i + 1 && Get(Register.Created).AsInteger() == (row.Pending ? 0 : 1) &&
                Math.Abs(Get(Register.Length).AsDouble() * 304.8 - part.Mount) < .001 &&
                Math.Abs(Get(Register.Weight).AsDouble() * 1000 - part.Stock.Grams) < .001 &&
                Math.Abs(Get(Register.Blank).AsDouble() * 304.8 - part.Stock.Length) < .001 &&
                Math.Abs(Get(Register.Waste).AsDouble() * 304.8 - part.Waste) < .001 &&
                Get(Register.Cut).AsInteger() == (part.Waste > Planner.Epsilon ? 1 : 0) &&
                Get(Register.Steel).AsString() == (s.Steel == 316 ? "AISI 316L" : "AISI 304") &&
                Math.Abs(Get(Register.Diameter).AsDouble() * 304.8 - s.Diameter) < .001 &&
                Get(Register.Status).AsString() == (row.Pending ? Register.Pending : "Проверено при нарезке") &&
                Get(Register.Audit).AsString() == Register.Stamp(p), "Неверные данные для ведомости • " + p.Id);
            foreach (int side in new[] { 0, 1 })
            {
                XYZ point = s.Point(side == 0 ? spans[i].Start : spans[i].End);
                var port = PortAt(p, point);
                var refs = Neighbours(port);
                if (i + side > 0 && i + side < spans.Length)
                {
                    Check(port.IsConnected && refs.Length == 1 && refs[0].Owner.Id == row.Sockets[i + side - 1],
                        "Разрыв у раструба • " + p.Id);
                    continue;
                }
                var ext = s.OutsidePorts.Single(o => Close(o.Point, point));
                if (ext.Owner == null) Check(!port.IsConnected && refs.Length == 0, "Занят свободный торец.");
                else
                {
                    Check(refs.Length == 1 && refs[0].Owner.Id == ext.Owner && refs[0].Owner.GetTypeId() == ext.Type &&
                        Close(refs[0].Origin, point) && Close(refs[0].CoordinateSystem.BasisZ, ext.Normal!),
                        "Нарушена внешняя связь • " + ext.Owner);
                    if (ext.Transform != null) Check(ext.Transform.AlmostEqual(((FamilyInstance)refs[0].Owner).GetTransform()),
                        "Сдвинут соседний фитинг • " + ext.Owner);
                }
            }
        }
        for (int j = 0; j < row.Sockets.Count; j++)
        {
            var socket = Fitting(d, row.Sockets[j]);
            var frame = socket.GetTransform();
            var center = s.Point(layout.Stations[j]);
            Check(socket.Symbol.Id == s.SocketId && Close(frame.Origin, center) &&
                Close(frame.BasisX, s.MouthAlongCount ? s.U : -s.U) &&
                Math.Abs(socket.get_Parameter(Register.Ids["Длина раструба"]).AsDouble() * 304.8 -
                    (s.Diameter == 50 ? 42 : s.Diameter == 75 ? 50 : 57)) < .001,
                "Неверная вставка, основание или ориентация • " + socket.Id);
            var ports = Ports(socket, s);
            Check(ports.Length == 2, "Изменилось число портов.");
            total += ports[0].Origin.DistanceTo(ports[1].Origin);
            for (int k = 0; k < 2; k++)
            {
                var port = ports[k];
                Check(port.IsConnected && Neighbours(port).Single().Owner.Id == row.Segments[j + k] &&
                    port.Shape == ConnectorProfileType.Round && Math.Abs(port.Radius * 609.6 - s.Diameter) < .001 &&
                    Close(port.Origin, center + s.U * ((k == 0 ? row.Left : row.Right) / 304.8)) &&
                    Close(port.CoordinateSystem.BasisZ, k == 0 ? -s.U : s.U), "Подключение раструба • " + socket.Id);
            }
        }
        Check(Math.Abs(total * 304.8 - layout.Length) < .001, "Баланс длин не совпадает.");
    }
}
#endif
