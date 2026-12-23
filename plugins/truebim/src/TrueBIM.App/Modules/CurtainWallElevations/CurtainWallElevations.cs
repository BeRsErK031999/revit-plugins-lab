using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TrueBIM.App.Services;
using TrueBIM.App.Services.Logging;
using WpfBinding = System.Windows.Data.Binding;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using Control = System.Windows.Controls.Control;
using Button = System.Windows.Controls.Button;

namespace TrueBIM.App.Modules.CurtainWallElevations;

internal sealed class CurtainWindow : Window
{
    private readonly IReadOnlyList<CurtainRow> _rows;
    private readonly Button _level = new() { MinWidth = 180, MaxWidth = 300 };
    private HashSet<long>? _chosenLevels;
    private readonly CheckBox _doors = new() { Content = "Размеры дверей в свету", Margin = new Thickness(0, 5, 10, 0),
        ToolTip = "По подтверждённым примерам прохода при 90°. Выбор образцов после подтверждения окна." };
    private readonly TextBox _search = new() { MinWidth = 160 };
    private readonly Button _wallType = new() { MinWidth = 220, MaxWidth = 340, Content = "Все типоразмеры" };
    private HashSet<long>? _chosenTypes;
    private readonly CurtainPreferences _preferences;
    private readonly string? _preferencesPath;
    private readonly CheckBox _onlyMarked = new() { Content = "Только с маркой", Margin = new Thickness(6, 8, 0, 0) };
    private readonly CheckBox _onlyNew = new() { Content = "Только доступные", Margin = new Thickness(6, 8, 0, 0) };
    private readonly CheckBox _update = new() { Content = "Обновить существующие виды", Margin = new Thickness(0, 5, 10, 0) };
    private readonly CheckBox _opening = new() { Content = "Расчётный контур проёма", Margin = new Thickness(0, 5, 10, 0) };
    private readonly TextBox _left = new() { Text = "65", Width = 60 };
    private readonly TextBox _right = new() { Text = "65", Width = 60 };
    private readonly TextBox _top = new() { Text = "75", Width = 60 };
    private readonly TextBox _bottom = new() { Text = "150", Width = 60 };
    private readonly ComboBox _type = new() { MinWidth = 190 };
    private readonly ComboBox _dimType = new() { MinWidth = 180, MaxWidth = 240 };
    private readonly ComboBox _textType = new() { MinWidth = 180, MaxWidth = 240 };
    private readonly ComboBox _folderParameter = new() { MinWidth = 220, MaxWidth = 340 };
    private readonly TextBox _folderValue = new() { MinWidth = 160, MaxLength = 200, Text = "Витражи" };
    private readonly ComboBox _scale = new() { Width = 70, ItemsSource = new[] { 20, 25, 50, 100 }, SelectedIndex = 2 };
    private readonly ComboBox _side = new() { Width = 140, ItemsSource = new[] { "Снаружи", "Изнутри" }, SelectedIndex = 0 };
    private readonly TextBox _margin = new() { Text = "600", Width = 75 };
    private readonly DataGrid _grid = new() { AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false };
    private readonly ICollectionView _filtered;
    private int _visibleCount;
    private bool _batchSelection;
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _create = new() { Content = "Создать виды", MinWidth = 130, IsDefault = true };

    public CurtainWindow(IReadOnlyList<CurtainRow> rows, IReadOnlyList<CurtainChoice> types, IReadOnlyList<CurtainChoice> dimTypes, IReadOnlyList<CurtainChoice> textTypes, IReadOnlyList<CurtainChoice> folderParameters, string? preferencesPath, IReadOnlyList<CurtainChoice> levels)
    {
        _rows = rows;
        _preferencesPath = preferencesPath;
        _preferences = CurtainPreferences.Load(preferencesPath);
        Title = "TrueBIM — Схемы витражей";
        Width = 1160; Height = 740; MinWidth = 860; MinHeight = 580;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var main = new DockPanel { Margin = new Thickness(14) };
        Content = main;

        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        _chosenLevels = _preferences.RestoreLevels(levels.Select(l => l.Id));
        void ShowLevels() => _level.Content = _chosenLevels == null ? "Все уровни" :
            _chosenLevels.Count == 0 ? "Нет выбранных уровней" : $"Выбрано {_chosenLevels.Count} из {levels.Count}";
        ShowLevels();
        _level.Click += (_, _) => { Choose("Базовые уровни", levels, ref _chosenLevels); ShowLevels(); };
        Field(filters, "Базовые уровни", _level);
        if (_preferences.Notice != null)
            Loaded += (_, _) => System.Windows.MessageBox.Show(this, _preferences.Notice, Title);
        Field(filters, "Марка / тип / ID", _search);
        var wallTypes = new List<CurtainChoice>();
        wallTypes.AddRange(rows.GroupBy(r => r.TypeId).Select(g => new CurtainChoice(g.Key, g.First().Type)).OrderBy(x => x.Name));
        if (_preferences.TypeIds is not null)
        {
            var ids = new HashSet<long>(wallTypes.Select(x => x.Id));
            _chosenTypes = new HashSet<long>(_preferences.TypeIds.Where(ids.Contains));
        }
        ShowTypeCount();
        Field(filters, "Типоразмеры витражей", _wallType);
        _wallType.Click += (_, _) => { Choose("Типоразмеры витражей", wallTypes, ref _chosenTypes); ShowTypeCount(); };
        filters.Children.Add(_onlyMarked);
        filters.Children.Add(_onlyNew);
        DockPanel.SetDock(filters, Dock.Top); main.Children.Add(filters);

        var actions = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom); main.Children.Add(actions);
        var buttons = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        buttons.Children.Add(_create);
        buttons.Children.Add(new Button { Content = "Отмена", IsCancel = true, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) });
        DockPanel.SetDock(buttons, Dock.Right); actions.Children.Add(buttons); actions.Children.Add(_count);

        var settings = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        _type.ItemsSource = types; _type.SelectedIndex = 0;
        Field(settings, "Тип разреза", _type); Field(settings, "Масштаб 1:", _scale);
        Field(settings, "Сторона", _side);
        var advanced = new Expander { Header = "Доп. настройки вида", Margin = new Thickness(0, 8, 0, 0) };
        var advancedFields = new WrapPanel();
        Field(advancedFields, "Запас обрезки вида, мм", _margin);
        _margin.ToolTip = "Расстояние от геометрии до границы вида; не монтажный зазор.";
        _folderParameter.ItemsSource = folderParameters; _folderParameter.SelectedIndex = 0;
        RestoreChoice(_folderParameter, _preferences.FolderParameter);
        _folderValue.Text = _preferences.FolderValue ?? "Витражи";
        Field(advancedFields, "Параметр группировки видов", _folderParameter);
        Field(advancedFields, "Значение группы", _folderValue);
        _folderParameter.ToolTip = "Выберите существующий текстовый параметр разреза, по которому настроен диспетчер проекта. Если не выбрано, параметры видов не меняются.";
        _folderValue.ToolTip = "Например, Витражи. Применяется и при обновлении, если выбран параметр.";
        void FolderState() => _folderValue.IsEnabled = (_folderParameter.SelectedItem as CurtainChoice)?.Id > 0;
        _folderParameter.SelectionChanged += (_, _) => FolderState(); FolderState();
        advanced.Content = advancedFields; settings.Children.Add(advanced);
        DockPanel.SetDock(settings, Dock.Bottom); main.Children.Add(settings);

        var format = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        format.Children.Add(_update); format.Children.Add(_opening); format.Children.Add(_doors);
        _doors.IsChecked = _preferences.Doors;
        _left.ToolTip = _right.ToolTip = "Сторона относительно вида. Зазоры применяются ко всей выборке.";
        Field(format, "Слева, мм", _left); Field(format, "Справа, мм", _right);
        Field(format, "Сверху, мм", _top); Field(format, "Снизу, мм", _bottom);
        void GapState() { foreach (var box in new[] { _left, _right, _top, _bottom }) box.IsEnabled = _opening.IsChecked == true; }
        _opening.Checked += (_, _) => GapState(); _opening.Unchecked += (_, _) => GapState(); GapState();
        DockPanel.SetDock(format, Dock.Bottom); main.Children.Add(format);

        var styles = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        _dimType.ItemsSource = dimTypes; _dimType.SelectedIndex = 0;
        _textType.ItemsSource = textTypes; _textType.SelectedIndex = 0;
        RestoreChoice(_type, _preferences.SectionType);
        RestoreChoice(_dimType, _preferences.DimensionType);
        RestoreChoice(_textType, _preferences.TextType);
        if (new[] { 20, 25, 50, 100 }.Contains(_preferences.Scale)) _scale.SelectedItem = _preferences.Scale;
        _side.SelectedIndex = _preferences.Outside ? 0 : 1;
        _onlyMarked.IsChecked = _preferences.OnlyMarked; _onlyNew.IsChecked = _preferences.OnlyAvailable;
        _opening.IsChecked = _preferences.Opening;
        _left.Text = _preferences.Left.ToString(CultureInfo.CurrentCulture); _right.Text = _preferences.Right.ToString(CultureInfo.CurrentCulture);
        _top.Text = _preferences.Top.ToString(CultureInfo.CurrentCulture); _bottom.Text = _preferences.Bottom.ToString(CultureInfo.CurrentCulture);
        _margin.Text = _preferences.Margin.ToString(CultureInfo.CurrentCulture);
        Field(styles, "Тип линейного размера", _dimType); Field(styles, "Тип текста марки", _textType);
        DockPanel.SetDock(styles, Dock.Bottom); main.Children.Add(styles);

        var selection = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var all = new Button { Content = "Выбрать видимые" };
        var none = new Button { Content = "Снять весь выбор", Margin = new Thickness(8, 0, 0, 0) };
        selection.Children.Add(all); selection.Children.Add(none);
        DockPanel.SetDock(selection, Dock.Top); main.Children.Add(selection);

        var style = new System.Windows.Style(typeof(CheckBox));
        style.Setters.Add(new Setter(IsEnabledProperty, new WpfBinding(nameof(CurtainRow.CanCreate))));
        _grid.Columns.Add(new DataGridCheckBoxColumn
        {
            Header = "Выбор", Binding = new WpfBinding(nameof(CurtainRow.Selected)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            ElementStyle = style, EditingElementStyle = style, Width = 65
        });
        Column("Марка", nameof(CurtainRow.Mark), 100);
        Column("Уровень", nameof(CurtainRow.Level), 175);
        Column("Тип", nameof(CurtainRow.Type), 190);
        Column("Габариты, мм (прибл.)", nameof(CurtainRow.Size), 155);
        Column("ID", nameof(CurtainRow.Id), 95);
        Column("Состояние", nameof(CurtainRow.Status), 310);
        _filtered = CollectionViewSource.GetDefaultView(rows);
        _filtered.Filter = x => x is CurtainRow row && CurtainRules.Visible(row, _chosenLevels, _chosenTypes,
            _search.Text, UpdateExisting, _onlyNew.IsChecked == true, _onlyMarked.IsChecked == true);
        _grid.ItemsSource = _filtered; main.Children.Add(_grid);
        _search.TextChanged += (_, _) => Refresh();
        _onlyMarked.Checked += (_, _) => Refresh();
        _onlyMarked.Unchecked += (_, _) => Refresh();
        _onlyNew.Checked += (_, _) => Refresh();
        _onlyNew.Unchecked += (_, _) => Refresh();
        _update.Checked += (_, _) => ChangeMode(); _update.Unchecked += (_, _) => ChangeMode();
        all.Click += (_, _) => { CommitGrid(); BatchSelect(() => { foreach (CurtainRow row in _filtered) row.Selected = true; }); };
        none.Click += (_, _) => { CommitGrid(); BatchSelect(() => { foreach (var row in rows) row.Selected = false; }); };
        foreach (var row in rows) row.PropertyChanged += (_, _) => { if (!_batchSelection) Count(); };
        _create.Click += (_, _) => Accept();
        _visibleCount = _filtered.Cast<CurtainRow>().Count();
        BatchSelect(() => CurtainReleaseRules.ClearHidden(_rows, _filtered.Cast<CurtainRow>()));
    }

    public IReadOnlyList<CurtainRow> SelectedRows => CurtainRules.Selected(_filtered.Cast<CurtainRow>(), UpdateExisting);
    public bool UpdateExisting => _update.IsChecked == true;
    public long? FolderParameterId => (_folderParameter.SelectedItem as CurtainChoice)?.Id is long i && i > 0 ? i : (long?)null;
    public string FolderValue => _folderValue.Text.Trim();
    public CurtainFormatOptions Format { get; private set; } = new(false, 0, 0, 0, 0);

    private void ChangeMode()
    {
        CommitGrid();
        BatchSelect(() => { foreach (var row in _rows) row.Selected = false; });
        _type.IsEnabled = !UpdateExisting; _scale.IsEnabled = !UpdateExisting; _side.IsEnabled = !UpdateExisting; _margin.IsEnabled = !UpdateExisting;
        _create.Content = UpdateExisting ? "Обновить оформление" : "Создать виды";
        Refresh();
    }
    public long SectionTypeId => ((CurtainChoice)_type.SelectedItem).Id;
    public int ViewScale => (int)_scale.SelectedItem;
    public bool Outside => _side.SelectedIndex == 0;
    public double MarginMm { get; private set; }

    private void Accept()
    {
        CommitGrid();
        Refresh();
        if (SelectedRows.Count == 0) return;
        if (FolderParameterId.HasValue && string.IsNullOrWhiteSpace(FolderValue))
        {
            System.Windows.MessageBox.Show(this, "Введите значение группы видов или выберите «Не менять».", Title);
            return;
        }
        if (CurtainReleaseRules.NeedsBatchConfirmation(SelectedRows.Count) && System.Windows.MessageBox.Show(this,
            $"Будет обработано витражей: {SelectedRows.Count}. Продолжить?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!double.TryParse(_margin.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double margin)
            || double.IsNaN(margin) || double.IsInfinity(margin) || margin < 50 || margin > 10000)
        {
            System.Windows.MessageBox.Show(this, "Введите отступ от 50 до 10000 мм.", Title);
            return;
        }
        var gaps = new double[4];
        if (_opening.IsChecked == true)
        {
            var fields = new[] { _left, _right, _top, _bottom };
            for (int i = 0; i < fields.Length; i++)
                if (!double.TryParse(fields[i].Text, NumberStyles.Float, CultureInfo.CurrentCulture, out gaps[i]) || !CurtainFormatOptions.ValidGap(gaps[i]))
                {
                    System.Windows.MessageBox.Show(this, "Зазоры должны быть от 0 до 10000 мм. Проверьте проектные значения.", Title);
                    return;
                }
        }
        long? Choice(ComboBox box) => (box.SelectedItem as CurtainChoice)?.Id is long i && i != long.MinValue ? i : (long?)null;
        Format = new CurtainFormatOptions(_opening.IsChecked == true, gaps[0], gaps[1], gaps[2], gaps[3], Choice(_dimType), Choice(_textType), _doors.IsChecked == true);
        if (UpdateExisting && System.Windows.MessageBox.Show(this, "Обновить оформление выбранных видов? Собственные размеры TrueBIM будут пересчитаны, включая ручные изменения этих размеров. Отключённые контуры и размеры дверей TrueBIM будут удалены. Зазоры общие для всех выбранных видов. При конфликте с ручными элементами вид будет пропущен.", Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        MarginMm = margin;
        double Gap(TextBox box, double fallback) => double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double v) && CurtainFormatOptions.ValidGap(v) ? v : fallback;
        _preferences.SectionType = Choice(_type); _preferences.DimensionType = Choice(_dimType); _preferences.TextType = Choice(_textType);
        _preferences.SetLevels(_chosenLevels); _preferences.Doors = Format.Doors; _preferences.TypeIds = _chosenTypes?.ToArray();
        _preferences.Scale = ViewScale; _preferences.Outside = Outside; _preferences.Margin = margin;
        _preferences.OnlyMarked = _onlyMarked.IsChecked == true; _preferences.OnlyAvailable = _onlyNew.IsChecked == true;
        _preferences.Opening = _opening.IsChecked == true;
        _preferences.FolderParameter = FolderParameterId; _preferences.FolderValue = FolderValue;
        _preferences.Left = Gap(_left, 65); _preferences.Right = Gap(_right, 65); _preferences.Top = Gap(_top, 75); _preferences.Bottom = Gap(_bottom, 150);
        DialogResult = true;
    }

    internal void SavePreferences()
    {
        if (!CurtainPreferences.Save(_preferencesPath, _preferences))
            System.Windows.MessageBox.Show("Не удалось сохранить локальные настройки. Виды всё равно будут обработаны.", Title);
    }
    private static void RestoreChoice(ComboBox box, long? id)
    {
        if (!id.HasValue) return;
        foreach (var item in box.Items.OfType<CurtainChoice>())
            if (item.Id == id.Value) { box.SelectedItem = item; return; }
    }
    private void ShowTypeCount() => _wallType.Content = _chosenTypes is null ? "Все типоразмеры" : $"Типоразмеров: {_chosenTypes.Count}";
    private void Choose(string title, IReadOnlyList<CurtainChoice> types, ref HashSet<long>? chosen)
    {
        CommitGrid();
        var dialog = new Window { Title = title, Owner = this, Width = 490, MinWidth = 420, Height = 480, MinHeight = 250, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new DockPanel { Margin = new Thickness(12) }; dialog.Content = panel;
        var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom); panel.Children.Add(actions);
        var list = new System.Windows.Controls.ListBox { SelectionMode = System.Windows.Controls.SelectionMode.Multiple, ItemsSource = types };
        var all = new Button { Content = "Все", MinWidth = 65 }; var none = new Button { Content = "Снять выбор", MinWidth = 95 };
        var ok = new Button { Content = "Применить", MinWidth = 95, IsDefault = true }; var cancel = new Button { Content = "Отмена", MinWidth = 75, IsCancel = true };
        foreach (var button in new[] { all, none, ok, cancel }) { button.Margin = new Thickness(0, 0, 6, 0); actions.Children.Add(button); }
        var count = new TextBlock { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(count, Dock.Top); panel.Children.Add(count);
        panel.Children.Add(list);
        foreach (var item in types) if (chosen == null || chosen.Contains(item.Id)) list.SelectedItems.Add(item);
        bool allMode = chosen == null;
        void Status() => count.Text = allMode ? $"Все ({types.Count})" : $"Выбрано {list.SelectedItems.Count} из {types.Count}";
        list.SelectionChanged += (_, _) => { allMode = false; Status(); };
        all.Click += (_, _) => { list.SelectAll(); allMode = true; Status(); };
        none.Click += (_, _) => { list.UnselectAll(); allMode = false; Status(); };
        ok.Click += (_, _) => dialog.DialogResult = true;
        Status();
        if (dialog.ShowDialog() != true) return;
        chosen = allMode ? null : new HashSet<long>(list.SelectedItems.Cast<CurtainChoice>().Select(x => x.Id));
        Refresh();
    }
    private void CommitGrid() { _grid.CommitEdit(DataGridEditingUnit.Cell, true); _grid.CommitEdit(DataGridEditingUnit.Row, true); }
    private void BatchSelect(Action action)
    {
        _batchSelection = true;
        try { action(); } finally { _batchSelection = false; Count(); }
    }
    private void Refresh()
    {
        CommitGrid(); _filtered.Refresh(); _visibleCount = _filtered.Cast<CurtainRow>().Count();
        BatchSelect(() => CurtainReleaseRules.ClearHidden(_rows, _filtered.Cast<CurtainRow>()));
    }
    private void Count()
    {
        int count = SelectedRows.Count;
        _count.Text = $"Выбрано: {count} · В списке: {_visibleCount}";
        _create.IsEnabled = count > 0;
    }
    private void Column(string title, string property, double width) =>
        _grid.Columns.Add(new DataGridTextColumn { Header = title, Binding = new WpfBinding(property), IsReadOnly = true, Width = width });
    private static void Field(System.Windows.Controls.Panel panel, string label, Control control)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        stack.Children.Add(new TextBlock { Text = label }); stack.Children.Add(control); panel.Children.Add(stack);
    }
}

internal sealed class CurtainReport
{
    public CurtainTotals Totals { get; } = new();
    public bool LogFailed { get; set; }
    public TimeSpan Elapsed { get; set; }
    public List<string> Lines { get; } = new();
}

internal static class CurtainService
{
    private const double MmPerFoot = 304.8;
    private static readonly Guid SchemaId = new("A4C8DC06-B28A-4C6F-B8BE-4E25088321A3");
    private const string SourceField = "SourceUniqueId";

    public static List<CurtainChoice> Levels(Document doc, IReadOnlyList<CurtainRow> rows)
    {
        var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
            .OrderBy(x => x.Elevation).ThenBy(x => x.Name)
            .Select(x => new CurtainChoice(RevitElementIds.GetValue(x.Id), x.Name)).ToList();
        var missing = RevitElementIds.GetValue(ElementId.InvalidElementId);
        if (rows.Any(r => r.LevelId == missing)) levels.Add(new CurtainChoice(missing, "Без уровня"));
        return levels;
    }

    public static IReadOnlyList<CurtainRow> Collect(Document doc, ICollection<ElementId> selected)
    {
        var existing = ReadExisting(doc);
        var selection = new HashSet<ElementId>(selected);
        return new FilteredElementCollector(doc).OfClass(typeof(Wall)).WhereElementIsNotElementType()
            .Cast<Wall>().Where(w => w.WallType.Kind == WallKind.Curtain)
            .Select(w =>
            {
                long id = RevitElementIds.GetValue(w.Id);
                ElementId levelId = w.get_Parameter(BuiltInParameter.WALL_BASE_CONSTRAINT)?.AsElementId() ?? w.LevelId;
                if (doc.GetElement(levelId) is not Level) levelId = w.LevelId;
                if (doc.GetElement(levelId) is not Level) levelId = ElementId.InvalidElementId;
                string level = doc.GetElement(levelId)?.Name ?? "Без уровня";
                string mark = w.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "";
                double width = (w.Location as LocationCurve)?.Curve.Length ?? 0;
                var bb = w.get_BoundingBox(null);
                double height = bb is null ? 0 : bb.Max.Z - bb.Min.Z;
                bool hasView = existing.ContainsKey(w.UniqueId);
                string? reason = Unsupported(w);
                string groupLabel = w.GroupId != ElementId.InvalidElementId ? " (в группе)" : "";
                if (reason is null && hasView && !ValidLinked(existing[w.UniqueId])) reason = "Несколько или несовместимые связанные виды — проверьте вручную";
                return new CurtainRow(id, w.UniqueId, mark, RevitElementIds.GetValue(levelId), level, w.WallType.Name,
                    width * MmPerFoot, height * MmPerFoot, reason ?? ((hasView ? "Готов к обновлению" : "Готов к созданию") + groupLabel), reason is null, !hasView && selection.Contains(w.Id),
                    RevitElementIds.GetValue(w.GetTypeId()), hasView);
            }).OrderBy(r => r.Level).ThenBy(r => r.Mark).ThenBy(r => r.Id).ToList();
    }

    public static CurtainReport Create(Document doc, IReadOnlyList<CurtainRow> rows, long sectionType,
        int scale, bool outside, double marginMm, ITrueBimLogger logger, CurtainFormatOptions format, IReadOnlyList<CurtainSample> samples, bool updateExisting = false, long? folderParameterId = null, string folderValue = "")
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var report = new CurtainReport();
        var totals = report.Totals;
        var existing = ReadExisting(doc);
        var names = new HashSet<string>(new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
            .Select(v => v.Name), StringComparer.CurrentCultureIgnoreCase);
        var type = doc.GetElement(RevitElementIds.Create(sectionType)) as ViewFamilyType;
        if (type is null || type.ViewFamily != ViewFamily.Section)
            throw new InvalidOperationException("Выбранный тип разреза недоступен.");
        using TransactionGroup group = new(doc, "TrueBIM — Схемы витражей");
        if (group.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Не удалось начать группу транзакций.");
        foreach (var row in rows)
        {
            string label = $"{row.Mark} [ID {row.Id}]";
            bool hasView = existing.TryGetValue(row.UniqueId, out var linked);
            if (hasView != updateExisting || doc.GetElement(row.UniqueId) is not Wall wall || Unsupported(wall) is not null || (hasView && !ValidLinked(linked!)))
            {
                totals.Skipped++;
                string line = $"{label}: уже обработан или недоступен.";
                report.Lines.Add(line);
                continue;
            }

            using Transaction tx = new(doc, "TrueBIM — Витраж " + row.Id);
            try
            {
                if (tx.Start() != TransactionStatus.Started) throw new InvalidOperationException("Не удалось начать транзакцию.");
                var failure = tx.GetFailureHandlingOptions();
                failure.SetClearAfterRollback(true);
                failure.SetForcedModalHandling(true);
                tx.SetFailureHandlingOptions(failure);
                var keep = Components(doc, wall);
                if (keep.Count < 2) throw new InvalidOperationException("Не найдено заполнение витража.");
                ViewSection view;
                var outcome = new CurtainResult();
                if (updateExisting)
                {
                    view = (ViewSection)linked![0];
                    outcome = CurtainAnnotation.Apply(doc, view, wall, keep, format, samples);
                }
                else
                {
                    double effectiveMargin = Math.Max(marginMm, format.RequiredMarginMm(scale));
                    var box = SectionBox(doc, wall, keep, outside, effectiveMargin / MmPerFoot);
                    view = ViewSection.CreateSection(doc, type.Id, box);
                    view.ViewTemplateId = ElementId.InvalidElementId;
                    string name = CurtainNaming.Unique(CurtainNaming.Build(row.Mark, row.Id), names);
                    view.Name = name;
                    view.Scale = scale;
                    view.DetailLevel = ViewDetailLevel.Fine;
                    view.DisplayStyle = DisplayStyle.HLR;
                    view.CropBoxActive = true;
                    view.CropBoxVisible = false;
                    Parameter? phase = view.get_Parameter(BuiltInParameter.VIEW_PHASE);
                    if (phase is not null && !phase.IsReadOnly && wall.CreatedPhaseId != ElementId.InvalidElementId)
                        phase.Set(wall.CreatedPhaseId);
                    doc.Regenerate();
                    var isolation = new HashSet<ElementId>(keep);
                    if (wall.CurtainGrid is CurtainGrid sourceGrid)
                        isolation.UnionWith(sourceGrid.GetUGridLineIds().Concat(sourceGrid.GetVGridLineIds()));
                    Isolate(doc, view, isolation, wall.GroupId != ElementId.InvalidElementId);
                    doc.Regenerate();
                    var visible = new HashSet<ElementId>(new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType().ToElementIds());
                    if (!keep.Any(id => id != wall.Id && visible.Contains(id)))
                        throw new InvalidOperationException("Заполнение витража не найдено на виде; проверьте стадию и видимость.");
                    WriteSource(view, wall.UniqueId);
                    try
                    {
                        CurtainTransactions.Trial(doc, () =>
                            outcome = CurtainAnnotation.Apply(doc, view, wall, keep, format, samples));
                    }
                    catch (Exception ex) when (CurtainTransactions.Local(ex))
                    {
                        outcome = new CurtainResult { Incomplete = true };
                        outcome.Warnings.Add("Оформление отменено. " + ex.Message);
                    }
                }
                ApplyFolder(doc, view, folderParameterId, folderValue, outcome.Warnings);
                doc.Regenerate();
                outcome.Safety?.Verify();
                var status = tx.Commit();
                if (status != TransactionStatus.Committed)
                    throw new InvalidOperationException($"Revit не подтвердил операцию ({status}).");
                if (!updateExisting)
                {
                    existing.Add(row.UniqueId, new List<View> { view });
                    names.Add(view.Name);
                }
                string state = totals.Record(updateExisting, outcome.Incomplete, outcome.Warnings.Count,
                    outcome.MeasuredDoors, outcome.SkippedDoors, outcome.TextConflicts);
                string context = $"{label} · «{view.Name}» [{view.Id}]";
                report.Lines.Add($"{context} — {state}.");
                foreach (string detail in outcome.Warnings.Concat(outcome.Details))
                    report.Lines.Add($"{context} — {detail}");
            }
            catch (Exception ex) when (ex is CurtainConflict || CurtainTransactions.Local(ex))
            {
                if (tx.GetStatus() == TransactionStatus.Started && tx.RollBack() != TransactionStatus.RolledBack) throw;
                if (tx.GetStatus() != TransactionStatus.RolledBack) throw;
                if (ex is CurtainDoorConflict) totals.DoorConflicts++;
                if (updateExisting) totals.Skipped++; else totals.Errors++;
                string action = updateExisting ? $"Вид {linked![0].Id} пропущен. Прежнее оформление сохранено и требует проверки." : "Создание отменено.";
                report.Lines.Add($"{label} — {action} {ex.Message}");
            }
        }
        if (totals.Committed == 0 ? group.RollBack() != TransactionStatus.RolledBack : group.Assimilate() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit не подтвердил завершение группы видов.");
        report.Elapsed = timer.Elapsed;
        try
        {
            foreach (var line in report.Lines) logger.Info(line);
            logger.Info(totals.Summary + " " + totals.Annotation + $" Время {report.Elapsed.TotalSeconds:0.0} с.");
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        { report.LogFailed = true; }
        return report;
    }

    public static IReadOnlyList<CurtainChoice> FolderParameters(Document doc)
    {
        // Existing project/shared text instance parameters only; never bind new parameters or alter browser organization rules.
        var result = new List<CurtainChoice> { new(long.MinValue, "Не менять") };
        var names = new Dictionary<long, string>();
        foreach (var view in new FilteredElementCollector(doc).OfClass(typeof(ViewSection)).Cast<ViewSection>().Where(v => !v.IsTemplate && v.ViewType == ViewType.Section))
            foreach (Parameter param in view.Parameters)
            {
                long id = RevitElementIds.GetValue(param.Id);
                if (id > 0 && !param.IsReadOnly && param.StorageType == StorageType.String && param.Definition is not null)
                    names[id] = param.Definition.Name;
            }
        foreach (var pair in names.OrderBy(x => x.Value).ThenBy(x => x.Key))
            result.Add(new CurtainChoice(pair.Key, names.Values.Count(n => n == pair.Value) > 1 ? pair.Value + " [ID " + pair.Key + "]" : pair.Value));
        return result;
    }

    private static void ApplyFolder(Document doc, ViewSection view, long? id, string value, List<string> warnings)
    {
        if (!id.HasValue) return;
        try
        {
            CurtainTransactions.Trial(doc, () =>
            {
                var parameter = view.Parameters.Cast<Parameter>().SingleOrDefault(p => RevitElementIds.GetValue(p.Id) == id.Value);
                if (parameter is null || parameter.IsReadOnly || parameter.StorageType != StorageType.String)
                    throw new InvalidOperationException("Выбранный параметр отсутствует или недоступен для записи на этом виде.");
                if (parameter.AsString() != value && !parameter.Set(value)) throw new InvalidOperationException("Revit не записал значение.");
            });
        }
        catch (Exception ex) when (CurtainTransactions.Local(ex))
        {
            warnings.Add("Группировка вида: " + ex.Message);
        }
    }

    private static string? Unsupported(Wall wall)
    {
        if (wall.WallType.Kind != WallKind.Curtain) return "Не витраж";
        if (wall.Location is not LocationCurve lc || !lc.Curve.IsBound) return "Не определена ось витража";
        if (lc.Curve is Arc) return CurtainReleaseRules.ManualCurve;
        if (lc.Curve is not Line line) return "Криволинейный витраж — оформление вручную";
        if (Math.Abs(line.Direction.Z) > 1e-6) return "Наклонный витраж — оформление вручную";
#if REVIT2022_OR_GREATER
        if (wall.CrossSection != WallCrossSection.Vertical) return "Наклонный витраж";
#elif REVIT2021_OR_GREATER
        // Revit 2021 exposes the cross-section as an integer parameter.
        const int verticalCrossSection = 1;
        if (wall.get_Parameter(BuiltInParameter.WALL_CROSS_SECTION)?.AsInteger() is int section && section != verticalCrossSection)
            return "Наклонный витраж";
#endif
        // Model group membership alone does not require modifying the group to create a section.
        // Design options remain unsupported until their per-view visibility is handled explicitly.
        if (wall.DesignOption is not null)
            return "Вариант конструкции: требуется отдельная проверка";
        if (wall.CurtainGrid is null || wall.get_BoundingBox(null) is null) return "Нет геометрии";
        return null;
    }

    private static HashSet<ElementId> Components(Document doc, Wall wall)
    {
        var ids = new HashSet<ElementId>();
        var pending = new Queue<ElementId>();
        pending.Enqueue(wall.Id);
        while (pending.Count > 0)
        {
            var id = pending.Dequeue();
            if (id == ElementId.InvalidElementId || !ids.Add(id)) continue;
            Element? element = doc.GetElement(id);
            if (element is Wall nested && nested.CurtainGrid is CurtainGrid grid)
            {
                foreach (ElementId child in grid.GetPanelIds()) pending.Enqueue(child);
                foreach (ElementId child in grid.GetMullionIds()) pending.Enqueue(child);
            }
            if (element is FamilyInstance fi)
                foreach (ElementId child in fi.GetSubComponentIds()) pending.Enqueue(child);
        }
        return ids;
    }

    private static BoundingBoxXYZ SectionBox(Document doc, Wall wall, HashSet<ElementId> keep, bool outside, double margin)
    {
        var line = (Line)((LocationCurve)wall.Location).Curve;
        XYZ normal = new XYZ(wall.Orientation.X, wall.Orientation.Y, 0).Normalize();
        XYZ depth = outside ? normal.Negate() : normal;
        XYZ up = XYZ.BasisZ;
        Transform frame = Transform.Identity;
        frame.Origin = line.Evaluate(0.5, true);
        frame.BasisX = up.CrossProduct(depth).Normalize();
        frame.BasisY = up;
        frame.BasisZ = depth;
        Transform inverse = frame.Inverse;
        var points = new List<XYZ>();
        foreach (ElementId id in keep)
        {
            Element? element = doc.GetElement(id);
            if (element is null) continue;
            var vertices = new List<XYZ>();
            var options = new Options { DetailLevel = ViewDetailLevel.Fine, IncludeNonVisibleObjects = false };
            var geometry = element.get_Geometry(options);
            if (geometry is not null) GeometryPoints(geometry, Transform.Identity, vertices);
            if (vertices.Count == 0 && element.get_BoundingBox(null) is BoundingBoxXYZ bb)
                foreach (double x in new[] { bb.Min.X, bb.Max.X })
                    foreach (double y in new[] { bb.Min.Y, bb.Max.Y })
                        foreach (double z in new[] { bb.Min.Z, bb.Max.Z })
                            vertices.Add(bb.Transform.OfPoint(new XYZ(x, y, z)));
            points.AddRange(vertices.Select(inverse.OfPoint));
        }
        if (points.Count == 0) throw new InvalidOperationException("Не найдена геометрия витража.");
        double near = points.Min(p => p.Z) - 100 / MmPerFoot;
        double far = points.Max(p => p.Z) + 100 / MmPerFoot;
        frame.Origin = frame.Origin + depth.Multiply(near);
        return new BoundingBoxXYZ
        {
            Transform = frame,
            Min = new XYZ(points.Min(p => p.X) - margin, points.Min(p => p.Y) - margin, 0),
            Max = new XYZ(points.Max(p => p.X) + margin, points.Max(p => p.Y) + margin, far - near),
            Enabled = true
        };
    }

    private static void GeometryPoints(GeometryElement geometry, Transform transform, List<XYZ> points)
    {
        foreach (GeometryObject obj in geometry)
        {
            if (obj is Solid solid)
            {
                foreach (Edge edge in solid.Edges)
                    foreach (XYZ p in edge.Tessellate()) points.Add(transform.OfPoint(p));
            }
            else if (obj is GeometryInstance instance)
                GeometryPoints(instance.GetSymbolGeometry(), transform.Multiply(instance.Transform), points);
            else if (obj is Mesh mesh)
                foreach (XYZ p in mesh.Vertices) points.Add(transform.OfPoint(p));
            else if (obj is Curve curve)
                foreach (XYZ p in curve.Tessellate()) points.Add(transform.OfPoint(p));
        }
    }

    private static void Isolate(Document doc, ViewSection view, HashSet<ElementId> keep, bool grouped)
    {
        var visibleElements = new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType().ToElements();
        // Group containers cannot reliably be hidden as a single element. For a grouped target,
        // never hide a container; hide only individual, non-target members on the new view.
        var other = visibleElements
            .Where(e => !keep.Contains(e.Id) && (!grouped || e is not Group) && e.CanBeHidden(view) && !e.IsHidden(view))
            .Select(e => e.Id).ToList();
        if (other.Count != 0) view.HideElements(other);
        if (grouped)
        {
            doc.Regenerate();
            var remaining = new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType()
                .Where(e => !keep.Contains(e.Id) && e is not Group && !e.IsHidden(view))
                .Where(e => e is Wall || e is Mullion || e.Category?.Id == new ElementId(BuiltInCategory.OST_CurtainWallPanels))
                .Select(e => e.Id).ToList();
            if (remaining.Count > 0)
                throw new InvalidOperationException("Не удалось изолировать витраж в группе: на виде остались посторонние стены или элементы витражей (" + remaining.Count + "). Вид не создан; группа не изменена.");
        }
        foreach (BuiltInCategory key in new[] { BuiltInCategory.OST_Levels, BuiltInCategory.OST_Grids, BuiltInCategory.OST_Sections })
        {
            var id = new ElementId(key);
            if (view.CanCategoryBeHidden(id)) view.SetCategoryHidden(id, true);
        }
    }

    private static bool ValidLinked(List<View> views) => views.Count == 1 && views[0] is ViewSection;

    private static Dictionary<string, List<View>> ReadExisting(Document doc)
    {
        var result = new Dictionary<string, List<View>>(StringComparer.Ordinal);
        Schema? schema = Schema.Lookup(SchemaId);
        if (schema is null) return result;
        foreach (View view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v => !v.IsTemplate && (v is ViewSection || v is ViewDrafting)))
        {
            Entity entity = view.GetEntity(schema);
            if (!entity.IsValid()) continue;
            string id = entity.Get<string>(schema.GetField(SourceField));
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (!result.TryGetValue(id, out var views)) result.Add(id, views = new List<View>());
            views.Add(view);
        }
        return result;
    }

    private static void WriteSource(View view, string uniqueId)
    {
        Schema? schema = Schema.Lookup(SchemaId);
        if (schema is null)
        {
            var builder = new SchemaBuilder(SchemaId);
            builder.SetSchemaName("TrueBIMCurtainWallElevation");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.AddSimpleField(SourceField, typeof(string));
            schema = builder.Finish();
        }
        var entity = new Entity(schema);
        entity.Set<string>(schema.GetField(SourceField), uniqueId);
        view.SetEntity(entity);
    }
}
