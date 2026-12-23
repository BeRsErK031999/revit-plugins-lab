using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.IO.Compression;
using System.Reflection;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Automation;
using System.Runtime.InteropServices;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using Autodesk.Revit.DB;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;
using A = Autodesk.Windows;

public sealed partial class Documentation : IExternalEventHandler
{
    static Documentation instance;
    readonly string[] cases = { "VoltageDropCalculation", "ParameterAudit", "ClashReport", "Tep", "SheetNumbering", "ScheduleRegister", "CollapseScheduleColumns" };
    string root, inputs, addins, current;
    int index, phase;
    bool finished, posted, pending, driving, started;
    DateTime deadline, uiAfter;
    ExternalEvent evt;
    Window window;
    DispatcherTimer timer;
    UIDocument uidoc; Document doc;
    string UiLog => Path.Combine(root, "documentation.log");
    internal static void Attach(UIControlledApplication host)
    {
        if (instance != null || !RoadmapQaRun.IsTargetProcess())
            return;
        var pendingInstance = new Documentation
        {
            root = RoadmapQaRun.Controller,
            inputs = RoadmapQaRun.Documentation,
            addins = RoadmapQaRun.Addins
        };
        try
        {
            pendingInstance.evt = ExternalEvent.Create(pendingInstance);
            host.Idling += pendingInstance.Idle;
            host.DialogBoxShowing += pendingInstance.Dialog;
            instance = pendingInstance;
            instance.Log("ATTACHED; waiting documentation.start");
        }
        catch (Exception ex) { pendingInstance.Log("ATTACH ERROR " + ex); throw; }
    }
    public static void Detach(UIControlledApplication host)
    {
        if (instance == null)
            return;
        host.Idling -= instance.Idle;
        host.DialogBoxShowing -= instance.Dialog;
        instance.timer?.Stop();
        instance.evt?.Dispose();
        instance = null;
    }
    public string GetName() => "Academy fixed documentation UI cases";
    void Log(string value)
    {
        lock (this)
        {
            File.AppendAllText(UiLog, DateTime.Now.ToString("HH:mm:ss") + " " + value + Environment.NewLine);
        }
    }
    void Check(bool state, string text)
    {
        if (!state)
            throw new Exception(text);
        Log("CHECK " + current + " " + text);
    }
    static Window[] Windows() => PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).OfType<Window>().Where(w => w.IsVisible).ToArray();
    void End(string text)
    {
        if (finished)
            return;
        finished = true;
        Log(text + " " + current);
        if (window != null && window.IsVisible)
            window.Close();
        window = null;
    }
    void Dialog(object sender, DialogBoxShowingEventArgs e)
    {
        if (!started || finished || index >= cases.Length)
            return;
        var task = e as TaskDialogShowingEventArgs;
        string msg = task?.Message ?? "";
        Log("REVIT DIALOG " + current + " " + e.DialogId + " " + msg);
        if (e.DialogId == "TaskDialog_Unresolved_References")
        {
            e.OverrideResult(1002);
            return;
        }
        if (task != null && current == "CollapseScheduleColumns" && msg.Contains("Скрыто столбцов:") && msg.Contains("Показано столбцов:"))
        {
            e.OverrideResult((int)TaskDialogResult.Close);
            return;
        }
        if (task != null && current == "ScheduleRegister" && (msg.Contains("Обработано листов:") || msg.Contains("Выбрано листов:")) && msg.Contains("Строк"))
            e.OverrideResult((int)TaskDialogResult.Close);
    }
    void Idle(object sender, IdlingEventArgs e)
    {
        if (index >= cases.Length || !RoadmapQaRun.TryStart("documentation"))
            return;
        if (!started)
        {
            started = true;
            Log("START fixed suite " + root);
            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
            timer.Tick += (s, a) => { Drive(); if (!pending && index < cases.Length) { pending = true; if (evt.Raise() != ExternalEventRequest.Accepted) pending = false; } };
            timer.Start();
        }
        if (!pending)
        {
            pending = true;
            if (evt.Raise() != ExternalEventRequest.Accepted)
                pending = false;
        }
    }
    string Model(string name)
    {
        switch (name)
        {
            case "ClashReport":
                return Path.Combine(inputs, "ClashReport", "WallPair.rvt");
            case "ParameterAudit":
            case "VoltageDropCalculation":
                return Path.Combine(inputs, "ParameterAudit", "WallAudit.rvt");
            case "Tep":
                return Path.Combine(inputs, "Tep", "Host.rvt");
            case "CollapseScheduleColumns":
                return Path.Combine(inputs, "CollapseScheduleColumns", "SteelSchedule.rvt");
            default:
                return Path.Combine(inputs, "Sheets", "Sheets.rvt");
        }
    }
    void OpenModel(UIApplication ui, string key)
    {
        string path = Path.GetFullPath(Model(key));
        if (!path.StartsWith(Path.GetFullPath(inputs) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new Exception("Invalid fixture path");
        uidoc = RoadmapQaModels.Open(ui, path);
        doc = uidoc.Document;
        Log("QA model " + doc.PathName + " from " + path);
    }
    IEnumerable<A.RibbonButton> Menu() => A.ComponentManager.Ribbon.Tabs.SelectMany(t => t.Panels).SelectMany(p => p.Source.Items).OfType<A.RibbonSplitButton>().Where(b => b.Id == "EXTERNAL_TOOLS_BTN").SelectMany(b => b.Items).OfType<A.RibbonButton>();
    void Command(UIApplication ui, string key)
    {
        var name = "TrueBIM.Catalog." + key;
        string manifest = RoadmapQaRun.Manifest(key);
        var nodes = XDocument.Load(manifest).Root.Elements("AddIn").ToArray();
        var entry = nodes.Single(n => (string)n.Attribute("Type") == "Command");
        string label = entry.Element("Text").Value;
        if (!Menu().Any(x => x.Text == label))
        {
            Log("Official LoadAddIn " + manifest);
            ui.LoadAddIn(manifest);
        }
        var command = Menu().Single(x => x.Text == label);
        if (command.CommandHandler == null)
            throw new Exception("External Tools handler unavailable " + label);
        Log("EXTERNAL TOOLS " + key + " " + label + " " + entry.Element("AddInId").Value + " " + command.GetType().Name);
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                if (!doc.Equals(ui.ActiveUIDocument?.Document))
                    throw new InvalidOperationException("QA project changed before command dispatch.");
                command.CommandHandler.Execute(command);
            }
            catch (Exception ex) { Log("COMMAND ERROR " + ex); End("FAIL"); }
        }));
    }
    public void Execute(UIApplication ui)
    {
        pending = false;
        if (!started || index >= cases.Length)
            return;
        try
        {
            if (finished)
            {
                index++;
                current = null;
                window = null;
                phase = 0;
                posted = false;
                finished = false;
                if (index >= cases.Length)
                {
                    timer.Stop();
                    RoadmapQaRun.Finish("documentation");
                    Log("DONE");
                    return;
                }
            }
            if (current == null)
            {
                current = cases[index];
                Log("START " + current);
                OpenModel(ui, current);
                Prepare(current);
                deadline = DateTime.UtcNow.AddMinutes(6);
                return;
            }
            if (!posted)
            {
                posted = true;
                uiAfter = DateTime.UtcNow.AddSeconds(1);
                if (!doc.Equals(ui.ActiveUIDocument?.Document))
                    throw new InvalidOperationException("QA project is no longer active.");
                Command(ui, current);
                return;
            }
            if (DateTime.UtcNow >= deadline)
            {
                End("TIMEOUT");
                return;
            }
            if (DateTime.UtcNow >= uiAfter)
                Readback(current);
        }
        catch (Exception ex) { Log("ERROR " + current + " " + ex); End("FAIL"); }
    }
    void Drive()
    {
        if (!posted || finished || current == null || driving || index >= cases.Length)
            return;
        try
        {
            driving = true;
            if (window == null)
            {
                window = Windows().FirstOrDefault(w => w.GetType().Assembly.GetName().Name == "TrueBIM.Catalog." + current);
                if (window == null)
                    return;
                string actual = window.GetType().Assembly.Location;
                string expected = Path.Combine(addins, "TrueBIM.Catalog." + current, "TrueBIM.Catalog." + current + ".dll");
                Check(string.Equals(Path.GetFullPath(actual), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase), "window from installed DLL " + actual);
                Log("WINDOW " + current + " " + window.GetType().Name + " " + window.Title);
            }
            if (window.IsVisible)
                Actions(current);
        }
        catch (Exception ex) { Log("UI ERROR " + current + " " + ex); End("FAIL"); }
        finally { driving = false; }
    }
}
public sealed partial class Documentation
{
    ViewSchedule vrs, template, split;
    ViewSheet[] sh; Dictionary<long, string> before;
    List<long> clashIds; List<long> auditIds;
    string ClashCsv() => Path.Combine(root, "clash.csv");
    Dictionary<string, bool> vrsBefore;
    void Tx(string label, Action body)
    {
        using (var tx = new Transaction(doc, "QA " + label))
        {
            tx.Start();
            body();
            tx.Commit();
        }
    }
    IEnumerable<T> Elements<T>() where T : Element => new FilteredElementCollector(doc).OfClass(typeof(T)).Cast<T>();
    void Prepare(string which)
    {
        switch (which)
        {
            case "ClashReport":
                clashIds = Elements<Wall>().OrderBy(w => w.Id.Value).Take(2).Select(w => w.Id.Value).ToList();
                Check(clashIds.Count == 2, "two QA walls available");
                File.WriteAllLines(ClashCsv(), new[]{"ClashId;Name;ElementId1;ElementId2",
                    "QA-01;Roadmap QA wall pair;"+clashIds[0]+";"+clashIds[1]});
                break;
            case "ParameterAudit":
                auditIds = Elements<Wall>().Select(w => w.Id.Value).ToList();
                Check(auditIds.Count >= 2, "wall fixture " + auditIds.Count);
                break;
            case "SheetNumbering":
                before = Elements<ViewSheet>().Where(s => !s.IsPlaceholder).ToDictionary(s => s.Id.Value, s => s.SheetNumber);
                break;
            case "CollapseScheduleColumns":
                vrs = Elements<ViewSchedule>().Single(v => v.Name == "Арматура • Ведомость расхода стали ППП");
                uidoc.ActiveView = vrs;
                vrsBefore = Fields(vrs);
                Log("VRS before " + vrsBefore.Count);
                break;
            case "ScheduleRegister":
                PrepareRegister();
                uidoc.Selection.SetElementIds(sh.Select(s => s.Id).ToArray());
                break;
        }
    }
    static Dictionary<string, bool> Fields(ViewSchedule schedule)
    {
        var result = new Dictionary<string, bool>();
        var def = schedule.Definition;
        foreach (var id in def.GetFieldOrder())
        {
            var f = def.GetField(id);
            result[f.GetName()] = f.IsHidden;
        }
        return result;
    }
    void PrepareRegister()
    {
        Tx("schedule register fixture", () =>
        {
            sh = new[] { ViewSheet.Create(doc, ElementId.InvalidElementId), ViewSheet.Create(doc, ElementId.InvalidElementId) };
            for (int i = 0; i < 2; i++)
            {
                sh[i].SheetNumber = "QA-REG-" + (i + 1);
                sh[i].Name = "QA register segment " + (i + 1);
            }
            split = ViewSchedule.CreateSchedule(doc, new ElementId(BuiltInCategory.OST_Walls));
            split.Name = "QA two-segment wall schedule";
            var d = split.Definition;
            d.AddField(d.GetSchedulableFields().First(f => f.FieldType == ScheduleFieldType.Instance));
            doc.Regenerate();
            split.Split(2);
            doc.Regenerate();
            for (int i = 0; i < 2; i++)
                ScheduleSheetInstance.Create(doc, sh[i].Id, split.Id, new XYZ(1, 1, 0), i);
            template = Elements<ViewSchedule>().FirstOrDefault(v => v.Name == "• Т • Общие данные • Ведомость спецификаций");
            if (template != null)
            {
                Log("Using QA project corporate template " + template.Id.Value);
                return;
            }
            template = ViewSchedule.CreateSheetList(doc);
            template.Name = "• Т • Общие данные • Ведомость спецификаций";
            var td = template.Definition;
            foreach (var field in td.GetSchedulableFields().Take(3))
                td.AddField(field);
            doc.Regenerate();
            using (var table = template.GetTableData())
            using (var h = table.GetSectionData(SectionType.Header))
            {
                var c = h.FirstColumnNumber;
                int r = h.FirstRowNumber;
                while (h.NumberOfColumns < 3)
                    h.InsertColumn(h.LastColumnNumber + 1);
                while (h.NumberOfRows < 3)
                    h.InsertRow(h.LastRowNumber + 1);
                h.SetCellText(r, c, "Ведомость спецификаций");
                for (int i = 0; i < 3; i++)
                {
                    h.SetCellText(r + 1, c + i, new[] { "Лист", "Наименование", "Примечание" }[i]);
                }
                Log("TEMPLATE " + template.Name + " " + h.NumberOfRows + "x" + h.NumberOfColumns);
            }
        });
    }
}

public sealed partial class Documentation
{
    T UI<T>(string field) where T : class => window.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(window) as T ?? throw new Exception("Missing control " + field);
    static IEnumerable<DependencyObject> Tree(DependencyObject node)
    {
        yield return node;
        foreach (var o in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach (var child in Tree(o))
                yield return child;
    }
    string Label(Button b)
    {
        if (b.Content is string s)
            return s;
        return string.Join(" ", Tree(b).OfType<TextBlock>().Select(t => t.Text));
    }
    void Click(string label)
    {
        var button = Tree(window).OfType<Button>().FirstOrDefault(b => Label(b).Trim() == label);
        if (button == null)
            throw new Exception("Button " + label + " missing; available: " + string.Join(" | ", Tree(window).OfType<Button>().Select(Label)));
        Press(button);
    }
    void Press(Button b)
    {
        Check(b.IsEnabled, "enabled button " + Label(b));
        b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));
    }
    static string Prop(object o, string name) => Convert.ToString(o?.GetType().GetProperty(name)?.GetValue(o));
    void Actions(string which)
    {
        if (which == "VoltageDropCalculation" && phase++ == 0)
        {
            var i = UI<Dictionary<string, TextBox>>("inputs");
            var o = UI<Dictionary<string, TextBlock>>("outputs");
            i["power"].Text = "10";
            i["length"].Text = "20";
            i["section"].Text = "4";
            i["cu400"].Text = "80";
            double read(string k) => double.Parse(o[k].Text.Replace(',', '.'), CultureInfo.InvariantCulture);
            Check(Math.Abs(read("loadMoment") - 200) < 0.001, "10 x 20 = " + o["loadMoment"].Text);
            Check(Math.Abs(read("cu400Drop") - .625) < .011, "Cu400 200/(80 x 4) = " + o["cu400Drop"].Text);
            i["length"].Text = "-1";
            Log("VALIDATION " + UI<TextBlock>("statusText").Text);
            Check(i["length"].ToolTip != null, "length validation applied");
            End("PASS");
        }
        if (which == "Tep" && phase == 0)
        {
            var sources = UI<Dictionary<string, ComboBox>>("_documents");
            foreach (var pair in sources)
            {
                string mark = (pair.Key == "Стилобат") ? "СТЛБ" : (pair.Key == "Зоны" ? "Б2" : pair.Key);
                var opt = pair.Value.Items.Cast<object>().FirstOrDefault(x => Prop(x, "Name").IndexOf(mark, StringComparison.OrdinalIgnoreCase) >= 0);
                Check(opt != null, "real linked source " + pair.Key + " (" + mark + ")");
                pair.Value.SelectedItem = opt;
                Log("SOURCE " + pair.Key + " " + Prop(opt, "Name"));
            }
            UI<TextBox>("_template").Text = Path.Combine(inputs, "Tep", "tep-input.xlsx");
            Click("Прочитать модели");
            var rooms = UI<DataGrid>("_rooms").Items.Count;
            var areas = UI<DataGrid>("_areas").Items.Count;
            Log("COLLECTION rooms " + rooms + " areas " + areas);
            Check(rooms > 0 && areas > 0, "source model produced rows " + rooms + " rooms and " + areas + " areas");
            Click("Рассчитать");
            Check(UI<DataGrid>("_results").Items.Count > 0, "calculated indicators " + UI<DataGrid>("_results").Items.Count);
            Log("TEP " + UI<TextBlock>("_status").Text);
            phase = 1;
            StartDialogWorker("tep");
            Click("Экспорт Excel");
            return;
        }
        if (which == "Tep" && phase >= 1 && File.Exists(ExportPath()))
        {
            using (var zip = ZipFile.OpenRead(ExportPath()))
            using (var stream = zip.GetEntry("xl/workbook.xml").Open())
            {
                var sheets = XDocument.Load(stream).Descendants().Where(v => v.Name.LocalName == "sheet").Select(v => (string)v.Attribute("name")).ToArray();
                Log("EXPORTED " + ExportPath() + " " + string.Join(" | ", sheets));
                Check(sheets.Contains("Расчёт ТЭП") && sheets.Contains("Связи расчёта"), "real Excel export read back");
            }
            End("PASS");
            return;
        }
        if (which == "ParameterAudit")
        {
            if (phase == 0)
            {
                phase = 1;
                UI<TextBox>("pathInput").Text = Path.Combine(inputs, "ParameterAudit", "rules.csv");
                Click("Проверить таблицу");
                Log("RULES " + UI<TextBlock>("statusText").Text);
                Press(UI<Button>("runButton"));
                return;
            }
            var rows = UI<DataGrid>("resultGrid");
            if (phase == 1 && rows.Items.Count > 0)
            {
                var results = rows.Items.Cast<object>().Select(r => new { Id = Prop(r, "ElementId"), Rule = Prop(r, "RuleId"), Code = Prop(r, "IssueCode") }).ToList();
                var hits = results.Where(r => r.Rule == "QA-MISSING" && long.TryParse(r.Id, out _) && auditIds.Contains(long.Parse(r.Id))).ToList();
                Check(auditIds.All(id => hits.Any(h => h.Id == id.ToString())), "real host walls reported " + hits.Count + " first id=" + hits.FirstOrDefault()?.Id + " issue=" + hits.FirstOrDefault()?.Code);
                Log("AUDIT " + UI<TextBlock>("statusText").Text);
                End("PASS");
            }
        }
        if (which == "CollapseScheduleColumns" && phase == 0)
        {
            phase = 1;
            Log("VRS source " + UI<RadioButton>("activeViewOption").IsChecked);
            Click("Подтвердить");
        }
        if (which == "ScheduleRegister" && phase == 0)
        {
            phase = 1;
            Log("REGISTER FOOTER " + UI<TextBlock>("footerStatus").Text);
            Press(UI<Button>("runButton"));
        }
        if (which == "SheetNumbering" && phase == 0)
        {
            phase = 1;
            Click("Снять выбор");
            var grid = UI<DataGrid>("previewGrid");
            var column = (DataGridCheckBoxColumn)grid.Columns.First(c => Convert.ToString(c.Header) == "Выбрано");
            for (int i = 0; i < 3; i++)
            {
                var item = grid.Items[i];
                grid.ScrollIntoView(item, column);
                grid.UpdateLayout();
                var cb = (CheckBox)column.GetCellContent(item);
                cb.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                cb.GetBindingExpression(ToggleButton.IsCheckedProperty)?.UpdateSource();
            }
            UI<TextBox>("prefixInput").Text = "QA-UI-";
            Click("Предпросмотр");
            Log("PREVIEW " + UI<TextBlock>("statusText").Text);
            phase = 2;
            StartDialogWorker("numbers");
            Press(UI<Button>("applyButton"));
            return;
        }
        if (which == "ClashReport")
        {
            if (phase == 0)
            {
                phase = 1;
                Log("FILE DIALOG " + ClashCsv());
                StartDialogWorker("clash");
                Click("Добавить файл");
                return;
            }
            var grid = UI<DataGrid>("clashGrid");
            if (phase == 1 && grid.Items.Count == 1)
            {
                phase = 2;
                grid.SelectedIndex = 0;
                Log("CLASH " + Prop(grid.SelectedItem, "Name") + " rows=" + grid.Items.Count);
                Press(UI<Button>("selectButton"));
                return;
            }
            if (phase == 2 && UI<TextBlock>("statusText").Text.IndexOf("2", StringComparison.Ordinal) >= 0)
            {
                phase = 3;
            }
        }
    }
    void Readback(string which)
    {
        if (which == "CollapseScheduleColumns" && phase == 1 && window != null && !window.IsVisible)
        {
            var fields = Fields(vrs);
            const string empty = "Р • ИА • Вр-I ⌀3", nonzero = "Р • ИА • А500 ⌀10";
            Check(fields.ContainsKey(empty) && fields[empty] && fields.ContainsKey(nonzero) && !fields[nonzero], "empty field hidden and nonzero field visible");
            var untouched = vrsBefore.Where(k => !k.Key.StartsWith("Р • ИА") && !k.Key.StartsWith("Р • ИЗ")).ToArray();
            Check(untouched.All(x => fields[x.Key] == x.Value), "all " + untouched.Length + " unrelated fields retain visibility");
            End("PASS");
        }
        if (which == "ScheduleRegister" && phase == 1 && uidoc.ActiveView is ViewSchedule active && active.Id != template.Id && active.Name.Contains("Ведомость спецификаций"))
        {
            var table = active.GetTableData().GetSectionData(SectionType.Header);
            var rows = new List<string>();
            for (int r = table.FirstRowNumber; r <= table.LastRowNumber; r++)
            {
                var row = new List<string>();
                for (int c = table.FirstColumnNumber; c <= table.LastColumnNumber; c++)
                    row.Add(active.GetCellText(SectionType.Header, r, c));
                rows.Add(string.Join(" | ", row));
            }
            Log("REGISTER RESULT " + active.Name + " " + string.Join(" / ", rows));
            Check(rows.Count(row => row.Contains(split.Name) && sh.All(s => row.Contains(s.SheetNumber))) == 1, "one output row for two schedule segments with both sheet numbers");
            End("PASS");
        }
        if (which == "SheetNumbering" && phase >= 2)
        {
            var changed = before.Select(kv => new { Old = kv.Value, New = ((ViewSheet)doc.GetElement(new ElementId(kv.Key))).SheetNumber }).Where(x => x.New != x.Old).ToArray();
            if (changed.Length > 0)
            {
                Check(changed.Length == 3 && changed.All(c => c.New.StartsWith("QA-UI-")), "three sheet IDs changed " + string.Join(", ", changed.Select(c => c.Old + "->" + c.New)));
                End("PASS");
            }
        }
        if (which == "ClashReport" && phase >= 2)
        {
            var ids = uidoc.Selection.GetElementIds().Select(x => x.Value).OrderBy(x => x);
            if (ids.SequenceEqual(clashIds.OrderBy(x => x)))
            {
                Check(true, "two selected Revit IDs match imported report: " + string.Join(",", ids));
                End("PASS");
            }
        }
    }
}

public sealed partial class Documentation
{
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr handle, uint command);
    string ExportPath() => Path.Combine(root, "Tep-result-" + exportKey + ".xlsx");
    readonly string exportKey = Guid.NewGuid().ToString("N");
    void StartDialogWorker(string action)
    {
        IntPtr owner = new WindowInteropHelper(window).Handle;
        int pid = System.Diagnostics.Process.GetCurrentProcess().Id;
        var worker = new System.Threading.Thread(() =>
        {
            DateTime end = DateTime.UtcNow.AddSeconds(50);
            bool confirmed = false;
            while (DateTime.UtcNow < end)
            {
                try
                {
                    var choices = AutomationElement.RootElement.FindAll(TreeScope.Children, new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, pid), new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window)));
                    foreach (AutomationElement win in choices)
                    {
                        if (win.Current.ClassName != "#32770")
                            continue;
                        var handle = new IntPtr(win.Current.NativeWindowHandle);
                        bool owns = false;
                        for (int i = 0; i < 8 && handle != IntPtr.Zero; i++)
                        {
                            handle = GetWindow(handle, 4);
                            if (handle == owner)
                            {
                                owns = true;
                                break;
                            }
                        }
                        if (!owns)
                            continue;
                        var title = win.Current.Name;
                        string path = null;
                        if (action == "clash" && title == "Добавить файл коллизий")
                        {
                            path = ClashCsv();
                        }
                        else if (action == "tep" && new[] { "Save As", "Сохранение", "Сохранить как", "Сохранить как…" }.Contains(title))
                        {
                            path = ExportPath();
                            if (File.Exists(path))
                                return;
                        }
                        else if (action == "numbers" && title == (confirmed ? "Нумерация листов" : "Подтверждение нумерации листов"))
                        {
                            var text = string.Join(" ", win.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>().Select(x => x.Current.Name));
                            if (!confirmed && (!text.Contains("Применить изменений номеров листов: 3") || !text.Contains("QA-UI-")))
                                continue;
                            if (confirmed && !text.Contains("Изменено номеров листов: 3"))
                                continue;
                            var ok = win.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button), new PropertyCondition(AutomationElement.AutomationIdProperty, "1")));
                            if (ok == null)
                                continue;
                            ((InvokePattern)ok.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                            Log("NUMBERING native confirmation " + title);
                            if (confirmed)
                                return;
                            confirmed = true;
                            continue;
                        }
                        else
                            continue;
                        var combo = win.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "1148"));
                        var edit = combo?.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
                        if (edit == null && combo?.Current.ControlType == ControlType.Edit)
                            edit = combo;
                        var button = win.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button), new PropertyCondition(AutomationElement.AutomationIdProperty, "1")));
                        if (edit == null || button == null)
                            continue;
                        var value = (ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern);
                        value.SetValue(path);
                        if (value.Current.Value != path)
                            continue;
                        ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                        Log("NATIVE file dialog " + title + " " + path);
                        return;
                    }
                }
                catch (ElementNotAvailableException) { }
                catch (System.Runtime.InteropServices.COMException) { }
                catch (InvalidOperationException) { }
                System.Threading.Thread.Sleep(300);
            }
            Log("Native product dialog awaits manual input for " + action);
        });
        worker.IsBackground = true;
        worker.SetApartmentState(System.Threading.ApartmentState.MTA);
        worker.Start();
    }
}
