using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using TrueBIM.App.Commands;
using TrueBIM.App.Modules.Lagarma;
using RvtApp = Autodesk.Revit.ApplicationServices.Application;

namespace TrueBIM.LocalTests;

[Transaction(TransactionMode.Manual)]
public sealed class CheckR11 : IExternalCommand
{
    private sealed class Reload : IFamilyLoadOptions
    {
        public bool OnFamilyFound(bool used, out bool overwrite) { overwrite = true; return true; }
        public bool OnSharedFamilyFound(Family shared, bool used, out FamilySource source, out bool overwrite)
        { source = FamilySource.Family; overwrite = true; return true; }
    }

    private string root = "";
    private string report = "";
    private string socket = "";
    private ElementId level = ElementId.InvalidElementId;
    private ElementId system = ElementId.InvalidElementId;
    private static double Ft(double n) => n / 304.8;
    private static XYZ P(double x, double y, double z = 275) => new(Ft(x), Ft(y), Ft(z));
    private static IEnumerable<T> All<T>(Document d) where T : Element =>
        new FilteredElementCollector(d).OfClass(typeof(T)).Cast<T>();

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var choose = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Проект (*.rvt)|*.rvt",
            Title = "Копия каталога ЛАГАРМА с образцами системных труб"
        };
        if (choose.ShowDialog() != true) return Result.Cancelled;
        string folder = Path.Combine(Path.GetDirectoryName(choose.FileName)!, "Проверка Р11 " + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        try
        {
            Run(commandData.Application.Application, choose.FileName, folder);
            TaskDialog.Show("Р11", "Проверки завершены.\n" + folder);
            return Result.Succeeded;
        }
        catch (Exception ex) { message = ex.Message + "\n" + folder; return Result.Failed; }
    }

    private void Log(string step, object ids, string expected, string actual, bool ok = true)
    {
        string Text(object o) => o.ToString().Replace(";", ",").Replace("\r", " ").Replace("\n", " ");
        File.AppendAllText(report, string.Join(";", new[] { Text(step), Text(ids), Text(expected), Text(actual), ok ? "OK" : "Ошибка" }) + "\r\n");
        if (!ok) throw new InvalidOperationException(step + " • " + ids + " • " + actual);
    }

    private static void Edit(Document d, Action action)
    {
        using var tx = new Transaction(d, "Контрольная модель Р11");
        tx.Start();
        try
        {
            action();
            if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit отменил подготовку примера.");
        }
        catch
        {
            if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
            throw;
        }
    }

    public void Run(RvtApp app, string source, string folder)
    {
        root = Directory.CreateDirectory(folder).FullName;
        report = Path.Combine(root, "Протокол.csv");
        socket = Path.Combine(root, SocketFactory.Name + ".rfa");
        File.WriteAllText(report, "Проверка;ID;Ожидалось;Получено;Статус\r\n", new UTF8Encoding(true));
        try
        {
            Log("Revit", "—", "2021", app.VersionNumber + " " + app.VersionBuild, app.VersionNumber == "2021");
            string template = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"Autodesk\RVT 2021\Family Templates\English\Metric Generic Model.rft");
            SocketFactory.Create(app, socket, template);
            var family = app.OpenDocumentFile(socket);
            try
            {
                var connectors = All<ConnectorElement>(family).OrderBy(x => x.Origin.X).ToList();
                var kind = (PartType)family.OwnerFamily.get_Parameter(BuiltInParameter.FAMILY_CONTENT_PART_TYPE).AsInteger();
                var offsets = string.Join(" / ", connectors.Select(x => (x.Origin.X * 304.8).ToString("0.####")));
                Log("Семейство", family.OwnerFamily.Id, "Union, 2 порта, 2 стали", kind + " • " + offsets,
                    kind == PartType.Union && connectors.Count == 2 && family.FamilyManager.Types.Size == 2 &&
                    connectors[0].Direction.DotProduct(connectors[1].Direction) < -.99999);
            }
            finally { family.Close(false); }
            string copy = Path.Combine(root, "Каталог для проверки.rvt");
            File.Copy(source, copy);
            var d = app.OpenDocumentFile(copy);
            List<CutEngine.ResultRow> result;
            int demoBends;
            try
            {
                demoBends = CheckDemo(d);
                level = All<Level>(d).First(v => Math.Abs(v.Elevation) < 1e-8).Id;
                system = All<PipingSystemType>(d).First(v => v.Name.StartsWith("ЛАГАРМА")).Id;
                Pipe sample = null!;
                Edit(d, () => sample = Make(d, 75, 316, P(0, -2000), P(6370, -2000)));
                var current = All<Family>(d).FirstOrDefault(f => f.Name == SocketFactory.Name);
                using (var missingFamily = new TransactionGroup(d, "Проверка без раструба"))
                {
                    missingFamily.Start();
                    if (current != null) Edit(d, () => d.Delete(current.Id));
                    var missing = Section.Inspect(d, sample.Id);
                    Log("Без семейства", sample.Id, "Пропуск до загрузки", missing.Problem, missing.Problem.Contains(SocketFactory.Name));
                    missingFamily.RollBack();
                }
                Edit(d, () => { if (!d.LoadFamily(socket, new Reload(), out _) && current == null) throw new InvalidOperationException("Не загружено семейство."); });
                Probe(d);
                Edit(d, () =>
                {
                    foreach (int kind in new[] { 304, 316 })
                    {
                        var name = SocketFactory.TypeName(kind);
                        var type = All<PipeType>(d).Single(t => t.Name == "ЛАГАРМА • " + name);
                        var fit = All<FamilySymbol>(d).Single(f => f.Family.Name == SocketFactory.Name && f.Name == name);
                        var rule = new RoutingPreferenceRule(fit.Id, SocketFactory.Name);
                        rule.AddCriterion(new PrimarySizeCriterion(Ft(50), Ft(110)));
                        var mgr = type.RoutingPreferenceManager;
                        if (mgr.GetNumberOfRules(RoutingPreferenceRuleGroupType.Unions) == 0)
                            mgr.AddRule(RoutingPreferenceRuleGroupType.Unions, rule, 0);
                        Log("Соединение", type.Id, name, fit.Name, mgr.GetRule(RoutingPreferenceRuleGroupType.Unions, 0).MEPPartId == fit.Id);
                    }
                });
                var input = Plan(d, sample);
                using (var group = new TransactionGroup(d, "Контроль отмены"))
                {
                    group.Start();
                    var u = CutEngine.Apply(d, new[] { input });
                    Log("Пробная нарезка", sample.Id, "2 вставки", u[0].Sockets.Count.ToString(), u[0].Sockets.Count == 2);
                    group.RollBack();
                }
                CheckUnchanged(d, input, "Отмена группы");
                bool caught = false;
                CutEngine.FailSecond = true;
                try { CutEngine.Apply(d, new[] { input }); }
                catch (Exception e) when (e.Message.Contains("отказ второго")) { caught = true; }
                finally { CutEngine.FailSecond = false; }
                Log("Ошибка второго стыка", input.Id, "Прерывание", caught.ToString(), caught);
                CheckUnchanged(d, input, "Полный откат");
                CheckConnectedRuns(d);
                var list = new List<Section> { input };
                Matrix(d, list);
                Edit(d, () => Views(d));
                d.SaveAs(Path.Combine(root, "01 До нарезки.rvt"), new SaveAsOptions { Compact = true });
                result = CutEngine.Apply(d, list);
                Review(d, result, "В модели");
                Edit(d, () =>
                {
                    Schedules.Create(d, ScheduleKind.Pipes, Schedules.Pipes);
                    Schedules.Create(d, ScheduleKind.Installation, Schedules.Install);
                    Schedules.Create(d, ScheduleKind.Elbows, Schedules.Elbows);
                });
                d.SaveAs(Path.Combine(root, "02 После нарезки.rvt"), new SaveAsOptions { Compact = true });
            }
            finally { d.Close(false); }
            var reopened = app.OpenDocumentFile(Path.Combine(root, "02 После нарезки.rvt"));
            try
            {
                Review(reopened, result, "После открытия");
                foreach (var v in All<View>(reopened).Where(x => x.Name.StartsWith("Контроль Р11 ")))
                {
                    var opt = new ImageExportOptions
                    {
                        ExportRange = ExportRange.SetOfViews,
                        FilePath = Path.Combine(root, "Узел"),
                        PixelSize = 1480,
                        FitDirection = FitDirectionType.Horizontal,
                        ZoomType = ZoomFitType.FitToPage,
                        HLRandWFViewsFileType = ImageFileType.PNG,
                        ShadowViewsFileType = ImageFileType.PNG
                    };
                    opt.SetViewsAndSheets(new List<ElementId> { v.Id });
                    reopened.ExportImage(opt);
                }
                var schedules = All<ViewSchedule>(reopened).Where(v => v.Name == Schedules.Install ||
                    v.Name == Schedules.Pipes || v.Name == Schedules.Elbows).ToArray();
                Log("Спецификации", "—", "3", schedules.Length.ToString(), schedules.Length == 3);
                foreach (var schedule in schedules)
                {
                    schedule.RefreshData();
                    var data = schedule.GetTableData().GetSectionData(SectionType.Body);
                    var lines = Enumerable.Range(data.FirstRowNumber, data.NumberOfRows)
                        .Select(i => string.Join(";", Enumerable.Range(data.FirstColumnNumber, data.NumberOfColumns)
                            .Select(j => schedule.GetCellText(SectionType.Body, i, j)))).ToList();
                    string test = schedule.Name == Schedules.Elbows ? "Р20." : "Р11.050.075 С";
                    Log(schedule.Name, schedule.Id, "Артикул " + test, lines.Count + " строк",
                        lines.Any(l => l.Contains(test)) && lines.Any(l => l.Contains("Количество")));
                    if (schedule.Name != Schedules.Install)
                    {
                        int expected = schedule.Name == Schedules.Pipes ? result.Sum(r => r.Segments.Count) : demoBends + 1;
                        int amount = lines.Where(l => l.StartsWith("Р11.") || l.StartsWith("Р20."))
                            .Sum(l => int.Parse(l.Split(';')[4]));
                        Log("Количество • " + schedule.Name, schedule.Id, expected.ToString(), amount.ToString(), expected == amount);
                    }
                    File.WriteAllLines(Path.Combine(root, schedule.Name + ".csv"), lines, new UTF8Encoding(true));
                }
            }
            finally { reopened.Close(false); }
        }
        catch (Exception ex)
        {
            File.AppendAllText(report, "Остановка;—;Завершение;" + ex.Message.Replace(";", ",").Replace("\n", " ") + ";Ошибка\r\n");
            File.WriteAllText(Path.Combine(root, "Подробности.txt"), ex.ToString());
            throw;
        }
    }

    private Pipe Make(Document d, int diameter, int steel, XYZ a, XYZ b)
    {
        var type = All<PipeType>(d).Single(t => t.Name == "ЛАГАРМА • " + SocketFactory.TypeName(steel));
        var p = Pipe.Create(d, system, type.Id, level, a, b);
        p.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM).Set(Ft(diameter));
        p.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS).Set("Контроль Р11");
        return p;
    }

    private Section Plan(Document d, Pipe p)
    {
        var s = Section.Inspect(d, p.Id);
        s.OpeningAtB ??= true;
        s.Recalculate();
        if (s.Problem.Length > 0) throw new InvalidOperationException(p.Id + " • " + s.Problem);
        return s;
    }

    private int CheckDemo(Document d)
    {
        // The earlier catalog has samples only. The new one also has six orderable elbows.
        var view = All<View3D>(d).SingleOrDefault(v => v.Name.EndsWith("Попробуйте нарезку", StringComparison.Ordinal));
        if (view == null) return 0;
        var visible = new FilteredElementCollector(d, view.Id).WhereElementIsNotElementType().ToElements();
        var pipes = new HashSet<ElementId>(visible.OfType<Pipe>().Select(p => p.Id));
        int bends = visible.OfType<FamilyInstance>().Count(f => f.Symbol.Family.Name == "ЛАГАРМА Р20 — Отвод");
        var ids = LagarmaActions.ProjectPipes(d);
        Log("Все трубы проекта", view.Id, "7 труб на стартовом виде, 6 отводов", $"{ids.Count} / {bends}",
            ids.Count == 7 && bends == 6 && pipes.SetEquals(ids));
        using var trial = new TransactionGroup(d, "Проверка примера ЛАГАРМА");
        trial.Start();
        try
        {
            var settings = new CutSettings();
            var sections = ids.Select(id => Section.Inspect(d, id)).ToList();
            foreach (var section in sections) settings.Apply(section);
            var results = CutEngine.Apply(d, sections);
            int parts = results.Sum(r => r.Segments.Count);
            int sockets = results.Sum(r => r.Sockets.Count);
            Log("Нарезка примера", view.Id, "12 отрезков, 5 раструбов", $"{parts} / {sockets}",
                parts == 12 && sockets == 5 && d.GetWarnings().Count == 0);
            var repeated = LagarmaActions.ProjectPipes(d);
            Log("Повторная обработка примера", view.Id, "Все отрезки уже учтены", repeated.Count.ToString(),
                repeated.Count == parts && repeated.All(id => Section.Inspect(d, id).Issue.Length > 0));
        }
        finally { trial.RollBack(); }
        return bends;
    }

    private void CheckConnectedRuns(Document d)
    {
        // A 90° turn is not in the order catalog. Its attached pipes still have to be cut.
        var routes = new[]
        {
            new[] { P(0, 0), P(6200, 0), P(6200, 5030), P(6200, 5030, 4565) },
            new[] { P(0, 0), P(6120, 0), P(10500, 4380), P(10500, 9820), P(14500, 13820) }
        };
        foreach (var route in routes)
        {
            using var trial = new TransactionGroup(d, "Проверка собранной трассы");
            trial.Start();
            try
            {
                var pipes = new List<Pipe>();
                var elbows = new List<FamilyInstance>();
                Edit(d, () =>
                {
                    var path = route.Select(p => p + P(0, -19500, 1025)).ToArray();
                    for (int i = 1; i < path.Length; ++i)
                        pipes.Add(Make(d, 110, 316, path[i - 1], path[i]));
                    d.Regenerate();
                    for (int i = 1; i < pipes.Count; ++i)
                    {
                        Connector Near(Pipe pipe) => CutEngine.Ends(pipe).OrderBy(c => c.Origin.DistanceTo(path[i])).First();
                        elbows.Add(d.Create.NewElbowFitting(Near(pipes[i - 1]), Near(pipes[i])));
                        d.Regenerate();
                    }
                });
                var ids = TrueBIM.App.Commands.LagarmaActions.ProjectPipes(d);
                var input = pipes.Select(p => Plan(d, p)).ToArray();
                var transforms = elbows.ToDictionary(f => f.Id, f => f.GetTransform());
                Log("Выбор трассы", pipes.Count, "Все трубы", ids.Count.ToString(), pipes.All(p => ids.Contains(p.Id)));
                var rows = CutEngine.Apply(d, input);
                bool intact = elbows.All(f => transforms[f.Id].AlmostEqual(f.GetTransform()) &&
                    f.MEPModel.ConnectorManager.Connectors.Cast<Connector>().Count(c => c.IsConnected) == 2);
                Log("Стояк и повороты", pipes.Count, "Все участки, неподвижные отводы", rows.Count.ToString(),
                    rows.Count == pipes.Count && intact && rows.All(row => row.Sockets.Count > 0));
                if (route.Length == 4)
                    Log("Угол 90°", elbows.Count, "Нет артикула, сохранено предупреждение", input[0].Advisory,
                        input.All(s => s.Advisory.Contains("вне каталога")) &&
                        elbows.All(f => f.LookupParameter("Каталожное исполнение").AsInteger() == 0));
            }
            finally { trial.RollBack(); }
        }
    }

    private void Probe(Document d)
    {
        using var trial = new TransactionGroup(d, "Один стык");
        trial.Start();
        var a = P(0, -3400);
        Pipe p = null!;
        Edit(d, () => p = Make(d, 75, 316, a, a + XYZ.BasisX * Ft(6000)));
        var s = Plan(d, p);
        var mgr = p.PipeType.RoutingPreferenceManager;
        int unions = mgr.GetNumberOfRules(RoutingPreferenceRuleGroupType.Unions);
        int mechanical = mgr.GetNumberOfRules(RoutingPreferenceRuleGroupType.MechanicalJoints);
        Log("Правила исходного типа", p.GetTypeId(), "Unions / MechanicalJoints", unions + " / " + mechanical);
        using (var sub = new TransactionGroup(d, "Тест NewUnionFitting"))
        {
            sub.Start();
            try
            {
                Edit(d, () =>
                {
                    var rule = new RoutingPreferenceRule(s.SocketId!, "Тест Р11");
                    rule.AddCriterion(new PrimarySizeCriterion(Ft(50), Ft(110)));
                    mgr.AddRule(RoutingPreferenceRuleGroupType.Unions, rule, 0);
                    var center = a + XYZ.BasisX * Ft(3000);
                    var id = PlumbingUtils.BreakCurve(d, p.Id, center);
                    d.Regenerate();
                    Connector Near(ElementId key) => CutEngine.Ends((Pipe)d.GetElement(key)).OrderBy(c => c.Origin.DistanceTo(center)).First();
                    var f = d.Create.NewUnionFitting(Near(p.Id), Near(id));
                    d.Regenerate();
                    Log("Штатная проба", f.Id, "Контроль авторазмещения, затем откат", f.Symbol.Family.Name +
                        " • смещение основания " + Section.Position(f.GetTransform().Origin - center));
                });
            }
            catch (Exception e) { Log("Штатная проба", s.Id, "Откат при отказе API", "Отказ • " + e.Message); }
            finally { sub.RollBack(); }
        }
        var result = CutEngine.Apply(d, new[] { s }).Single();
        var f = (FamilyInstance)d.GetElement(result.Sockets.Single());
        var solids = Solids(f.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine })).ToArray();
        var coords = solids.SelectMany(z => z.Edges.Cast<Edge>()).SelectMany(e => e.Tessellate())
            .Select(v => (v - f.GetTransform().Origin) * 304.8).ToArray();
        var max = coords.Max(x => x.CrossProduct(XYZ.BasisX).GetLength()) * 2;
        double gap = coords.Where(x => x.X >= -.00001).Min(x => x.CrossProduct(XYZ.BasisX).GetLength()) - 37.5;
        Log("Один узел Ø75", f.Id, "Два тела, D1 87, зазор положительный",
            $"Тел {solids.Length}, D1 {max:F4}, зазор {gap:F4}, порты в плоскости стыка",
            solids.Length == 2 && Math.Abs(max - 87) < .001 && gap > 0);
        trial.RollBack();
    }

    private static IEnumerable<Solid> Solids(GeometryElement geometry)
    {
        foreach (GeometryObject obj in geometry)
        {
            if (obj is Solid s && s.Volume > 1e-10) yield return s;
            if (obj is GeometryInstance i) foreach (var child in Solids(i.GetInstanceGeometry())) yield return child;
        }
    }

    private void CheckUnchanged(Document d, Section s, string stage)
    {
        var p = (Pipe)d.GetElement(s.Id);
        Log(stage, s.Id, "Исходная ось, нет раструбов и записи", Register.Stamp(p),
            Register.Stamp(p) == s.Original && p.get_Parameter(Register.Ids[Register.Created])?.AsInteger() != 1 &&
            string.IsNullOrEmpty(p.get_Parameter(Register.Ids[Register.Audit])?.AsString()) &&
            !All<FamilyInstance>(d).Any(x => x.Symbol.Family.Name == SocketFactory.Name));
    }

    private void Matrix(Document d, List<Section> list)
    {
        var samples = new List<Pipe>();
        var extras = new List<Pipe>();
        var ends = new List<Pipe>();
        Pipe pinned = null!, unsupported = null!;
        Edit(d, () =>
        {
            int k = 0;
            foreach (int dia in new[] { 50, 75, 110 })
                foreach (int steel in new[] { 304, 316 })
                    foreach (var delta in new[] { P(6370, 0, 0), P(6370, 0, 127.4), P(0, 0, 6370) })
                    {
                        XYZ a = P(0, -5000 - 800 * k++);
                        samples.Add(Make(d, dia, steel, a, a + delta));
                    }
            foreach (int n in new[] { 6370, 6370, 6500, 3000, 3001, 6350 })
            {
                XYZ a = P(0, -5000 - 800 * k++);
                extras.Add(Make(d, 75, 316, a, a + XYZ.BasisX * Ft(n)));
            }
            var o = P(14500, -8000);
            ends.Add(Make(d, 75, 316, o - XYZ.BasisX * Ft(6476), o));
            ends.Add(Make(d, 75, 316, o, o + (XYZ.BasisX + XYZ.BasisY).Normalize() * Ft(6434)));
            d.Regenerate();
            Connector Near(Pipe part) => CutEngine.Ends(part).OrderBy(c => c.Origin.DistanceTo(o)).First();
            var bend = d.Create.NewElbowFitting(Near(ends[0]), Near(ends[1]));
            Log("Два участка", bend.Id, "Р20", bend.Symbol.Family.Name, bend.Symbol.Family.Name.Contains("Р20"));
        });
        using (var skip = new TransactionGroup(d, "Недопустимые условия"))
        {
            skip.Start();
            Edit(d, () =>
            {
                pinned = Make(d, 75, 316, P(-8000, 0), P(-1000, 0)); pinned.Pinned = true;
                unsupported = Make(d, 75, 316, P(-8000, 1000), P(-1000, 1000));
                d.Regenerate();
                unsupported.PipeSegment.AddSize(new MEPSize(Ft(100), Ft(98), Ft(100), true, true));
                d.Regenerate();
                unsupported.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM).Set(Ft(100));
            });
            foreach (var p in new[] { pinned, unsupported })
            {
                var error = Section.Inspect(d, p.Id).Problem;
                Log("Защитный пропуск", p.Id, "Причина", error, p.Id == pinned.Id ? error.Contains("закреплена") : error.Contains("Диаметр отсутствует") && Math.Abs(p.Diameter * 304.8 - 100) < .001);
            }
            skip.RollBack();
        }
        foreach (var p in samples.Concat(ends)) list.Add(Plan(d, p));
        for (int i = 0; i < extras.Count; i++)
        {
            var s = Plan(d, extras[i]);
            if (i == 0) s.Mode = Mode.Waste;
            if (i == 1) s.Reverse = true;
            if (i == 2) s.Mode = Mode.Whole;
            s.Recalculate();
            list.Add(s);
        }
    }

    private void Review(Document d, List<CutEngine.ResultRow> result, string stage)
    {
        foreach (var row in result)
        {
            CutEngine.Verify(d, row);
            string ids = string.Join(",", row.Segments) + " / " + string.Join(",", row.Sockets);
            var p = row.Source.Layout!;
            string expected = string.Join(" + ", p.Parts.Select(x => x.Mount.ToString("0.######")));
            var pipes = row.Segments.Select(id => (Pipe)d.GetElement(id)).ToArray();
            string actual = string.Join(" + ", pipes.Select(x => (x.get_Parameter(Register.Ids[Register.Length]).AsDouble() * 304.8).ToString("0.######")));
            Log(stage + " • Ø" + row.Source.Diameter + " / " + row.Source.Steel, ids, expected, actual, expected == actual);
            foreach (var piece in pipes)
            {
                var again = Section.Inspect(d, piece.Id);
                Log("Повторный запуск", piece.Id, "Без изменений", again.Problem, again.Problem.StartsWith("Уже нарезано"));
            }
        }
        var main = result[0];
        var kg = main.Segments.Sum(id => d.GetElement(id).get_Parameter(Register.Ids[Register.Weight]).AsDouble());
        Log("Закупка", main.Source.Id, "12,40 кг", kg.ToString("F2"), Math.Abs(kg - 12.40) < 1e-6);
        var reverse = result.Single(x => x.Source.Reverse);
        var positions = reverse.Sockets.Select(id => ((FamilyInstance)d.GetElement(id)).GetTransform().Origin)
            .Select(pt => pt.DistanceTo(reverse.Source.A) * 304.8).OrderBy(x => x).ToArray();
        Log("Обратный отсчёт", reverse.Source.Id, "370 и 3370 мм", string.Join(", ", positions),
            positions.Length == 2 && Math.Abs(positions[0] - 370) < .001 && Math.Abs(positions[1] - 3370) < .001);
    }

    private static void Views(Document d)
    {
        var plan = All<ViewPlan>(d).First(v => v.Name.StartsWith("01 ") && v.ViewType == ViewType.FloorPlan);
        var duplicate = (ViewPlan)d.GetElement(plan.Duplicate(ViewDuplicateOption.Duplicate));
        duplicate.Name = "Контроль Р11 план";
        duplicate.CropBox = new BoundingBoxXYZ { Min = P(-300, -2520, 0), Max = P(6700, -1480, 1000) };
        duplicate.CropBoxActive = true;
        duplicate.CropBoxVisible = false;
        duplicate.Scale = 10;
        StartingViewSettings.GetStartingViewSettings(d).ViewId = duplicate.Id;
        var type = All<ViewFamilyType>(d).First(v => v.ViewFamily == ViewFamily.ThreeDimensional);
        var v = View3D.CreateIsometric(d, type.Id);
        v.Name = "Контроль Р11 разрез";
        v.Scale = 1; v.DetailLevel = ViewDetailLevel.Fine; v.DisplayStyle = DisplayStyle.ShadingWithEdges;
        v.SetSectionBox(new BoundingBoxXYZ { Min = P(2900, -2080, 195), Max = P(3140, -1920, 275) });
        v.IsSectionBoxActive = true; v.AreAnnotationCategoriesHidden = true;
        var axis = new XYZ(-.4, .6, -1.7).Normalize();
        var up = (XYZ.BasisZ - axis * axis.Z).Normalize();
        v.SetOrientation(new ViewOrientation3D(P(3000, -2000) - axis * 4, up, axis));
        v.SaveOrientation();
    }
}
