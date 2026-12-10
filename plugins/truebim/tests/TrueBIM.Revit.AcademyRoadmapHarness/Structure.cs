using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Xml.Linq;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using A = Autodesk.Windows;

public class StructureQA : IExternalApplication, IExternalEventHandler
{
    string root, active = "", phase = "start"; string[] cases; int index = -1;
    Document doc; UIDocument uidoc; UIApplication ui;
    readonly HashSet<Window> seen = new HashSet<Window>();
    readonly List<ElementId> targetIds = new List<ElementId>();
    DateTime posted; DispatcherTimer timer; bool choosingZones; Window isoWindow; DateTime zonesSelected;
    ExternalEvent work;
    UIControlledApplication host;
    string request;
    string uiLimit;
    bool sawWindow, isoValidated, lintelConfirmed;
    int expectedZones, edgeAttempts, splitQuantity;
    DateTime edgeDue, actionTime;
    IntPtr mainHandle;
    int edgeX, edgeY;
    readonly HashSet<long> baseline = new HashSet<long>();
    readonly Dictionary<long, string> marksBefore = new Dictionary<long, string>();
    readonly HashSet<long> lintelChildren = new HashSet<long>();
    string floorUniqueId;
    void Log(string value)
    {
        File.AppendAllText(Path.Combine(root, "report.txt"), DateTime.Now.ToString("HH:mm:ss") + " " + active + " " + value + Environment.NewLine);
    }
    public Result OnStartup(UIControlledApplication host)
    {
        if (!RoadmapQaRun.IsTargetProcess())
            return Result.Succeeded;
        root = RoadmapQaRun.Structure;
        cases = "RebarFill,RebarSplit,RebarDetailing,IsoFieldRebar,Lintels,PanelMarking,SlabReinforcement,SlabOpenings".Split(',');
        this.host = host;
        work = ExternalEvent.Create(this);
        Log("startup");
        host.Idling += Tick;
        host.DialogBoxShowing += Dialog;
        timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromMilliseconds(350);
        timer.Tick += Windows;
        timer.Start();
        return Result.Succeeded;
    }
    public Result OnShutdown(UIControlledApplication a)
    {
        if (timer != null)
            timer.Stop();
        if (host != null)
        {
            host.Idling -= Tick;
            host.DialogBoxShowing -= Dialog;
        }
        if (work != null)
            work.Dispose();
        return Result.Succeeded;
    }
    void Dialog(object s, DialogBoxShowingEventArgs e)
    {
        if (phase == "start" || phase == "done")
            return;
        var t = e as TaskDialogShowingEventArgs;
        string msg = t == null ? "" : (t.Message ?? "");
        Log("DIALOG " + e.DialogId + " " + msg);
        if (e.DialogId == "TaskDialog_Unresolved_References")
        {
            e.OverrideResult(1002);
            return;
        }
        if (phase != "running" || t == null || e.DialogId.IndexOf("Security", StringComparison.OrdinalIgnoreCase) >= 0)
            return;
        if (active == "Lintels" && lintelConfirmed && msg.StartsWith("Выполнить шаг 3 для 1 типоразмеров", StringComparison.Ordinal))
        {
            e.OverrideResult((int)TaskDialogResult.Yes);
            return;
        }
        if (active == "Lintels" && msg.StartsWith("Шаг 3 завершён", StringComparison.Ordinal))
        {
            actionTime = DateTime.UtcNow;
            e.OverrideResult((int)TaskDialogResult.Close);
            return;
        }
        if (active.StartsWith("Slab") && msg.StartsWith("Плита " + targetIds.FirstOrDefault() + " ·", StringComparison.Ordinal))
        {
            edgeDue = default(DateTime);
            e.OverrideResult((int)TaskDialogResult.Close);
            return;
        }
        if (msg.Contains("Разбито наборов") || msg.Contains("Подробный результат доступен") || msg.Contains("Маркировка завершена") || msg.Contains("Форма 200:") || msg.Contains("Форма 000:") || msg.Contains("В проекте нет обычных наборов") || msg.Contains("Оформлено видов"))
            e.OverrideResult((int)TaskDialogResult.Close);
    }
    IEnumerable<DependencyObject> Tree(DependencyObject node)
    {
        yield return node;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            foreach (var c in Tree(VisualTreeHelper.GetChild(node, i)))
                yield return c;
    }
    string Label(Button b)
    {
        return b.Content is string ? (string)b.Content : String.Join(" ", Tree(b).OfType<TextBlock>().Select(t => t.Text));
    }
    void Click(Window w, string text)
    {
        var button = Tree(w).OfType<Button>().First(b => b.IsEnabled && Label(b).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
        Log("BUTTON " + Label(button));
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
    }
    void Windows(object sender, EventArgs e)
    {
        if (phase != "running")
            return;
        if (edgeDue != default(DateTime) && DateTime.UtcNow >= edgeDue && !seen.Any(w => w.IsVisible))
        {
            if (edgeAttempts == 0 && SendEdgeClick())
                Log("PICK QA slab edge via own viewport at " + edgeX + ", " + edgeY);
            else if (edgeAttempts == 1 && SendEdgeClick())
                Log("PICK retry QA slab edge");
            else
            {
                Log("WAIT if picking continues, select the logged straight edge in this QA document");
                edgeDue = default(DateTime);
            }
            edgeAttempts++;
            if (edgeDue != default(DateTime))
                edgeDue = DateTime.UtcNow.AddSeconds(4);
        }
        if (choosingZones)
        {
            var rootElement = System.Windows.Automation.AutomationElement.RootElement;
            var dialogs = rootElement.FindAll(System.Windows.Automation.TreeScope.Children, new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ProcessIdProperty, System.Diagnostics.Process.GetCurrentProcess().Id));
            foreach (System.Windows.Automation.AutomationElement dialog in dialogs)
            {
                if (dialog.Current.ClassName != "#32770" || !(dialog.Current.Name.Contains("карт") || dialog.Current.Name.Contains("зон") || dialog.Current.Name == "Open" || dialog.Current.Name == "Открыть"))
                    continue;
                var nameBox = dialog.FindFirst(System.Windows.Automation.TreeScope.Descendants, new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.AutomationIdProperty, "1148"));
                var open = dialog.FindFirst(System.Windows.Automation.TreeScope.Descendants, new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.AutomationIdProperty, "1"));
                if (nameBox == null || open == null || !(open.Current.Name.IndexOf("Open", StringComparison.OrdinalIgnoreCase) >= 0 || open.Current.Name.Contains("Открыть")))
                    continue;
                object vp;
                if (!nameBox.TryGetCurrentPattern(System.Windows.Automation.ValuePattern.Pattern, out vp))
                {
                    nameBox = nameBox.FindFirst(System.Windows.Automation.TreeScope.Descendants, new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty, System.Windows.Automation.ControlType.Edit));
                    if (nameBox == null || !nameBox.TryGetCurrentPattern(System.Windows.Automation.ValuePattern.Pattern, out vp))
                        continue;
                }
                choosingZones = false;
                ((System.Windows.Automation.ValuePattern)vp).SetValue(Path.Combine(root, "sample-slab-zones.json"));
                ((System.Windows.Automation.InvokePattern)open.GetCurrentPattern(System.Windows.Automation.InvokePattern.Pattern)).Invoke();
                zonesSelected = DateTime.UtcNow;
                Log("FILE PICKED sample-slab-zones.json");
                return;
            }
        }
        else if (active == "IsoFieldRebar" && isoWindow != null && isoWindow.IsVisible && zonesSelected != default(DateTime) && (DateTime.UtcNow - zonesSelected).TotalSeconds > 1.5)
        {
            var texts = Tree(isoWindow).OfType<TextBlock>().Select(t => t.Text).Where(s => s != null && (s.Contains("JSON") || s.Contains("зон") || s.Contains("контур") || s.Contains("slab-zone") || s.Contains("sample-slab"))).Distinct();
            var result = string.Join(" | ", texts);
            isoValidated = result.Contains("Готовые зоны загружены. Контуров: " + expectedZones + ".") || result.Contains("Показано контуров: " + expectedZones + ".");
            if (isoValidated || (DateTime.UtcNow - zonesSelected).TotalSeconds > 12)
            {
                Log("ZONES expected=" + expectedZones + " actual screen " + result);
                isoWindow.Close();
                isoWindow = null;
                choosingZones = false;
            }
        }
        foreach (var w in PresentationSource.CurrentSources.Cast<PresentationSource>().Select(p => p.RootVisual).OfType<Window>().Where(w => w.IsVisible && !seen.Contains(w)).ToList())
        {
            var cls = w.GetType();
            var asm = cls.Assembly.GetName().Name;
            if (asm != "TrueBIM.Catalog." + active && !(active == "PanelMarking" && asm == "Vernadskogo.App"))
                continue;
            seen.Add(w);
            sawWindow = true;
            actionTime = DateTime.UtcNow;
            var nodes = Tree(w).ToList();
            var words = nodes.OfType<TextBlock>().Select(t => t.Text).Where(t => !String.IsNullOrWhiteSpace(t)).Distinct().ToList();
            Log("WINDOW " + cls.Name + " " + w.Title + " | " + String.Join(" | ", words).Substring(0, Math.Min(1250, String.Join(" | ", words).Length)));
            try
            {
                if (cls.Name == "RebarFillWindow")
                {
                    var par = nodes.OfType<System.Windows.Controls.ComboBox>().First(c => c.DisplayMemberPath == "Label");
                    var item = par.Items.Cast<object>().First(x => new[] { "комментарии", "comments" }.Contains(((string)x.GetType().GetProperty("Name").GetValue(x, null)).ToLowerInvariant()));
                    par.SelectedItem = item;
                    var value = nodes.OfType<System.Windows.Controls.TextBox>().First(t => t.MinHeight == 32 && t.ToolTip == null);
                    value.Text = "Academy UI QA";
                    Click(w, "Заполнить");
                }
                else if (cls.Name == "IsoFieldRebarWindow")
                {
                    isoWindow = w;
                    choosingZones = true;
                    Click(w, "Выбрать карты или готовые зоны");
                }
                else if (cls.Name == "RebarFillResultWindow")
                    Click(w, "Закрыть");
                else if (cls.Name == "RebarSplitWindow")
                    Click(w, "Разбить");
                else if (cls.Name == "RebarDetailingWindow")
                    Click(w, "Оформить выбранные");
                else if (cls.Name == "LintelSourceModeWindow")
                {
                    var options = nodes.OfType<RadioButton>().Where(x => x.IsEnabled).ToList();
                    foreach (var op in options)
                        Log("SOURCE " + String.Join(" ", Tree(op).OfType<TextBlock>().Select(x => x.Text)));
                    var opt = options.Single(x => Convert.ToString(x.Tag) == "CurrentSelection");
                    opt.IsChecked = true;
                    Click(w, "Далее");
                }
                else if (cls.Name == "LintelsWindow")
                {
                    var grid = nodes.OfType<DataGrid>().First(g => g.IsVisible);
                    Log("PREVIEW types=" + grid.Items.Count);
                    if (grid.Items.Count != 1)
                        throw new InvalidOperationException("Expected one type from the selected QA lintel");
                    Click(w, "Выбрать все");
                    w.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            lintelConfirmed = true;
                            Click(w, "Шаг 3: создать сборки");
                        }
                        catch (Exception ex) { uiLimit = ex.Message; Log("UI LIMIT " + uiLimit); w.Close(); }
                    }), DispatcherPriority.Background);
                }
                else if (cls.Name == "LintelAssemblyPreflightWindow")
                {
                    uiLimit = "Assembly creation blocked by preflight";
                    Log(uiLimit + " " + String.Join(" | ", words));
                    w.Close();
                }
                else if (cls.Name == "MarkingWindow")
                {
                    var grid = nodes.OfType<DataGrid>().First();
                    int n = 0;
                    foreach (var row in grid.Items.Cast<object>())
                    {
                        var prop = row.GetType().GetProperty("Number");
                        if (prop != null)
                        {
                            n++;
                            prop.SetValue(row, n.ToString(), null);
                        }
                    }
                    grid.Items.Refresh();
                    Log("MATERIAL ROWS " + n);
                    Click(w, "Маркировать");
                }
                else if (cls.Name == "SlabWindow")
                {
                    var frames = nodes.OfType<CheckBox>().FirstOrDefault(c => Convert.ToString(c.Content).StartsWith("Расставить поддерживающие"));
                    if (frames != null)
                        frames.IsChecked = false;
                    Click(w, "Армировать");
                    edgeDue = DateTime.UtcNow.AddSeconds(1);
                    Log("WAIT pick edge in QA model");
                }
                else if (cls.Name == "SlabOpeningWindow")
                {
                    Log("OPENING BUTTONS " + String.Join(" | ", nodes.OfType<Button>().Select(Label)));
                    var b = nodes.OfType<Button>().First(x => x.IsDefault);
                    Click(w, Label(b));
                }
                else
                {
                    Log("UI buttons " + String.Join(" | ", nodes.OfType<Button>().Where(b => b.IsEnabled).Select(Label).Take(20)));
                    w.Close();
                }
            }
            catch (Exception ex) { uiLimit = ex.Message; Log("UI LIMIT " + ex.Message); if (w.IsVisible) w.Close(); }
        }
    }
    void Open(string filename)
    {
        string path = Path.Combine(root, filename);
        uidoc = RoadmapQaModels.Open(ui, path);
        doc = uidoc.Document;
        Log("MODEL " + doc.Title + " " + doc.PathName + " from " + path);
    }
    List<T> All<T>() where T : Element
    {
        return new FilteredElementCollector(doc).OfClass(typeof(T)).Cast<T>().ToList();
    }
    void Setup()
    {
        targetIds.Clear();
        if (active == "PanelMarking")
        {
            Open("Panels.rvt");
        }
        else if (active == "RebarDetailing")
        {
            Open("QA-node.rvt");
        }
        else
        {
            Open("StructureQA.rvt");
        }
        var rebar = All<Rebar>();
        mainHandle = ui.MainWindowHandle;
        if (active == "RebarFill")
        {
            targetIds.AddRange(rebar.Where(x => String.IsNullOrEmpty(x.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS).AsString())).Take(3).Select(x => x.Id));
        }
        if (active == "RebarSplit")
        {
            var set = rebar.Where(x => x.NumberOfBarPositions > 1 && x.NumberOfBarPositions <= 40).OrderBy(x => x.NumberOfBarPositions).FirstOrDefault();
            if (set == null)
                throw new Exception("No bar set");
            targetIds.Add(set.Id);
            splitQuantity = set.Quantity;
            Log("SET " + set.Id + " bars=" + set.Quantity);
        }
        if (active == "RebarDetailing")
        {
            var node = All<ViewPlan>().SingleOrDefault(v => !v.IsTemplate && v.Name == "Узел 1");
            if (node == null || node.Name != "Узел 1" || !node.CropBoxActive)
                throw new InvalidOperationException("Expected node view is absent.");
            targetIds.Add(node.Id);
            Log("NODE " + node.Name + " " + node.Id);
        }
        if (active == "IsoFieldRebar")
        {
            var json = File.ReadAllText(Path.Combine(root, "sample-slab-zones.json"));
            expectedZones = System.Text.RegularExpressions.Regex.Matches(json, @"""id""\s*:\s*""slab-zone-[^""]+""").Count;
            if (expectedZones != 2)
                throw new InvalidDataException("Expected the two reference contours");
        }
        if (active == "Lintels")
            targetIds.Add(CreateLintelFixture().Id);
        if (active.StartsWith("Slab"))
        {
            var f = All<Floor>().Single(x => x.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() == "QA-SLAB" && RebarHostData.GetRebarHostData(x) != null);
            targetIds.Add(f.Id);
            floorUniqueId = f.UniqueId;
            var v = All<ViewPlan>().FirstOrDefault(x => !x.IsTemplate && x.GenLevel != null && x.GenLevel.Id == f.LevelId && x.ViewType == ViewType.FloorPlan);
            if (v != null)
                uidoc.ActiveView = v;
            uidoc.ShowElements(f.Id);
            var bb = f.get_BoundingBox(null);
            Log("FLOOR " + f.Id + " view " + uidoc.ActiveView.Name + " bounds " + bb.Min + " " + bb.Max);
            var face = f.GetGeometryObjectFromReference(HostObjectUtils.GetTopFaces(f)[0]) as PlanarFace;
            var edge = face.GetEdgesAsCurveLoops().OrderByDescending(loop => loop.GetExactLength()).First().OfType<Line>().OrderByDescending(l => l.Length).First();
            var point = edge.Evaluate(.5, true);
            var uiv = uidoc.GetOpenUIViews().First(x => x.ViewId == uidoc.ActiveView.Id);
            var corners = uiv.GetZoomCorners();
            var screen = uiv.GetWindowRectangle();
            var delta = point - corners[0];
            var extent = corners[1] - corners[0];
            var view = uidoc.ActiveView;
            edgeX = (int)Math.Round(screen.Left + (screen.Right - screen.Left) * delta.DotProduct(view.RightDirection) / extent.DotProduct(view.RightDirection));
            edgeY = (int)Math.Round(screen.Bottom - (screen.Bottom - screen.Top) * delta.DotProduct(view.UpDirection) / extent.DotProduct(view.UpDirection));
            Log("POINT " + point + " desktop (" + (screen.Left + (screen.Right - screen.Left) * delta.DotProduct(view.RightDirection) / extent.DotProduct(view.RightDirection)) + "," + (screen.Bottom - (screen.Bottom - screen.Top) * delta.DotProduct(view.UpDirection) / extent.DotProduct(view.UpDirection)) + ") rect " + screen.Left + "," + screen.Top + "," + screen.Right + "," + screen.Bottom);
        }
        uidoc.Selection.SetElementIds(targetIds);
        CaptureBefore();
        Log("BEFORE " + Counts() + " selected=" + String.Join(",", targetIds));
    }
    string Counts()
    {
        return "rebar=" + All<Rebar>().Count + " area=" + All<AreaReinforcement>().Count + " notes=" + All<TextNote>().Count + " tags=" + All<IndependentTag>().Count;
    }
    HashSet<long> Artifacts()
    {
        IEnumerable<Element> elements = Enumerable.Empty<Element>();
        if (active == "Lintels")
            elements = All<AssemblyInstance>();
        if (active == "RebarSplit" || active == "IsoFieldRebar")
            elements = All<Rebar>();
        if (active == "RebarDetailing" && targetIds.Count == 1)
            elements = new FilteredElementCollector(doc).OwnedByView(targetIds[0]).WhereElementIsNotElementType()
                .Where(e => e is TextNote || e is IndependentTag || e is Dimension || e is DetailCurve || e is FamilyInstance);
        if (active.StartsWith("Slab"))
        {
            var id = new Guid(active == "SlabOpenings" ? "49771B6E-4964-466F-B119-D45CE4195C07" : "9C101632-7FAB-4413-A6F6-3493E017D17A");
            var schema = Autodesk.Revit.DB.ExtensibleStorage.Schema.Lookup(id);
            if (schema != null)
                elements = new FilteredElementCollector(doc).WherePasses(new Autodesk.Revit.DB.ExtensibleStorage.ExtensibleStorageFilter(id))
                .Where(e => e.GetEntity(schema).Get<string>("SlabUniqueId") == floorUniqueId);
        }
        return new HashSet<long>(elements.Select(e => e.Id.Value));
    }
    Dictionary<long, string> Marks()
    {
        return All<Wall>().ToDictionary(w => w.Id.Value, w => w.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "");
    }
    void CaptureBefore()
    {
        baseline.Clear();
        baseline.UnionWith(Artifacts());
        marksBefore.Clear();
        if (active == "PanelMarking")
            foreach (var kv in Marks())
                marksBefore[kv.Key] = kv.Value;
    }
    void After()
    {
        if (ui.ActiveUIDocument == null || !ui.ActiveUIDocument.Document.Equals(doc))
            throw new InvalidOperationException("QA document no longer active");
        var now = Artifacts();
        var added = now.Except(baseline).ToArray();
        var removed = baseline.Except(now).ToArray();
        bool ok = false;
        string evidence = "added=" + added.Length + " removed=" + removed.Length + " new IDs=" + string.Join(",", added.Take(15));
        if (active == "RebarFill")
        {
            var comments = targetIds.Select(id => doc.GetElement(id)?.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString()).ToArray();
            ok = comments.Length > 0 && comments.All(c => c == "Academy UI QA");
            evidence = "target IDs=" + string.Join(",", targetIds) + " comments=" + string.Join("|", comments);
        }
        else if (active == "RebarSplit")
        {
            int bars = added.Sum(n => (doc.GetElement(new ElementId(n)) as Rebar)?.Quantity ?? 0);
            ok = added.Length > 0 && removed.Contains(targetIds[0].Value) && bars == splitQuantity;
            evidence += " original bars=" + splitQuantity + " created bars=" + bars;
        }
        else if (active == "PanelMarking")
        {
            var values = Marks();
            var changed = values.Where(kv => marksBefore.ContainsKey(kv.Key) && marksBefore[kv.Key] != kv.Value).ToList();
            ok = changed.Count > 0 && changed.All(kv => System.Text.RegularExpressions.Regex.IsMatch(kv.Value, @"^\d+_1_.+_\d+$"));
            evidence = "changed marks=" + changed.Count + " " + string.Join(" | ", changed.Take(5).Select(kv => kv.Key + " " + marksBefore[kv.Key] + " -> " + kv.Value));
        }
        else if (active == "Lintels")
        {
            var matching = added.Select(n => doc.GetElement(new ElementId(n)) as AssemblyInstance).Where(a => a != null && a.GetMemberIds().Select(m => m.Value).Intersect(lintelChildren).Any()).ToList();
            ok = matching.Count == 1;
            evidence += " matching QA assembly=" + string.Join(",", matching.Select(a => a.Id + ":" + a.AssemblyTypeName));
        }
        else if (active == "IsoFieldRebar")
        {
            ok = isoValidated && added.Length == 0 && removed.Length == 0;
            evidence += " expected JSON contours=" + expectedZones + " UI count matched=" + isoValidated + " (import/preview only)";
        }
        else
            ok = added.Length > 0;
        Log((ok && sawWindow && uiLimit == null ? "PASS " : "LIMIT ") + evidence + " " + uiLimit);
    }
    FamilyInstance CreateLintelFixture()
    {
        lintelChildren.Clear();
        var app = doc.Application;
        string template = RoadmapQaRun.Template("Metric Generic Model.rft");
        string slug = Guid.NewGuid().ToString("N").Substring(0, 8);
        var child = app.NewFamilyDocument(template);
        Document parent = null;
        try
        {
            using (var tx = new Transaction(child, "QA shared lintel member"))
            {
                tx.Start();
                child.OwnerFamily.get_Parameter(BuiltInParameter.FAMILY_SHARED).Set(1);
                var points = new[] { XYZ.Zero, new XYZ(3, 0, 0), new XYZ(3, .5, 0), new XYZ(0, .5, 0) };
                var loop = new CurveArray();
                for (int i = 0; i < 4; i++)
                    loop.Append(Line.CreateBound(points[i], points[(i + 1) % 4]));
                var shape = new CurveArrArray();
                shape.Append(loop);
                var plane = SketchPlane.Create(child, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, XYZ.Zero));
                child.FamilyCreate.NewExtrusion(true, shape, plane, .5);
                if (child.FamilyManager.CurrentType == null)
                    child.FamilyManager.NewType("QA");
                tx.Commit();
            }
            child.SaveAs(Path.Combine(root, "QA-Member-" + slug + ".rfa"));
            parent = app.NewFamilyDocument(template);
            var family = child.LoadFamily(parent);
            using (var tx = new Transaction(parent, "QA nest two shared members"))
            {
                tx.Start();
                var symbol = (FamilySymbol)parent.GetElement(family.GetFamilySymbolIds().First());
                if (!symbol.IsActive)
                    symbol.Activate();
                parent.Regenerate();
                foreach (double y in new[] { 0.0, 1.0 })
                    parent.FamilyCreate.NewFamilyInstance(new XYZ(0, y, 0), symbol, StructuralType.NonStructural);
                if (parent.FamilyManager.CurrentType == null)
                    parent.FamilyManager.NewType("QA");
                tx.Commit();
            }
            parent.SaveAs(Path.Combine(root, "QA-Lintel-" + slug + ".rfa"));
            var lintel = parent.LoadFamily(doc);
            using (var tx = new Transaction(doc, "QA place lintel"))
            {
                tx.Start();
                var sym = (FamilySymbol)doc.GetElement(lintel.GetFamilySymbolIds().First());
                if (!sym.IsActive)
                    sym.Activate();
                doc.Regenerate();
                var level = All<Level>().OrderBy(l => l.Elevation).First();
                var instance = doc.Create.NewFamilyInstance(new XYZ(0, 0, level.Elevation), sym, level, StructuralType.NonStructural);
                tx.Commit();
                lintelChildren.UnionWith(instance.GetSubComponentIds().Select(i => i.Value));
                if (lintelChildren.Count != 2)
                    throw new InvalidOperationException("Expected two QA shared nested elements");
                Log("QA lintel=" + instance.Id + " members=" + string.Join(",", lintelChildren));
                return instance;
            }
        }
        finally { if (parent != null && parent.IsValidObject) parent.Close(false); if (child.IsValidObject) child.Close(false); }
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct Point
    {
        public int X, Y;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr hwnd, ref Point point);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr ChildWindowFromPointEx(IntPtr hwnd, Point point, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder buffer, int length);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wp, IntPtr lp);
    bool SendEdgeClick()
    {
        IntPtr target = mainHandle;
        Point pt = new Point();
        for (int i = 0; i < 12; i++)
        {
            pt = new Point { X = edgeX, Y = edgeY };
            if (!ScreenToClient(target, ref pt))
                return false;
            var child = ChildWindowFromPointEx(target, pt, 7);
            if (child == IntPtr.Zero || child == target)
                break;
            target = child;
        }
        var cls = new System.Text.StringBuilder(128);
        GetClassName(target, cls, cls.Capacity);
        uint process;
        GetWindowThreadProcessId(target, out process);
        if (process != System.Diagnostics.Process.GetCurrentProcess().Id || !cls.ToString().StartsWith("AfxFrameOrView") || pt.X < 0 || pt.Y < 0)
            return false;
        var point = (IntPtr)((pt.Y << 16) | (pt.X & 65535));
        PostMessage(target, 512, IntPtr.Zero, point);
        PostMessage(target, 513, (IntPtr)1, point);
        return PostMessage(target, 514, IntPtr.Zero, point);
    }
    public string GetName()
    {
        return "Academy structure QA: fixed model operations";
    }
    void Tick(object sender, IdlingEventArgs e)
    {
        if (phase == "done" || request != null || work == null)
            return;
        if (phase == "start")
        {
            if (!RoadmapQaRun.TryStart("structure"))
                return;
            phase = "next";
        }
        if (phase == "running")
        {
            if ((DateTime.UtcNow - posted).TotalSeconds < 3 || (DateTime.UtcNow - actionTime).TotalSeconds < 1.5)
                return;
            if (choosingZones || isoWindow != null && isoWindow.IsVisible)
            {
                if ((DateTime.UtcNow - posted).TotalSeconds < 60)
                    return;
                uiLimit = "Source UI did not finish in 60 sec";
                choosingZones = false;
                if (isoWindow != null)
                    isoWindow.Close();
                isoWindow = null;
            }
            if (!sawWindow && (DateTime.UtcNow - posted).TotalSeconds < 16)
                return;
            request = "verify";
        }
        else if (phase == "next")
            request = "setup";
        else
            return;
        var state = work.Raise();
        if (state != ExternalEventRequest.Accepted && state != ExternalEventRequest.Pending)
        {
            request = null;
            Log("Queue " + state);
        }
    }
    public void Execute(UIApplication application)
    {
        var action = request;
        request = null;
        if (action == null || phase == "done")
            return;
        try
        {
            ui = application;
            if (action == "verify")
            {
                After();
                foreach (var window in seen.Where(w => w.IsVisible).ToArray())
                    window.Close();
                phase = "next";
                return;
            }
            if (++index >= cases.Length)
            {
                phase = "done";
                RoadmapQaRun.Finish("structure");
                Log("DONE");
                return;
            }
            active = cases[index];
            uiLimit = null;
            lintelConfirmed = false;
            sawWindow = false;
            isoValidated = false;
            isoWindow = null;
            choosingZones = false;
            zonesSelected = default(DateTime);
            edgeDue = default(DateTime);
            edgeAttempts = 0;
            seen.Clear();
            Setup();
            A.RibbonButton item;
            if (active == "PanelMarking")
            {
                var tab = A.ComponentManager.Ribbon.Tabs.First(t => t.Title == "Вернадского");
                item = tab.Panels.SelectMany(p => p.Source.Items).OfType<A.RibbonButton>().First(i => (i.Id ?? "").Contains("MarkPanels"));
            }
            else
            {
                var manifest = RoadmapQaRun.Manifest(active);
                var definition = XDocument.Load(manifest).Root.Elements("AddIn").Single(x => (string)x.Attribute("Type") == "Command");
                string label = (string)definition.Element("Text");
                Func<A.RibbonButton> find = () => A.ComponentManager.Ribbon.Tabs.SelectMany(t => t.Panels).SelectMany(p => p.Source.Items)
                    .OfType<A.RibbonSplitButton>().Where(b => b.Id == "EXTERNAL_TOOLS_BTN").SelectMany(b => b.Items).OfType<A.RibbonButton>().FirstOrDefault(i => i.Text == label);
                item = find();
                if (item == null)
                {
                    ui.LoadAddIn(manifest);
                    item = find();
                }
                if (item == null)
                    throw new Exception("Missing in External Tools: " + label);
            }
            if (item.CommandHandler == null || !item.CommandHandler.CanExecute(item))
                throw new Exception("Command unavailable: " + item.Text);
            phase = "running";
            posted = DateTime.UtcNow;
            Log("RIBBON " + item.Text + " " + item.Id);
            Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() =>
            {
                if (doc.Equals(ui.ActiveUIDocument?.Document))
                    item.CommandHandler.Execute(item);
                else
                {
                    uiLimit = "QA document changed before command dispatch";
                    Log(uiLimit);
                }
            }));
        }
        catch (Exception ex) { Log("LIMIT " + ex.ToString()); phase = "next"; }
    }
}
