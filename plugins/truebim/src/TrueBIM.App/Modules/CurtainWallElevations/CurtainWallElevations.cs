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

public sealed class CurtainRow : INotifyPropertyChanged
{
    public CurtainRow(long id, string uniqueId, string mark, long levelId, string level,
        string type, double width, double height, string status, bool canCreate, bool selected, long typeId = 0, bool hasView = false)
    {
        Id = id; UniqueId = uniqueId; Mark = mark; LevelId = levelId; Level = level;
        Type = type; TypeId = typeId; HasView = hasView; Size = $"{width:0} × {height:0}"; Status = status; CanCreate = canCreate;
        Selected = selected;
    }
    public long Id { get; }
    public string UniqueId { get; }
    public string Mark { get; }
    public long LevelId { get; }
    public string Level { get; }
    public string Type { get; }
    public long TypeId { get; }
    public bool HasView { get; }
    public string Size { get; }
    public string Status { get; }
    public bool CanCreate { get; }
    private bool _selected;
    public bool Selected
    {
        get => _selected;
        set
        {
            bool next = CanCreate && value;
            if (next == _selected) return;
            _selected = next;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed class CurtainChoice
{
    public CurtainChoice(long id, string name) { Id = id; Name = name; }
    public long Id { get; }
    public string Name { get; }
    public override string ToString() => Name;
}

public static class CurtainNaming
{
    public static string Build(string? mark, long id)
    {
        string safe = string.IsNullOrWhiteSpace(mark) ? "Без марки" : mark!.Trim();
        const string forbidden = "\\/:{}[]|;<>?~`";
        safe = new string(safe.Select(c => forbidden.IndexOf(c) >= 0 || char.IsControl(c) ? '_' : c).ToArray());
        if (safe.Length > 100) safe = safe.Substring(0, 100);
        return string.IsNullOrWhiteSpace(mark) ? safe + " " + id.ToString(CultureInfo.InvariantCulture) : safe;
    }
    public static string Unique(string name, ISet<string> existing)
    {
        if (!existing.Contains(name)) return name;
        for (int i = 2; ; i++)
        {
            string candidate = $"{name} ({i})";
            if (!existing.Contains(candidate)) return candidate;
        }
    }
    public static bool Matches(CurtainRow row, long? level, string query, bool onlyNew, long? typeId = null, bool onlyMarked = false)
    {
        if (typeId.HasValue && row.TypeId != typeId.Value) return false;
        if (onlyMarked && string.IsNullOrWhiteSpace(row.Mark)) return false;
        if (level.HasValue && row.LevelId != level.Value) return false;
        if (onlyNew && (!row.CanCreate || row.HasView)) return false;
        query = (query ?? "").Trim();
        return query.Length == 0 || new[] { row.Mark, row.Level, row.Type, row.Id.ToString(CultureInfo.InvariantCulture) }
            .Any(s => s.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0);
    }
}

internal sealed class CurtainWindow : Window
{
    private readonly IReadOnlyList<CurtainRow> _rows;
    private readonly ComboBox _level = new() { MinWidth = 210 };
    private readonly TextBox _search = new() { MinWidth = 160 };
    private readonly ComboBox _wallType = new() { MinWidth = 220, MaxWidth = 340 };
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
    private readonly TextBox _doorLeft = new() { Width = 145 };
    private readonly TextBox _doorRight = new() { Width = 145 };
    private readonly TextBox _doorWidth = new() { Width = 180 };
    private readonly CheckBox _doorEnabled = new() { Content = "Размеры дверей в свету", Margin = new Thickness(0, 5, 10, 0) };
    private readonly ComboBox _scale = new() { Width = 70, ItemsSource = new[] { 20, 25, 50, 100 }, SelectedIndex = 2 };
    private readonly ComboBox _side = new() { Width = 140, ItemsSource = new[] { "Снаружи", "Изнутри" }, SelectedIndex = 0 };
    private readonly TextBox _margin = new() { Text = "600", Width = 75 };
    private readonly DataGrid _grid = new() { AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false };
    private readonly ICollectionView _filtered;
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _create = new() { Content = "Создать виды", MinWidth = 130, IsDefault = true };

    public CurtainWindow(IReadOnlyList<CurtainRow> rows, IReadOnlyList<CurtainChoice> types, IReadOnlyList<CurtainChoice> dimTypes, IReadOnlyList<CurtainChoice> textTypes)
    {
        _rows = rows;
        Title = "TrueBIM — Схемы витражей";
        Width = 1050; Height = 650; MinWidth = 800; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var main = new DockPanel { Margin = new Thickness(14) };
        Content = main;

        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        var levels = new List<CurtainChoice> { new(long.MinValue, "Все уровни") };
        levels.AddRange(rows.GroupBy(r => r.LevelId).Select(g => new CurtainChoice(g.Key, g.First().Level)).OrderBy(x => x.Name));
        _level.ItemsSource = levels; _level.SelectedIndex = 0;
        Field(filters, "Уровень", _level);
        Field(filters, "Марка / тип / ID", _search);
        var wallTypes = new List<CurtainChoice> { new(long.MinValue, "Все типоразмеры") };
        wallTypes.AddRange(rows.GroupBy(r => r.TypeId).Select(g => new CurtainChoice(g.Key, g.First().Type)).OrderBy(x => x.Name));
        _wallType.ItemsSource = wallTypes; _wallType.SelectedIndex = 0;
        Field(filters, "Типоразмер витража", _wallType);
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
        advanced.Content = advancedFields; settings.Children.Add(advanced);
        DockPanel.SetDock(settings, Dock.Bottom); main.Children.Add(settings);

        var format = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        format.Children.Add(_update); format.Children.Add(_opening);
        Field(format, "Слева, мм", _left); Field(format, "Справа, мм", _right);
        Field(format, "Сверху, мм", _top); Field(format, "Снизу, мм", _bottom);
        void GapState() { foreach (var box in new[] { _left, _right, _top, _bottom }) box.IsEnabled = _opening.IsChecked == true; }
        _opening.Checked += (_, _) => GapState(); _opening.Unchecked += (_, _) => GapState(); GapState();
        DockPanel.SetDock(format, Dock.Bottom); main.Children.Add(format);

        var styles = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        _dimType.ItemsSource = dimTypes; _dimType.SelectedIndex = 0;
        _textType.ItemsSource = textTypes; _textType.SelectedIndex = 0;
        Field(styles, "Тип линейного размера", _dimType); Field(styles, "Тип текста марки", _textType);
        var doorPanel = new WrapPanel(); doorPanel.Children.Add(_doorEnabled);
        Field(doorPanel, "Имя левой опорной плоскости", _doorLeft);
        Field(doorPanel, "Имя правой опорной плоскости", _doorRight);
        Field(doorPanel, "Параметр ширины в свету", _doorWidth);
        _doorWidth.ToolTip = "Точное имя параметра длины семейства; не габаритная ширина двери.";
        void DoorState() { foreach (var box in new[] { _doorLeft, _doorRight, _doorWidth }) box.IsEnabled = _doorEnabled.IsChecked == true; }
        _doorEnabled.Checked += (_, _) => DoorState(); _doorEnabled.Unchecked += (_, _) => DoorState(); DoorState();
        styles.Children.Add(new Expander { Header = "Двери в свету", Content = doorPanel, Margin = new Thickness(0, 8, 0, 0) });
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
        Column("Состояние", nameof(CurtainRow.Status), 220);
        _filtered = CollectionViewSource.GetDefaultView(rows);
        _filtered.Filter = x => x is CurtainRow row && row.HasView == UpdateExisting &&
            (_onlyNew.IsChecked != true || row.CanCreate) && CurtainNaming.Matches(row,
            (_level.SelectedItem as CurtainChoice)?.Id is long l && l != long.MinValue ? l : (long?)null,
            _search.Text, false,
            (_wallType.SelectedItem as CurtainChoice)?.Id is long t && t != long.MinValue ? t : (long?)null,
            _onlyMarked.IsChecked == true);
        _grid.ItemsSource = _filtered; main.Children.Add(_grid);
        _level.SelectionChanged += (_, _) => Refresh();
        _search.TextChanged += (_, _) => Refresh();
        _wallType.SelectionChanged += (_, _) => Refresh();
        _onlyMarked.Checked += (_, _) => Refresh();
        _onlyMarked.Unchecked += (_, _) => Refresh();
        _onlyNew.Checked += (_, _) => Refresh();
        _onlyNew.Unchecked += (_, _) => Refresh();
        _update.Checked += (_, _) => ChangeMode(); _update.Unchecked += (_, _) => ChangeMode();
        all.Click += (_, _) => { CommitGrid(); foreach (CurtainRow row in _filtered) row.Selected = true; Count(); };
        none.Click += (_, _) => { CommitGrid(); foreach (var row in rows) row.Selected = false; Count(); };
        foreach (var row in rows) row.PropertyChanged += (_, _) => Count();
        _create.Click += (_, _) => Accept();
        Count();
    }

    public IReadOnlyList<CurtainRow> SelectedRows => _rows.Where(r => r.Selected && r.CanCreate && r.HasView == UpdateExisting).ToList();
    public bool UpdateExisting => _update.IsChecked == true;
    public CurtainFormatOptions Format { get; private set; } = new(false, 0, 0, 0, 0);

    private void ChangeMode()
    {
        CommitGrid();
        foreach (var row in _rows) row.Selected = false;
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
        if (SelectedRows.Count == 0) return;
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
        bool door = _doorEnabled.IsChecked == true;
        if (door && (new[] { _doorLeft.Text, _doorRight.Text, _doorWidth.Text }.Any(string.IsNullOrWhiteSpace) || _doorLeft.Text.Trim() == _doorRight.Text.Trim()))
        {
            System.Windows.MessageBox.Show(this, "Укажите разные имена опорных плоскостей и точное имя параметра ширины в свету из семейства двери.", Title);
            return;
        }
        long? Choice(ComboBox box) => (box.SelectedItem as CurtainChoice)?.Id is long i && i != long.MinValue ? i : (long?)null;
        Format = new CurtainFormatOptions(_opening.IsChecked == true, gaps[0], gaps[1], gaps[2], gaps[3], Choice(_dimType), Choice(_textType),
            door ? _doorLeft.Text : "", door ? _doorRight.Text : "", door ? _doorWidth.Text : "");
        if (UpdateExisting && System.Windows.MessageBox.Show(this, "Обновить оформление выбранных видов? Собственные аннотации TrueBIM будут заменены. Если контур или размеры дверей не включены, соответствующие ранее созданные TrueBIM аннотации будут удалены.", Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        MarginMm = margin; DialogResult = true;
    }
    private void CommitGrid() { _grid.CommitEdit(DataGridEditingUnit.Cell, true); _grid.CommitEdit(DataGridEditingUnit.Row, true); }
    private void Refresh() { CommitGrid(); _filtered.Refresh(); Count(); }
    private void Count()
    {
        int count = SelectedRows.Count;
        _count.Text = $"Выбрано: {count} из {_rows.Count} (включая скрытые фильтром)";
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
    public int Created { get; set; }
    public int Updated { get; set; }
    public int AnnotationWarnings { get; set; }
    public int Skipped { get; set; }
    public int Errors { get; set; }
    public List<string> Lines { get; } = new();
}

internal static class CurtainService
{
    private const double MmPerFoot = 304.8;
    private static readonly Guid SchemaId = new("A4C8DC06-B28A-4C6F-B8BE-4E25088321A3");
    private const string SourceField = "SourceUniqueId";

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
                string level = doc.GetElement(levelId)?.Name ?? "Без уровня";
                string mark = w.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "";
                double width = (w.Location as LocationCurve)?.Curve.Length ?? 0;
                var bb = w.get_BoundingBox(null);
                double height = bb is null ? 0 : bb.Max.Z - bb.Min.Z;
                bool hasView = existing.ContainsKey(w.UniqueId);
                string? reason = Unsupported(w);
                if (reason is null && hasView && existing[w.UniqueId].Count != 1) reason = "Несколько связанных видов — проверьте вручную";
                return new CurtainRow(id, w.UniqueId, mark, RevitElementIds.GetValue(levelId), level, w.WallType.Name,
                    width * MmPerFoot, height * MmPerFoot, reason ?? (hasView ? "Готов к обновлению" : "Готов к созданию"), reason is null, !hasView && selection.Contains(w.Id),
                    RevitElementIds.GetValue(w.GetTypeId()), hasView);
            }).OrderBy(r => r.Level).ThenBy(r => r.Mark).ThenBy(r => r.Id).ToList();
    }

    public static CurtainReport Create(Document doc, IReadOnlyList<CurtainRow> rows, long sectionType,
        int scale, bool outside, double marginMm, ITrueBimLogger logger, CurtainFormatOptions? format = null, bool updateExisting = false)
    {
        var report = new CurtainReport();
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
            if (hasView != updateExisting || (hasView && linked!.Count != 1) || doc.GetElement(row.UniqueId) is not Wall wall || Unsupported(wall) is not null)
            {
                report.Skipped++;
                string line = $"{label}: уже обработан или недоступен.";
                report.Lines.Add(line); logger.Info(line);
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
                if (updateExisting)
                {
                    if (format is null) throw new InvalidOperationException("Не заданы настройки оформления.");
                    var target = linked![0];
                    var warnings = CurtainAnnotation.Apply(doc, target, wall, keep, format);
                    if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit не сохранил обновление.");
                    report.Updated++; report.AnnotationWarnings += warnings.Count;
                    string summary = $"{label}: обновлён «{target.Name}».";
                    report.Lines.Add(summary); logger.Info(summary);
                    foreach (string warning in warnings) { report.Lines.Add(label + ": " + warning); logger.Info(warning); }
                    continue;
                }
                double effectiveMargin = format is null ? marginMm : Math.Max(marginMm, format.RequiredMarginMm(scale));
                var box = SectionBox(doc, wall, keep, outside, effectiveMargin / MmPerFoot);
                ViewSection view = ViewSection.CreateSection(doc, type.Id, box);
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
                Isolate(doc, view, isolation);
                doc.Regenerate();
                var visible = new HashSet<ElementId>(new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType().ToElementIds());
                if (!keep.Any(id => id != wall.Id && visible.Contains(id)))
                    throw new InvalidOperationException("Заполнение витража не найдено на виде; проверьте стадию и видимость.");
                WriteSource(view, wall.UniqueId);
                var annotationWarnings = new List<string>();
                if (format is not null)
                {
                    using SubTransaction annotationTx = new(doc);
                    try
                    {
                        if (annotationTx.Start() != TransactionStatus.Started) throw new InvalidOperationException("Не начато оформление.");
                        annotationWarnings.AddRange(CurtainAnnotation.Apply(doc, view, wall, keep, format));
                        if (annotationTx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Оформление не сохранено.");
                    }
                    catch (Exception ex)
                    {
                        if (annotationTx.GetStatus() == TransactionStatus.Started) annotationTx.RollBack();
                        annotationWarnings.Clear(); annotationWarnings.Add("Вид без оформления: " + ex.Message);
                    }
                }
                if (tx.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не подтвердил создание вида.");
                existing.Add(row.UniqueId, new List<ViewSection> { view }); names.Add(name);
                report.AnnotationWarnings += annotationWarnings.Count;
                report.Created++;
                string result = $"{label}: создан «{name}».";
                report.Lines.Add(result); logger.Info(result);
                foreach (string warning in annotationWarnings) { report.Lines.Add(label + ": " + warning); logger.Info(warning); }
            }
            catch (Exception ex)
            {
                if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
                if (tx.GetStatus() == TransactionStatus.Pending) throw;
                report.Errors++; report.Lines.Add($"{label}: {ex.Message}");
                logger.Error($"Curtain wall elevation {row.Id} failed.", ex);
            }
        }
        TransactionStatus status = report.Created + report.Updated == 0 ? group.RollBack() : group.Assimilate();
        if (report.Created + report.Updated > 0 && status != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit не подтвердил сохранение группы видов.");
        return report;
    }

    private static string? Unsupported(Wall wall)
    {
        if (wall.WallType.Kind != WallKind.Curtain) return "Не витраж";
        if (wall.Location is not LocationCurve lc || lc.Curve is not Line line || !line.IsBound
            || Math.Abs(line.Direction.Z) > 1e-6) return "Нужен прямолинейный витраж";
#if REVIT2022_OR_GREATER
        if (wall.CrossSection != WallCrossSection.Vertical) return "Наклонный витраж";
#elif REVIT2021_OR_GREATER
        // Revit 2021 exposes the cross-section as an integer parameter.
        const int verticalCrossSection = 1;
        if (wall.get_Parameter(BuiltInParameter.WALL_CROSS_SECTION)?.AsInteger() is int section && section != verticalCrossSection)
            return "Наклонный витраж";
#endif
        if (wall.GroupId != ElementId.InvalidElementId || wall.DesignOption is not null)
            return "Группа / вариант: требуется отдельная проверка";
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

    private static void Isolate(Document doc, ViewSection view, HashSet<ElementId> keep)
    {
        var other = new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType()
            .Where(e => !keep.Contains(e.Id) && e.CanBeHidden(view) && !e.IsHidden(view))
            .Select(e => e.Id).ToList();
        if (other.Count != 0) view.HideElements(other);
        foreach (BuiltInCategory key in new[] { BuiltInCategory.OST_Levels, BuiltInCategory.OST_Grids, BuiltInCategory.OST_Sections })
        {
            var id = new ElementId(key);
            if (view.CanCategoryBeHidden(id)) view.SetCategoryHidden(id, true);
        }
    }

    private static Dictionary<string, List<ViewSection>> ReadExisting(Document doc)
    {
        var result = new Dictionary<string, List<ViewSection>>(StringComparer.Ordinal);
        Schema? schema = Schema.Lookup(SchemaId);
        if (schema is null) return result;
        foreach (ViewSection view in new FilteredElementCollector(doc).OfClass(typeof(ViewSection)).Cast<ViewSection>().Where(v => !v.IsTemplate))
        {
            Entity entity = view.GetEntity(schema);
            if (!entity.IsValid()) continue;
            string id = entity.Get<string>(schema.GetField(SourceField));
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (!result.TryGetValue(id, out var views)) result.Add(id, views = new List<ViewSection>());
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
