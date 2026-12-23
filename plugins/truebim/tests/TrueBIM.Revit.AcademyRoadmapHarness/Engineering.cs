using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using W = System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Structure;
using System.Xml.Linq;





public class AcademyEngineeringUI : IExternalApplication
{
    static readonly string[] ids = { "SketchSplit", "FloorFinishing", "CeilingFinishing", "WallFinishing", "CurtainWallElevations", "EngineeringParameters", "SystemDesignation", "ElectricalSchematic", "DatumExtents", "CreateWorksets", "JoinCut", "FinishSchedule" };
    string root, current = ""; UIDocument ud; Document doc; Level level; ElementId room, curtain, grid, split, detail, source, pipe, jwall, jfloor; ViewPlan plan; List<ElementId> walls = new List<ElementId>(); Dictionary<string, string> failed = new Dictionary<string, string>(); int n, step, phase; bool observed, submitted; DateTime started, after; DispatcherTimer timer; int baseline, beforeBindings; string lastError = "";
    static readonly Guid group = new Guid("7ee7e2c2-c477-474f-8bb8-4025078a56c6"), watts = new Guid("0ca95a87-4287-4c2a-a10b-338d36a8b050"), loadName = new Guid("b571b2f9-d6a2-4500-8614-95a9ce6a7dde"), va = new Guid("066b671f-c486-4b4c-bf06-de01b57333c5");
    string startSignal;
    HashSet<long> previousElementIds = new HashSet<long>();
    readonly Dictionary<string, Autodesk.Windows.RibbonButton> commands = new Dictionary<string, Autodesk.Windows.RibbonButton>();
    readonly HashSet<Window> driving = new HashSet<Window>();

    public Result OnStartup(UIControlledApplication host)
    {
        if (!RoadmapQaRun.IsTargetProcess())
            return Result.Succeeded;
        root = RoadmapQaRun.Engineering;
        startSignal = Path.Combine(RoadmapQaRun.Controller, "engineering.start");
        prepareEvent = ExternalEvent.Create(new PrepareFixtureEvent(this));
        host.Idling += Idle;
        host.DialogBoxShowing += Dialog;
        timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
        timer.Tick += OnTimer;
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication host)
    {
        host.Idling -= Idle;
        host.DialogBoxShowing -= Dialog;
        timer.Stop();
        timer.Tick -= OnTimer;
        prepareEvent.Dispose();
        return Result.Succeeded;
    }

    void OnTimer(object sender, EventArgs e) => Windows();
    void Log(string message) => File.AppendAllText(Path.Combine(root, "report.txt"), DateTime.Now.ToString("HH:mm:ss") + " " + message + Environment.NewLine);

    static Autodesk.Windows.RibbonSplitButton ExternalTools(out Autodesk.Windows.RibbonTab tab)
    {
        var menus = from ribbonTab in Autodesk.Windows.ComponentManager.Ribbon.Tabs
                    from panel in ribbonTab.Panels
                    from menu in panel.Source.Items.OfType<Autodesk.Windows.RibbonSplitButton>()
                    where menu.Id == "EXTERNAL_TOOLS_BTN"
                    select new
                    {
                        Tab = ribbonTab,
                        Menu = menu
                    };
        var match = menus.Single();
        tab = match.Tab;
        return match.Menu;
    }

    static bool OriginalCommandWasRegistered(UIApplication app, string className, string assemblyFile)
    {
        using (var stream = new FileStream(app.Application.RecordingJournalFilename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream, System.Text.Encoding.Default, true))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
                if (line.Contains("API_SUCCESS { Added Pushbutton ") && line.Contains(", Class " + className + ",") &&
                    line.IndexOf(assemblyFile + ", Assembly Version ", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
        }
        return false;
    }


    void RegisterProduct(UIApplication app, string id)
    {
        string addins = RoadmapQaRun.Addins;
        string manifest = RoadmapQaRun.Manifest(id);
        var entry = XDocument.Load(manifest).Root.Elements("AddIn").Single(x => (string)x.Attribute("Type") == "Command");
        var label = entry.Element("Text").Value;
        var assembly = Path.GetFullPath(Path.Combine(addins, entry.Element("Assembly").Value));
        var existing = ExternalTools(out _).Items.OfType<Autodesk.Windows.RibbonButton>().Where(b => b.Text == label).ToArray();
        Log("REGISTER " + id + " manifest=" + manifest + " assembly=" + assembly + " label=" + label);
        if (existing.Length != 0)
        {
            if (existing.Length != 1 || !OriginalCommandWasRegistered(app, entry.Element("FullClassName").Value, Path.GetFileName(assembly)))
                throw new InvalidOperationException("Cannot identify a unique already registered product menu item for " + label + ".");
            commands.Add(id, existing[0]);
            Log("EXISTING " + id + " verified in the session journal");
            return;
        }

        // LoadAddIn is synchronous. Any Revit prompts are left open for the operator.
        app.LoadAddIn(manifest);
        var added = ExternalTools(out _).Items.OfType<Autodesk.Windows.RibbonButton>().Where(b => b.Text == label && !existing.Contains(b)).ToArray();
        if (added.Length != 1)
            throw new InvalidOperationException("Expected one newly registered External Tools item for " + label + ", observed " + added.Length + ".");
        commands.Add(id, added[0]);
    }

    void RunProduct(string id)
    {
        var menu = ExternalTools(out var tab);
        var registered = commands[id];
        tab.IsActive = true;
        var button = menu.Items.Contains(registered) ? registered : menu.Items.OfType<Autodesk.Windows.RibbonButton>().Single(b => b.Text == registered.Text);
        if (button.CommandHandler == null || !button.CommandHandler.CanExecute(button))
            throw new InvalidOperationException("External Tools command unavailable " + id);
        Log("EXECUTE " + id + " External Tools / " + button.Text);
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() =>
        {
            if (step != 2 || current != id || !IsPrepared(ud.Application.ActiveUIDocument?.Document))
                return;
            try
            {
                button.CommandHandler.Execute(button);
            }
            catch (Exception error) { lastError = error.Message; submitted = true; Log("DISPATCH_ERROR " + id + " " + error); }
        }));
    }

    void Dialog(object sender, DialogBoxShowingEventArgs args)
    {
        if (step != 2 || !(args is TaskDialogShowingEventArgs dialog))
            return;
        string text = dialog.Message ?? "";
        string id = dialog.DialogId ?? "";
        TaskDialogResult? choice = null;
        switch (current)
        {
            case "SketchSplit":
                if (text.Contains("Где искать элементы с раздельными участками?"))
                    choice = TaskDialogResult.CommandLink2;
                else if (text.Contains("После разбиения участков:") || text.Contains("Отверстия сохраняются в своём участке."))
                    choice = TaskDialogResult.CommandLink1;
                else if (text.Contains("Разделено элементов:") || text.Contains("Оформление и геометрия проверены."))
                {
                    choice = TaskDialogResult.Close;
                    submitted = true;
                }
                break;
            case "SystemDesignation":
                if (id == "TaskDialog_TrueBIM_SystemDesignation_Source")
                    choice = TaskDialogResult.CommandLink2;
                else if (id == "TaskDialog_TrueBIM_SystemDesignation_Scope")
                    choice = TaskDialogResult.CommandLink1;
                else if (id == "TaskDialog_TrueBIM_SystemDesignation_UnavailableParameters")
                    choice = TaskDialogResult.CommandLink2;
                else if (id == "TaskDialog_TrueBIM_SystemDesignation_Report")
                {
                    choice = TaskDialogResult.Close;
                    submitted = true;
                }
                break;
            case "EngineeringParameters":
                if (id == "TaskDialog_TrueBIM_EngineeringParameters_Report")
                    choice = TaskDialogResult.Close;
                break;
            case "CurtainWallElevations":
                if (text.Contains("После изменения модели обновите оформление.") || text.Contains("Время обработки:") && text.Contains("замечания:"))
                    choice = TaskDialogResult.Close;
                break;
            case "DatumExtents":
                if (text.Contains("Изменено datum-элементов:"))
                    choice = TaskDialogResult.Close;
                break;
            case "CreateWorksets":
                if (doc != null && IsPrepared(doc) && !doc.IsWorkshared && text.Contains("Для создания рабочих наборов Revit должен включить Worksharing."))
                    choice = TaskDialogResult.Yes;
                else if (text.Contains("Создание рабочих наборов завершено."))
                    choice = TaskDialogResult.Close;
                break;
        }
        if (!choice.HasValue)
            return;
        observed = true;
        Log("PRODUCT_DIALOG " + current + " " + id + " -> " + choice.Value);
        dialog.OverrideResult((int)choice.Value);
    }

    void Tx(string title, Action act)
    {
        using (var tx = new Transaction(doc, title))
        {
            tx.Start();
            act();
            doc.Regenerate();
            if (tx.Commit() != TransactionStatus.Committed)
                throw new Exception("rollback " + title);
        }
    }
    IEnumerable<T> Elements<T>() where T : Element => new FilteredElementCollector(doc).OfClass(typeof(T)).Cast<T>();
    static CurveLoop Rect(double x, double y, double dx, double dy)
    {
        var c = new[] { new XYZ(x, y, 0), new XYZ(x + dx, y, 0), new XYZ(x + dx, y + dy, 0), new XYZ(x, y + dy, 0) };
        var l = new CurveLoop();
        for (int i = 0; i < 4; i++)
            l.Append(Line.CreateBound(c[i], c[(i + 1) % 4]));
        return l;
    }
    void TryFixture(string keys, Action a)
    {
        try
        {
            a();
            Log("FIXTURE " + keys);
        }
        catch (Exception ex) { foreach (var k in keys.Split(',')) failed[k] = ex.Message; Log("FIXTURE_ERROR " + keys + " " + ex); }
    }
    void Bind(string name, ForgeTypeId type, Guid? g, params BuiltInCategory[] cats)
    {
        var a = doc.Application;
        var f = a.OpenSharedParameterFile();
        var ds = f.Groups.Create("QA" + Guid.NewGuid().ToString("N"));
        var o = new ExternalDefinitionCreationOptions(name, type);
        if (g.HasValue)
            o.GUID = g.Value;
        var d = ds.Definitions.Create(o);
        var cs = a.Create.NewCategorySet();
        foreach (var cat in cats)
            cs.Insert(Category.GetCategory(doc, cat));
        if (!doc.ParameterBindings.Insert(d, a.Create.NewInstanceBinding(cs), GroupTypeId.Data))
            throw new Exception("bind " + name);
    }
    FamilySymbol Family(string name, string template)
    {
        var fd = doc.Application.NewFamilyDocument(RoadmapQaRun.Template(template));
        try
        {
            using (var t = new Transaction(fd, "QA family type"))
            {
                t.Start();
                if (fd.FamilyManager.CurrentType == null)
                    fd.FamilyManager.NewType("QA");
                t.Commit();
            }
            var f = fd.LoadFamily(doc);
            var symbol = (FamilySymbol)doc.GetElement(f.GetFamilySymbolIds().First());
            return symbol;
        }
        finally { fd.Close(false); }
    }
    sealed class PrepareFixtureEvent : IExternalEventHandler
    {
        readonly AcademyEngineeringUI suite;
        public PrepareFixtureEvent(AcademyEngineeringUI suite)
        {
            this.suite = suite;
        }
        public string GetName() => "Prepare and activate the engineering QA project";
        public void Execute(UIApplication app) => suite.PrepareAndActivate(app);
    }

    ExternalEvent prepareEvent;
    string preparedPath;
    ElementId fixturePlanId;
    DateTime lastStartRequest;
    Document openBackgroundProject;

    void QueuePreparation()
    {
        if (!File.Exists(startSignal))
            return;
        var marker = File.GetLastWriteTimeUtc(startSignal);
        if (marker == lastStartRequest || !RoadmapQaRun.TryStart("engineering"))
            return;
        lastStartRequest = marker;
        step = 10;
        Log("REQUEST engineering from " + startSignal);
        try
        {
            var result = prepareEvent.Raise();
            if (result != ExternalEventRequest.Accepted && result != ExternalEventRequest.Pending)
                throw new InvalidOperationException("Revit returned " + result);
        }
        catch (Exception error) { PreparationFailed(error); }
    }

    void PreparationFailed(Exception error)
    {
        step = 0;
        RoadmapQaRun.Finish("engineering");
        Log("PREPARE_ERROR " + error + " | Update engineering.start to retry. Prepared RVT: " + (preparedPath ?? "(none)"));
    }

    void PrepareAndActivate(UIApplication app)
    {
        if (step != 10)
            return;
        try
        {
            if (app.IsViewerModeActive)
                throw new InvalidOperationException("A writable Revit session is required to save the QA project.");
            if (app.ActiveUIDocument?.Document.IsModifiable == true)
                throw new InvalidOperationException("Finish the current transaction or edit operation before switching documents.");
            if (openBackgroundProject != null && openBackgroundProject.IsValidObject)
            {
                if (openBackgroundProject.Equals(app.ActiveUIDocument?.Document) || !openBackgroundProject.Close(false))
                    throw new InvalidOperationException("The previous QA background document could not be closed.");
                openBackgroundProject = null;
            }
            if (preparedPath == null)
                CreatePreparedProject(app);
            var active = app.ActiveUIDocument;
            ud = active != null && IsPrepared(active.Document)
                ? active
                : app.OpenAndActivateDocument(preparedPath);
            doc = ud.Document;
            if (!IsPrepared(doc) || doc.IsReadOnly || doc.IsFamilyDocument)
                throw new InvalidOperationException("The writable QA project did not become active.");
            plan = doc.GetElement(fixturePlanId) as ViewPlan ?? throw new InvalidOperationException("The saved fixture plan does not exist.");
            level = plan.GenLevel;
            if (ud.ActiveView.Id != plan.Id)
                ud.RequestViewChange(plan);
            Log("ACTIVE " + preparedPath + " plan=" + plan.Id + " workshared=" + doc.IsWorkshared + " canEnable=" + doc.CanEnableWorksharing());
            step = 11;
        }
        catch (Exception error) { PreparationFailed(error); }
    }

    bool IsPrepared(Document model) => model != null && model.IsValidObject && preparedPath != null &&
        String.Equals(model.PathName, preparedPath, StringComparison.OrdinalIgnoreCase);

    void CreatePreparedProject(UIApplication app)
    {
        string template = RoadmapQaRun.Template("Default_M_ENU.rte");
        string destination = Path.Combine(root, "Engineering-" + Guid.NewGuid().ToString("N") + ".rvt");
        var background = app.Application.NewProjectDocument(template);
        openBackgroundProject = background;
        try
        {
            doc = background;
            failed.Clear();
            walls.Clear();
            BuildFixture();
            fixturePlanId = new ElementId(plan.Id.Value);
            if (background.IsModifiable || background.IsReadOnly || background.IsWorkshared)
                throw new InvalidOperationException("The QA seed must be a writable, non-workshared project with all transactions closed.");
            using (var options = new SaveAsOptions { OverwriteExistingFile = false, MaximumBackups = 1 })
                background.SaveAs(destination, options);
            preparedPath = destination;
            Log("PREPARED " + preparedPath + " floor=" + split + " room=" + room + " grid=" + grid + " pipe=" + pipe + " scheme=" + detail);
        }
        finally
        {
            if (background.IsValidObject && !background.Equals(app.ActiveUIDocument?.Document))
            {
                if (!background.Close(false))
                    throw new InvalidOperationException("Revit kept the QA background project open.");
                openBackgroundProject = null;
            }
        }
    }

    void BuildFixture()
    {
        plan = Elements<ViewPlan>().First(v => v.GenLevel != null && !v.IsTemplate && v.ViewType == ViewType.FloorPlan);
        level = plan.GenLevel;
        Log("FIXTURE level=" + level.Elevation + " workshared=" + doc.IsWorkshared);
        var wt = Elements<WallType>().First(t => t.Kind == WallKind.Basic);
        var ft = Elements<FloorType>().First(t => !t.IsFoundationSlab);
        TryFixture("FloorFinishing,CeilingFinishing,WallFinishing", () => Tx("QA enclosed room", () => { foreach (Curve c in Rect(0, 0, 20, 16)) walls.Add(Wall.Create(doc, c, wt.Id, level.Id, 12, 0, false, false).Id); doc.Regenerate(); var r = doc.Create.NewRoom(level, new UV(8, 8)); r.Name = "QA Academy Room"; room = r.Id; doc.Regenerate(); if (r.Area < 10) throw new Exception("unbounded QA room"); }));
        TryFixture("SketchSplit", () => Tx("QA two islands", () => { split = Floor.Create(doc, new[] { Rect(30, 0, 8, 7), Rect(45, 0, 8, 7) }, ft.Id, level.Id).Id; }));
        TryFixture("CurtainWallElevations", () => Tx("QA curtain", () => { var t = Elements<WallType>().First(v => v.Kind == WallKind.Curtain); curtain = Wall.Create(doc, Line.CreateBound(new XYZ(60, 0, 0), new XYZ(75, 0, 0)), t.Id, level.Id, 12, 0, false, false).Id; }));
        TryFixture("DatumExtents", () => Tx("QA Grid", () => { grid = Grid.Create(doc, Line.CreateBound(new XYZ(-2, -6, 0), new XYZ(3, 42, 0))).Id; }));
        TryFixture("JoinCut", () => Tx("QA overlap", () => { jwall = Wall.Create(doc, Line.CreateBound(new XYZ(91, 1, 0), new XYZ(104, 1, 0)), wt.Id, level.Id, 12, -2, false, false).Id; jfloor = Floor.Create(doc, new[] { Rect(90, 0, 15, 12) }, ft.Id, level.Id).Id; }));
        var old = doc.Application.SharedParametersFilename;
        string shared = Path.Combine(root, "Shared-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(shared, "");
        doc.Application.SharedParametersFilename = shared;
        try
        {
            TryFixture("EngineeringParameters,SystemDesignation", () => Tx("QA pipe with output fields", () =>
            {
                Bind("• Габарит • Линейная длина", SpecTypeId.Number, null, BuiltInCategory.OST_PipeCurves);
                Bind("• Обозначение системы", SpecTypeId.String.Text, null, BuiltInCategory.OST_PipeCurves);
                var systems = Elements<PipingSystemType>().ToList();
                var pt = Elements<PipeType>().First();
                var ps = systems.FirstOrDefault(x => x.SystemClassification == MEPSystemClassification.DomesticColdWater) ?? systems.First();
                var p = Pipe.Create(doc, ps.Id, pt.Id, level.Id, new XYZ(31, 20, 3), new XYZ(41, 20, 3));
                pipe = p.Id;
                doc.Regenerate();
                p.LookupParameter("• Обозначение системы").Set("OLD QA");
                Log("PIPE " + p.Id + " source=" + p.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString());
            }));
            TryFixture("ElectricalSchematic", () =>
            {
                var model = Family("QA load", "Metric Generic Model.rft");
                var item = Family("QA diagram", "Metric Detail Item.rft");
                Tx("QA consumers", () =>
                {
                    Bind("QA circuit group", SpecTypeId.String.Text, group, BuiltInCategory.OST_GenericModel, BuiltInCategory.OST_DetailComponents);
                    Bind("QA watts", SpecTypeId.ElectricalPower, watts, BuiltInCategory.OST_GenericModel);
                    Bind("QA source", SpecTypeId.String.Text, loadName, BuiltInCategory.OST_GenericModel);
                    Bind("QA apparent", SpecTypeId.ApparentPower, va, BuiltInCategory.OST_DetailComponents);
                    Bind("• Потребитель", SpecTypeId.String.Text, null, BuiltInCategory.OST_DetailComponents);
                    if (!model.IsActive)
                        model.Activate();
                    if (!item.IsActive)
                        item.Activate();
                    doc.Regenerate();
                    var m = doc.Create.NewFamilyInstance(new XYZ(40, 40, 0), model, level, StructuralType.NonStructural);
                    var d = doc.Create.NewFamilyInstance(new XYZ(41, 40, 0), item, plan);
                    doc.Regenerate();
                    source = m.Id;
                    detail = d.Id;
                    m.get_Parameter(group).Set("QA-E-1");
                    d.get_Parameter(group).Set("QA-E-1");
                    m.get_Parameter(watts).Set(UnitUtils.ConvertToInternalUnits(125, UnitTypeId.Watts));
                    m.get_Parameter(loadName).Set("QA Lamp");
                });
            });
        }
        finally { doc.Application.SharedParametersFilename = old; }

    }
    int Count()
    {
        switch (current)
        {
            case "FloorFinishing":
            case "SketchSplit":
                return Elements<Floor>().Count();
            case "CeilingFinishing":
                return Elements<Ceiling>().Count();
            case "WallFinishing":
                return Elements<Wall>().Count();
            case "CurtainWallElevations":
                return Elements<ViewSection>().Count();
            case "FinishSchedule":
                return Elements<ViewSchedule>().Count();
            default:
                return 0;
        }
    }
    void Idle(object sender, IdlingEventArgs e)
    {
        if (step == 99)
            return;
        var a = (UIApplication)sender;
        try
        {
            if (step == 0)
            {
                QueuePreparation();
                return;
            }
            if (step == 11)
            {
                timer.Start();
                step = 1;
                return;
            }
            if (step == 1)
            {
                if (n == ids.Length)
                {
                    timer.Stop();
                    RoadmapQaRun.Finish("engineering");
                    Log("DONE");
                    step = 99;
                    return;
                }
                if (!IsPrepared(a.ActiveUIDocument?.Document))
                    return;
                if (ud.ActiveView.Id != plan.Id)
                {
                    ud.RequestViewChange(plan);
                    return;
                }
                current = ids[n++];
                if (current == "CreateWorksets" && (doc.IsWorkshared || doc.IsModifiable || !doc.CanEnableWorksharing()))
                    failed[current] = "The fixture must allow enabling worksharing from its saved non-workshared state.";
                if (failed.TryGetValue(current, out var why))
                {
                    Log("LIMIT " + current + " fixture " + why);
                    current = "";
                    return;
                }
                var sels = new Dictionary<string, ElementId[]> { { "SketchSplit", new[] { split } }, { "FloorFinishing", new[] { room } }, { "CeilingFinishing", new[] { room } }, { "WallFinishing", new[] { room } }, { "CurtainWallElevations", new[] { curtain } }, { "EngineeringParameters", new[] { pipe } }, { "SystemDesignation", new[] { pipe } }, { "ElectricalSchematic", new[] { detail } }, { "JoinCut", new[] { jwall, jfloor } } };
                ud.Selection.SetElementIds(sels.TryGetValue(current, out var selection) ? selection : Array.Empty<ElementId>());
                baseline = Count();
                beforeBindings = Elements<SharedParameterElement>().Count();
                RegisterProduct(a, current);
                previousElementIds = new HashSet<long>(ResultElements().Select(element => element.Id.Value));
                phase = 0;
                observed = false;
                submitted = false;
                lastError = "";
                started = DateTime.UtcNow;
                after = started;
                step = 2;
                RunProduct(current);
                return;
            }
            if (step == 2)
            {
                if ((DateTime.UtcNow - after).TotalSeconds < 1.6)
                {
                    e.SetRaiseWithoutDelay();
                    return;
                }
                if ((DateTime.UtcNow - started).TotalSeconds < 13 && !submitted && current != "SystemDesignation")
                {
                    e.SetRaiseWithoutDelay();
                    return;
                }
                if (Window() != null && !submitted && (DateTime.UtcNow - started).TotalSeconds < 24)
                {
                    e.SetRaiseWithoutDelay();
                    return;
                }
                var w = Window();
                if (w != null)
                {
                    Log("STATUS " + current + " " + Status(w));
                    w.Close();
                }
                Verify();
                step = 1;
                current = "";
            }
        }
        catch (Exception ex) { if (step == 10) { Log("FATAL " + ex); step = 99; } else { Log("ERROR " + current + " " + ex); current = ""; step = 1; } }
    }
    IEnumerable<Element> ResultElements()
    {
        switch (current)
        {
            case "SketchSplit":
            case "FloorFinishing":
                return Elements<Floor>();
            case "CeilingFinishing":
                return Elements<Ceiling>();
            case "WallFinishing":
                return Elements<Wall>();
            case "CurtainWallElevations":
                return Elements<ViewSection>();
            case "FinishSchedule":
                return Elements<ViewSchedule>();
            default:
                return Enumerable.Empty<Element>();
        }
    }
    void Verify()
    {
        bool ok = false;
        string info = "";
        int diff = Count() - baseline;
        switch (current)
        {
            case "SketchSplit":
                var picks = ud.Selection.GetElementIds();
                ok = diff == 1 && picks.Count == 2 && picks.All(i => doc.GetElement(i) is Floor);
                info = "floor delta=" + diff + " selected parts=" + picks.Count;
                break;
            case "FloorFinishing":
            case "CeilingFinishing":
            case "WallFinishing":
            case "CurtainWallElevations":
                ok = diff > 0;
                info = "element delta=" + diff;
                break;
            case "EngineeringParameters":
                double len = doc.GetElement(pipe).LookupParameter("• Габарит • Линейная длина").AsDouble();
                ok = Math.Abs(len - 3.35) < .03;
                info = "10ft pipe, reserve 1.1, output metres=" + len;
                break;
            case "SystemDesignation":
                var p = doc.GetElement(pipe);
                string got = p.LookupParameter("• Обозначение системы").AsString() ?? "", expected = p.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString() ?? "";
                ok = !string.IsNullOrWhiteSpace(expected) && got == expected;
                info = "before=OLD QA; expected=" + expected + " actual=" + got;
                break;
            case "ElectricalSchematic":
                var d = doc.GetElement(detail);
                double power = UnitUtils.ConvertFromInternalUnits(d.get_Parameter(va).AsDouble(), UnitTypeId.VoltAmperes);
                var name = d.LookupParameter("• Потребитель").AsString();
                ok = Math.Abs(power - 125) < .001 && name == "QA Lamp";
                info = "VA=" + power + " name=" + name;
                break;
            case "DatumExtents":
                var g = (Grid)doc.GetElement(grid);
                var a = g.GetDatumExtentTypeInView(DatumEnds.End0, plan);
                var b = g.GetDatumExtentTypeInView(DatumEnds.End1, plan);
                ok = a == DatumExtentType.ViewSpecific && b == a;
                info = "grid ends=" + a + "," + b;
                break;
            case "CreateWorksets":
                if (!doc.IsWorkshared)
                {
                    info = "worksharing was not enabled";
                    break;
                }
                var found = new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset).Where(x => x.Name.StartsWith("Academy QA ")).Select(x => x.Name).ToArray();
                ok = doc.IsWorkshared && found.Length == 2;
                info = "workshared=" + doc.IsWorkshared + " count=" + found.Length + " " + string.Join(",", found);
                break;
            case "JoinCut":
                ok = JoinGeometryUtils.AreElementsJoined(doc, doc.GetElement(jwall), doc.GetElement(jfloor));
                info = "wall/floor joined=" + ok;
                break;
            case "FinishSchedule":
                int bindings = Elements<SharedParameterElement>().Count() - beforeBindings;
                ok = diff > 0;
                info = "new schedules=" + diff + " parameters added=" + bindings;
                break;
        }
        var created = ResultElements().Where(element => !previousElementIds.Contains(element.Id.Value)).ToList();
        foreach (var element in created)
        {
            var area = element.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED);
            var measured = area != null && area.StorageType == StorageType.Double ? UnitUtils.ConvertFromInternalUnits(area.AsDouble(), UnitTypeId.SquareMeters).ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " m2" : "";
            Log("CREATED " + current + " " + element.Id.Value + " " + element.Name + " " + measured);
        }
        Log((ok && observed ? "PASS " : "LIMIT ") + current + " " + info + " UI observed=" + observed + " " + lastError);
    }
    Window Window() => PresentationSource.CurrentSources.OfType<PresentationSource>().Select(p => p.RootVisual).OfType<Window>().Where(w => w.IsVisible && w.GetType().Assembly.GetName().Name == "TrueBIM.Catalog." + current).OrderByDescending(w => w.Owner is Window owner && owner.GetType().Assembly == w.GetType().Assembly).FirstOrDefault();
    static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var v in Tree(VisualTreeHelper.GetChild(root, i)))
                yield return v;
    }
    static string Label(W.Button b) => b.Content is string t ? t : string.Join(" ", Tree(b).OfType<W.TextBlock>().Select(v => v.Text));
    static T Named<T>(Window w, string n) where T : FrameworkElement => Tree(w).OfType<T>().First(x => x.Name == n);
    void Click(Window w, string text)
    {
        var b = Tree(w).OfType<W.Button>().First(v => v.Name == text || Label(v).Trim() == text);
        if (!b.IsEnabled)
            throw new Exception("disabled " + text);
        Log("CLICK " + current + " " + text);
        b.RaiseEvent(new RoutedEventArgs(W.Button.ClickEvent));
    }
    static string Status(Window w) => string.Join(" | ", Tree(w).OfType<W.TextBlock>().Select(x => x.Text).Where(s => !string.IsNullOrWhiteSpace(s)).Take(65));
    void Windows()
    {
        if (step != 2 || current == "")
            return;
        var w = Window();
        if (w == null || !driving.Add(w))
            return;
        try
        {
            if (!observed)
                Log("WINDOW " + current + " " + w.GetType().Name + " " + w.Title);
            observed = true;
            switch (current)
            {
                case "FloorFinishing":
                case "CeilingFinishing":
                case "WallFinishing":
                    if (phase++ == 0)
                    {
                        var ck = Tree(w).OfType<W.CheckBox>().FirstOrDefault(b => Convert.ToString(b.Content).Contains("Максимальная толщина"));
                        if (ck != null)
                            ck.IsChecked = false;
                        Named<W.ComboBox>(w, "RoomScope").SelectedValue = "Selected";
                        var cb = Named<W.ComboBox>(w, "BulkType");
                        if (cb.Items.Count > 0)
                            cb.SelectedIndex = 0;
                        Click(w, "AssignBulkType");
                        Click(w, "CheckFinish");
                        Click(w, "CreateFinish");
                        Log("STATUS " + current + " " + Status(w));
                        Click(w, "CloseFinish");
                        submitted = true;
                    }
                    break;
                case "CurtainWallElevations":
                    if (phase++ == 0)
                    {
                        Click(w, "Создать виды");
                        submitted = true;
                    }
                    break;
                case "EngineeringParameters":
                    if (phase++ == 0)
                    {
                        Named<W.ComboBox>(w, "ScopeBox").SelectedIndex = 0;
                        foreach (var n in new[] { "SizeBox", "MassBox", "AreaBox" })
                            Named<W.CheckBox>(w, n).IsChecked = false;
                        Named<W.CheckBox>(w, "DimensionBox").IsChecked = true;
                        Named<W.TextBox>(w, "ReserveBox").Text = "1.1";
                        Click(w, "Заполнить");
                        submitted = true;
                    }
                    break;
                case "ElectricalSchematic":
                    if (phase++ == 0)
                    {
                        Click(w, "Обновить предпросмотр");
                        Click(w, "Обновить отмеченные");
                        Log("STATUS " + current + " " + Status(w));
                        Click(w, "Закрыть");
                        submitted = true;
                    }
                    break;
                case "DatumExtents":
                    if (phase++ == 0)
                    {
                        Click(w, "Переключить все оси на текущем виде в 2D");
                        submitted = true;
                        after = DateTime.UtcNow;
                    }
                    break;
                case "CreateWorksets":
                    if (phase == 0)
                    {
                        Tree(w).OfType<W.TextBox>().First().Text = Path.Combine(root, "worksets.csv");
                        Click(w, "Проверить");
                        phase = 1;
                        after = DateTime.UtcNow;
                    }
                    else if (phase == 1 && (DateTime.UtcNow - after).TotalSeconds > 1.3)
                    {
                        phase = 2;
                        Click(w, "Создать рабочие наборы");
                        submitted = true;
                        after = DateTime.UtcNow;
                    }
                    break;
                case "JoinCut":
                    if (phase == 0)
                    {
                        Click(w, "PreviewButton");
                        phase = 1;
                        after = DateTime.UtcNow;
                    }
                    else if (phase == 1 && (DateTime.UtcNow - after).TotalSeconds > 1.2)
                    {
                        phase = 2;
                        Click(w, "ExecuteButton");
                        submitted = true;
                        after = DateTime.UtcNow;
                    }
                    break;
                case "FinishSchedule":
                    if (phase == 0)
                    {
                        phase = 1;
                        Click(w, "Добавить параметры по умолчанию");
                    }
                    else if (phase == 1)
                    {
                        phase = 2;
                        var scheduleBox = Tree(w).OfType<W.CheckBox>().FirstOrDefault(b => Convert.ToString(b.Content) == "Создавать спецификацию");
                        if (scheduleBox != null)
                            scheduleBox.IsChecked = true;
                        Click(w, "Предпросмотр");
                    }
                    else if (phase == 2)
                    {
                        phase = 3;
                        Click(w, "Сформировать");
                    }
                    else if (phase == 3 && w.GetType().Name == "FinishMissingDescriptionWindow")
                    {
                        Log("SUB " + w.GetType().Name + " " + Status(w));
                        Click(w, "Продолжить");
                    }
                    else if (phase == 3 && w.GetType().Name == "FinishScheduleWindow")
                    {
                        Log("STATUS " + current + " " + Status(w));
                        w.Close();
                        submitted = true;
                    }
                    break;
            }
        }
        catch (Exception ex) { lastError = ex.Message; Log("UI_ERROR " + current + " " + ex.Message + " " + Status(w)); w.Close(); submitted = true; }
        finally { driving.Remove(w); }
    }
}
