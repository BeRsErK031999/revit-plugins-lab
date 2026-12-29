using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.App.Modules.Acoustics;

internal sealed partial class AcousticWindow : TrueBimWindow
{
    private readonly Func<Library, Action<string>, Layout> scan;
    private readonly Func<Study, List<Assessment>, Action<string>, string> create;
    private Layout layout = new();
    private Study S => layout.Study;
    private Study? saved;
    private Study Data => saved ?? S;
    private readonly List<DataGrid> editors = new();
    private readonly ComboBox scope = Box(), from = Box(), to = Box(), criterion = Box();
    private readonly TabControl tabs = new();
    private readonly Grid workspace = new();
    private readonly Grid body = new();
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(3, 5, 3, 5), VerticalAlignment = VerticalAlignment.Center, Foreground = TrueBimBrushes.TextSecondary };
    private readonly Button stop = new() { Content = "Прервать", Visibility = Visibility.Collapsed, Margin = new Thickness(6), Padding = new Thickness(14, 6, 14, 6) };
    private readonly ProgressBar busy = new() { Height = 4, IsIndeterminate = true, Visibility = Visibility.Hidden };
    private bool running, aborted, dirty, stale = true;
    private DateTime last;
    private List<Assessment> output = new();
    private DataGrid results = null!, pairs = null!;
    private TabItem outputTab = null!, casesTab = null!;
    private readonly WrapPanel actions = new();
    private readonly string octaves = "Октавы 63, 125, 250, 500, 1000, 2000, 4000, 8000 Гц. Значения через пробел, дробная часть через точку или запятую.";
    private readonly string thirds = "16 полос от 100 до 3150 Гц через пробел. Укажите протокол всей конструкции или толщину основного слоя, ρ и K для однородной стены или плиты.";

    public AcousticWindow(Func<Library, Action<string>, Layout> scan, Func<Study, List<Assessment>, Action<string>, string> create)
    {
        this.scan = scan; this.create = create;
        Title = "TrueBIM · Звукоизоляция";
        Width = Math.Min(1490, SystemParameters.WorkArea.Width * .96);
        Height = Math.Min(920, SystemParameters.WorkArea.Height * .94);
        MinWidth = Math.Min(940, Width); MinHeight = Math.Min(610, Height);
        Language = XmlLanguage.GetLanguage("ru-RU");
        scope.ItemsSource = new[] { "Два помещения", "Источник и соседи", "Всё здание" };
        scope.SelectedIndex = 0;
        scope.SelectionChanged += (_, _) => UpdateScope();
        foreach (var c in new[] { from, to }) { c.DisplayMemberPath = nameof(Zone.Label); c.IsTextSearchEnabled = true; }
        BuildShellLayout();
        Closing += (_, e) =>
        {
            if (running) { e.Cancel = true; aborted = true; }
            else if (!CommitTables() || (dirty && !Allow("Закрыть без сохранения изменений в расчёте?"))) e.Cancel = true;
        };
        Refresh();
        message.Text = "Чтение модели и расчёт не изменяют проект. Цветовые планы создаются отдельно.";
    }

    private Button Btn(string label, Action action, TrueBimIcon icon, bool main = false)
    {
        RoutedEventHandler handler = (_, _) => Run(action);
        var b = main ? TrueBimUi.CreatePrimaryButton(label, icon, handler) :
            TrueBimUi.CreateSecondaryButton(label, icon, handler, true, 67);
        b.Margin = new Thickness(3, 4, 3, 4); b.VerticalAlignment = VerticalAlignment.Bottom;
        System.Windows.Automation.AutomationProperties.SetName(b, label);
        return b;
    }
    private void Run(Action action)
    {
        if (running) return;
        try
        {
            if (!CommitTables()) return;
            running = true; aborted = false; last = DateTime.MinValue;
            workspace.IsEnabled = body.IsEnabled = actions.IsEnabled = false;
            action();
        }
        catch (OperationCanceledException) { message.Text = "Действие отменено."; }
        catch (Exception ex) { message.Text = ex.Message; MessageBox.Show(this, ex.Message, "Звукоизоляция", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally
        {
            running = false;
            workspace.IsEnabled = body.IsEnabled = actions.IsEnabled = true;
            busy.Visibility = Visibility.Hidden; stop.Visibility = Visibility.Collapsed;
            UpdateActions();
        }
    }
    private void Tick(string text)
    {
        if ((DateTime.UtcNow - last).TotalMilliseconds < 120) return;
        if (running) busy.Visibility = stop.Visibility = Visibility.Visible;
        last = DateTime.UtcNow; message.Text = text;
        Dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
        if (aborted) throw new OperationCanceledException();
    }
    private void Changed()
    {
        stale = true;
        if (output.Count > 0)
        {
            output = new(); results.ItemsSource = null;
            message.Text = "Данные изменились. Пересчитайте перед выдачей.";
        }
        UpdateActions();
    }
    private void InvalidateInputs(object? row = null)
    {
        dirty = true;
        if (row is PathCase p) p.Verified = false;
        else foreach (var pair in Data.Pairs) pair.Verified = false;
        Changed();
    }
    private void UpdateScope()
    {
        from.IsEnabled = scope.SelectedIndex < 2;
        to.IsEnabled = scope.SelectedIndex == 0;
    }
    private DataGrid Table<T>(IEnumerable<T> rows, bool edit, bool add, params (string Prop, string Label, int Size)[] columns)
    {
        var g = new DataGrid
        {
            Style = TrueBimStyles.CreateDataGridStyle(),
            AutoGenerateColumns = false,
            IsReadOnly = !edit,
            CanUserAddRows = add,
            CanUserDeleteRows = add,
            EnableRowVirtualization = true,
            EnableColumnVirtualization = true,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            SelectionMode = DataGridSelectionMode.Extended,
            FrozenColumnCount = 0,
            Margin = new Thickness(3),
            ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        foreach (var (name, label, width) in columns)
        {
            var prop = typeof(T).GetProperty(name);
            bool read = !edit || prop?.CanWrite != true || name == "Key" || name == "Id" || (typeof(T) == typeof(PathCase) && name is "From" or "To" or "Element" or "Layers" or "Warning");
            var binding = new Binding(name)
            {
                Mode = read ? BindingMode.OneWay : BindingMode.TwoWay,
                ValidatesOnExceptions = true,
                ConverterCulture = CultureInfo.GetCultureInfo("ru-RU"),
                UpdateSourceTrigger = UpdateSourceTrigger.LostFocus
            };
            DataGridColumn column;
            if (prop?.PropertyType == typeof(bool)) column = new DataGridCheckBoxColumn { Binding = binding };
            else if (!read && name is "Zone" or "Pair" or "Device" or "Material" or "Criterion" or "Where")
            {
                var c = new DataGridComboBoxColumn();
                if (name == "Zone")
                {
                    c.DisplayMemberPath = nameof(Zone.Label);
                    c.SelectedValuePath = nameof(Zone.Key);
                    c.SelectedValueBinding = binding;
                }
                else c.SelectedItemBinding = binding;
                void Fill()
                {
                    c.ItemsSource = name switch
                    {
                        "Zone" => Data.Rooms,
                        "Pair" => Data.Pairs.Select(p => p.Key).ToList(),
                        "Device" => Data.Library.Devices.Select(x => x.Model).ToList(),
                        "Material" => Data.Library.Materials.Select(x => x.Name).ToList(),
                        "Criterion" => Data.Library.Criteria.Select(x => x.Name).ToList(),
                        _ => new List<string> { "Стена", "Перекрытие" }
                    };
                }
                Fill(); g.IsVisibleChanged += (_, _) => { if (g.IsVisible) Fill(); };
                column = c;
            }
            else
            {
                var type = prop == null ? null : Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
                bool numeric = type == typeof(double) || type == typeof(int);
                if (type == typeof(double))
                {
                    binding.StringFormat = read ? "0.##" : "0.###";
                }
                if (!edit) binding.TargetNullValue = "—";
                var text = type == typeof(double) && !read ? new NumberColumn(name) : new DataGridTextColumn();
                var appearance = CellText(numeric);
                if (typeof(T) == typeof(PathCase) && name == "Key")
                {
                    text.ClipboardContentBinding = binding;
                    binding = new Binding { Mode = BindingMode.OneWay, Converter = new PairLabel(roomNames) };
                    appearance.Setters.Add(new Setter(ToolTipProperty, new Binding("Key")));
                    text.Header = "Помещения  ·  элемент";
                }
                text.Binding = binding;
                text.ElementStyle = appearance;
                column = text;
                if (numeric)
                {
                    var header = new Style(typeof(DataGridColumnHeader), g.ColumnHeaderStyle);
                    header.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Right));
                    column.HeaderStyle = header;
                }
            }
            column.Header ??= label; column.Width = width; column.IsReadOnly = read; column.SortMemberPath = name;
            g.Columns.Add(column);
        }
        // Each editor has its own view. Filtering "Пути" must not hide rows on "Проверка".
        g.ItemsSource = edit ? new ListCollectionView((System.Collections.IList)rows) : rows;
        g.FrozenColumnCount = 1;
        g.ColumnHeaderHeight = 32;
        g.RowHeight = 36;
        g.MinColumnWidth = 48;
        g.Margin = new Thickness(0);
        g.AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(248, 250, 253));
        if (edit)
        {
            editors.Add(g);
            g.CellEditEnding += (_, e) =>
            {
                if (e.EditAction != DataGridEditAction.Commit) return;
                dirty = true;
                if (e.Column.SortMemberPath == nameof(PathCase.Verified)) Changed();
                else InvalidateInputs(e.Row.Item);
            };
            if (add)
            {
                System.Windows.Input.CommandManager.AddPreviewExecutedHandler(g, (_, e) =>
                {
                    if (e.Command != DataGrid.DeleteCommand) return;
                    int count = g.SelectedItems.Cast<object>().Count(i => i != CollectionView.NewItemPlaceholder);
                    if (count > 0 && !Allow($"Удалить выбранные строки ({count})? Назначения по удалённым кодам потребуется проверить заново.")) e.Handled = true;
                    else if (count > 0) InvalidateInputs();
                });
            }
        }
        return g;
    }

    private void Refresh()
    {
        Changed();
        editors.Clear();
        pageSearch.Clear();
        pageTables.Clear();
        tabs.Items.Clear();
        selectedResult = null;
        from.ItemsSource = to.ItemsSource = Data.Rooms;
        from.SelectedIndex = 0; to.SelectedIndex = 1; UpdateScope();
        criterion.ItemsSource = Data.Library.Criteria; criterion.DisplayMemberPath = "Name"; criterion.SelectedIndex = -1;
        var a = Data.Library;
        var grid = Table(Data.Rooms, true, false, ("Key", "ID", 145), ("Name", "Помещение", 245), ("Level", "Этаж", 145),
            ("Volume", "V, м³", 112), ("Area", "S, м²", 100), ("Height", "Высота, м", 100), ("Base", "Низ, м", 95), ("Info", "Проверка", 390));
        Page("Помещения", "Включены последние стадии каждого документа. Сопоставьте идентификаторы связей в журнале. Объём можно заменить значением из таблицы воздухообменов.", grid);
        pairs = Table(Data.Pairs, true, false, ("Key", "Ключ пары", 228), ("Material", "Конструкция", 175), ("Criterion", "Критерий", 210),
            ("Area", "S, м²", 88), ("Thickness", "Слой, мм", 96), ("Distance", "r₁, м", 75), ("ReceiverDistance", "r₂, м", 75),
            ("SourceB", "B₁ 1 кГц", 95), ("ReceiverB", "B₂ 1 кГц", 95), ("Kind", "Вид", 130), ("Element", "Элемент", 310),
            ("Layers", "Слои, мм", 420), ("Warning", "Что проверить", 550));
        casesTab = Page("Пары", "Площадь брутто, толщина основного слоя. Проверьте r₁ от источника до ограждения и r₂ до рабочего места. Изначально r₁ равен высоте или половине стороны равновеликого квадрата, r₂ = 1 м. Пустые B₁ и B₂ дают V₁/20 и V₂/10.", pairs);
        Page("Заполнения", "Для дверей, окон, витражей и проходок в разделяющем элементе задайте площадь и протокол. Для обратного направления нужна отдельная строка. Проекции на края плиты сюда не включайте.",
            Table(Data.Inserts, true, true, ("Pair", "Ключ пары", 225), ("Id", "ID", 120), ("Kind", "Вид", 155), ("Area", "S, м²", 100), ("Material", "Заполнение", 200), ("Notes", "Основание", 410)));
        Page("Источники", "Добавляйте строки для оборудования вручную или назначайте карточку найденным экземплярам. Включённый источник учитывается во всех парах своей комнаты. Для каналов используйте вклад в точке и отключите дублирующий источник.",
            Table(Data.Sources, true, true, ("On", "Вкл.", 56), ("Zone", "Помещение", 230), ("Name", "Источник", 250), ("Device", "Карточка", 238),
                ("Count", "Кол-во", 80), ("Percent", "Время, %", 96), ("Distance", "r, м", 76), ("Correction", "± дБ", 75), ("Id", "ID", 135)));
        Page("Пути", "R′ включает заполнения и стыки. Вместо него можно задать обходной R и пути l/K/материал i/мм i/материал j/мм j через «;». Структурный шум, каналы и фон вводят как L в точке либо опорный L / потери пути. " + octaves,
            Table(Data.Pairs, true, false, ("Key", "Ключ пары", 228), ("EffectiveR", "Итоговый R′", 235), ("Junctions", "Стыки", 330),
                ("FlankR", "Доп. обходной R", 234), ("Structural", "Структурный L", 232), ("Duct", "Каналы L", 226), ("Other", "Фон L", 220), ("Maximum", "LАmax, дБА", 112)));
        Page("Проверка", "Для aWm введите три ускорения на рабочем месте. Скорость по XYZ даёт только верхнюю оценку. Ln задаётся в 16 полосах. Отметка «Проверено» означает, что геометрия, режимы, отсутствие пустых путей и исключения обоснованы для этой пары. Запишите основание.",
            Table(Data.Pairs, true, false, ("Key", "Ключ пары", 228), ("Wm", "aWm XYZ, мм/с²", 176), ("Speed", "v XYZ, мм/с", 155),
                ("VibrationLoss", "Ослабл., дБ", 114), ("NoVibration", "Без вибр.", 99), ("Impact", "Ln, дБ", 260), ("NoImpact", "Без Ln", 80),
                ("Basis", "Основание", 310), ("Verified", "Проверено", 111)));
        Page("Оборудование", "Звуковая мощность Lw без коррекции A. Одно число LwA даёт только оценку. «Поиск» — часть марки для подстановки при чтении. " + octaves,
            Table(a.Devices, true, true, ("Model", "Производитель и модель", 226), ("Match", "Поиск", 151), ("Power", "Lw, дБ", 350),
                ("TotalA", "LwA, дБА", 100), ("Analogue", "Аналог", 78), ("Reference", "Паспорт и режим", 410)));
        Page("Конструкции", thirds, Table(a.Materials, true, true, ("Name", "Код", 178), ("Match", "Поиск", 136), ("Density", "ρ, кг/м³", 95),
            ("K", "K", 70), ("Spectrum", "R, дБ", 305), ("Impact", "Ln, дБ", 279), ("Analogue", "Аналог", 83), ("Reference", "Источник", 364)));
        Page("Нормы", "Задавайте конечные пределы с учётом времени суток и поправок. Контролируйте применимость к назначению помещения. " + octaves,
            Table(a.Criteria, true, true, ("Name", "Назначение", 214), ("Limits", "Пределы, дБ", 244), ("Equivalent", "LA, дБА", 95), ("Peak", "Max, дБА", 95),
                ("MinRw", "Мин. Rw", 95), ("MaxLn", "Макс. Lnw", 105), ("MaxWm", "Wm, дБ", 90), ("Basis", "Обоснование", 440)));
        Page("Защита", "Для подбора по октавам нужен эффект на весь рассматриваемый путь. Улучшение индекса не применяется автоматически во всех полосах. " + octaves,
            Table(a.Solutions, true, true, ("Name", "Система и материал", 226), ("Where", "Элемент", 154), ("Mm", "мм", 72), ("GainRw", "ΔRw, дБ", 99),
                ("DropLn", "ΔLnw, дБ", 106), ("GainBands", "ΔR′, дБ", 285), ("Reference", "Условия и источник", 410)));
        Page("Журнал", "Проверьте источники, пропуски и стадии. Анализ не меняет параметры помещений и семейств.",
            new TextBox { IsReadOnly = true, Text = string.Join(Environment.NewLine, Data.ModelIssues.Concat(Data.Notes)), TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        BuildOutput();
        BuildNavigation();
        tabs.SelectedIndex = 0;
        UpdateActions();
    }

    private bool Allow(string text) => MessageBox.Show(this, text, "Звукоизоляция", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    private bool Replace() => !dirty || Allow("Заменить текущий набор? Несохранённые изменения будут потеряны.");
    private void Scan()
    {
        if (Data.Rooms.Count != 0 && !Allow("Прочитать модель заново? Текущие помещения, источники и пары будут заменены. Справочники сохранятся.")) return;
        Tick("Чтение модели и связей");
        var fresh = scan(Data.Library, Tick);
        layout = fresh; saved = null; Refresh();
        message.Text = $"Помещений {S.Rooms.Count} · без площади {layout.ZeroAreaRooms} · источников {S.Sources.Count} · замечаний {S.ModelIssues.Count}. " +
            (layout.ZeroAreaRooms > 0 ? "Проверьте границы и связи в журнале." : "Выберите помещения и нажмите «Найти пары».");
    }
    private void Find()
    {
        if (saved != null) throw new FormatException("В сохранённой копии доступны уже найденные пары. Для нового поиска прочитайте модель.");
        if (S.Rooms.Count < 2) throw new FormatException("Нужно прочитать модель минимум с двумя помещениями.");
        var x = scope.SelectedIndex < 2 ? from.SelectedItem as Zone : null;
        var y = scope.SelectedIndex == 0 ? to.SelectedItem as Zone : null;
        if ((scope.SelectedIndex < 2 && x == null) || (scope.SelectedIndex == 0 && (y == null || x == y))) throw new FormatException("Выберите разные помещения.");
        if (S.Pairs.Count > 0 && !Allow("Заменить список пар, пути и заполнения? Справочники и источники сохранятся.")) return;
        var backup = S.Pairs; var inserts = S.Inserts;
        S.Pairs = new(); S.Inserts = new();
        try { layout.Build(x?.Key, y?.Key, Tick); }
        catch { S.Pairs = backup; S.Inserts = inserts; throw; }
        string selected = (criterion.SelectedItem as Criterion)?.Name ?? "";
        foreach (var p in S.Pairs) p.Criterion = selected;
        int choice = scope.SelectedIndex;
        dirty = true;
        Refresh();
        criterion.SelectedItem = Data.Library.Criteria.FirstOrDefault(x => x.Name == selected);
        scope.SelectedIndex = choice; if (x != null) from.SelectedItem = x; if (y != null) to.SelectedItem = y;
        if (S.Pairs.Count > 0) tabs.SelectedItem = casesTab;
        message.Text = S.Pairs.Count == 0 ? Layout.NoMatch(x, y) :
            $"Найдено направленных пар {S.Pairs.Count}. Проверьте границы, заполнения и данные источников.";
    }
    private void Calculate()
    {
        if (Data.Pairs.Count == 0) throw new FormatException("Сначала найдите пары.");
        Tick("Проверка исходных данных");
        output = AssessmentEngine.Run(Data, Data.Pairs, Tick); stale = false;
        ShowResults();
        message.Text = $"Пар {output.Count}  ·  соответствуют {output.Count(r => r.Verdict == Verdict.Pass)}  ·  превышение {output.Count(r => r.Verdict == Verdict.Exceeded)}  ·  уточнить {output.Count(r => r.Verdict == Verdict.Review)}";
    }
    private void RequireResult()
    {
        if (stale || output.Count == 0) throw new FormatException("Нужен актуальный расчёт. Нажмите «Пересчитать».");
    }
    private void Export(string ext)
    {
        RequireResult();
        var dialog = new SaveFileDialog { FileName = "Звукоизоляция_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "." + ext, Filter = $"{ext.ToUpperInvariant()}|*.{ext}", AddExtension = true };
        if (dialog.ShowDialog(this) != true) return;
        if (!Path.GetExtension(dialog.FileName).Equals("." + ext, StringComparison.OrdinalIgnoreCase)) throw new FormatException("Проверьте расширение файла.");
        Reports.Save(dialog.FileName, Data.Project, output, Tick); message.Text = "Сохранено · " + dialog.FileName;
    }
    private void Draw()
    {
        RequireResult();
        if (saved != null) throw new FormatException("Планы доступны только по текущей модели. Для примеров и сохранённых копий запись исключена.");
        if (!Allow($"Создать отдельные планы и цветовые области для {output.Select(x => x.Pair.To).Distinct().Count()} помещений? Цвет определяется худшим результатом. Для уровней без совпадения будет создана чертёжная схема. Все изменения можно отменить одним действием.")) return;
        string created = create(Data, output, Tick);
        message.Text = "Созданы виды · " + created.Replace(Environment.NewLine, ", ");
    }
    private Study? LoadFile()
    {
        var d = new OpenFileDialog { Filter = "Расчёт TrueBIM (*.json)|*.json" };
        return d.ShowDialog(this) == true ? Study.Load(File.ReadAllText(d.FileName)) : null;
    }
    private void Import()
    {
        var incoming = LoadFile();
        if (incoming == null || !Allow("Заменить справочники данными из файла? Назначения по совпадающим кодам сохранятся. Перепроверьте исходные данные.")) return;
        dirty = true;
        Data.Library = incoming.Library;
        foreach (var p in Data.Pairs) p.Verified = false;
        Refresh(); message.Text = "Справочники загружены. Проверьте назначения и пересчитайте.";
    }
    private void Open()
    {
        if (!Replace()) return;
        var incoming = LoadFile(); if (incoming == null) return;
        dirty = false; saved = incoming; Refresh(); message.Text = "Копия расчёта · " + Data.Project + ". Исходная геометрия не обновляется. Цветовые планы отключены.";
    }
    private void Save()
    {
        Data.Library.Validate();
        var d = new SaveFileDialog { Filter = "Расчёт TrueBIM (*.json)|*.json", FileName = "Звукоизоляция_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".json" };
        if (d.ShowDialog(this) == true)
        {
            string json = Data.ToJson(); Study.Load(json); File.WriteAllText(d.FileName, json); dirty = false; message.Text = "Сохранены данные и справочники · " + d.FileName;
        }
    }
    private void Demo()
    {
        if (!Replace()) return;
        dirty = false; saved = Example.Create(); Refresh(); Calculate();
    }
}
