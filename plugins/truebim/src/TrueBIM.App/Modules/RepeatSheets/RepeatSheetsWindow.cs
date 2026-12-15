using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.App.Modules.RepeatSheets;

internal sealed class RepeatSheetsWindow : TrueBimWindow
{
    private readonly SheetCatalog catalog;
    private readonly ComboBox sample = new() { MinWidth = 240, DisplayMemberPath = nameof(SheetSample.Label) };
    private readonly ComboBox group = new() { Width = 132 };
    private readonly TextBox search = new() { MinWidth = 145 };
    private readonly TextBox first = new() { Width = 86 };
    private readonly DataGrid marks = Table();
    private readonly DataGrid fields = Table();
    private readonly StackPanel contents = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox views = Choice("Три вида по именам марки", true);
    private readonly CheckBox missing = Choice("Создать недостающие разрезы", false);
    private readonly CheckBox style = Choice("Применить шаблоны, типы экранов и масштабы образца", true);
    private readonly CheckBox notes = Choice("Текст и графика листа", true);
    private readonly Button apply;
    private readonly Button cancel;
    private readonly DockPanel body = new();
    private bool running;
    private bool stop;
    public SheetComposer? Result { get; private set; }
    public Exception? Error { get; private set; }
    private IReadOnlyList<SheetTarget> visible = Array.Empty<SheetTarget>();
    public SheetLayout Layout { get; private set; } = null!;

    public RepeatSheetsWindow(SheetCatalog catalog, SheetSample initial)
    {
        this.catalog = catalog;
        Title = "Листы по образцу";
        Width = 1070;
        Height = 730;
        MinWidth = 830;
        MinHeight = 570;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        sample.ItemsSource = catalog.Samples;
        group.ItemsSource = new[] { "Все группы" }.Concat(catalog.Targets.Select(t => t.Group).Distinct().OrderBy(x => x)
            .Select(g => g.Length == 0 ? "(пусто)" : g)).ToList();
        group.SelectedIndex = 0;
        var source = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        AddField(source, "Образец", sample);
        AddField(source, "Первый №", first);
        AddField(source, "Группа элементов. Доп", group);
        AddField(source, "Поиск по марке или ID", search);

        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        actions.Children.Add(TrueBimUi.CreateSecondaryButton("Выбрать новые", TrueBimIcon.Apply, (_, _) =>
        {
            foreach (var row in visible.Where(Allowed).Where(t => t.Existing == null)) row.Selected = true;
            Preview();
        }));
        actions.Children.Add(TrueBimUi.CreateSecondaryButton("Снять все", TrueBimIcon.Close, (_, _) =>
        {
            foreach (var row in catalog.Targets) row.Selected = false;
            Preview();
        }));
        actions.Children.Add(missing);
        marks.Columns.Add(CheckColumn(nameof(SheetTarget.Selected), nameof(SheetTarget.CanSelect)));
        TextColumn(marks, "Марка", nameof(SheetTarget.Mark), 90);
        TextColumn(marks, "Доп", nameof(SheetTarget.Group), 64);
        TextColumn(marks, "Лист", nameof(SheetTarget.Number), 65);
        TextColumn(marks, "Действие", nameof(SheetTarget.Action), 135);
        TextColumn(marks, "Уровень", nameof(SheetTarget.Level), 155);
        TextColumn(marks, "Виды", nameof(SheetTarget.ViewStatus), 175);
        TextColumn(marks, "Элемент и ID", nameof(SheetTarget.Element), 255);
        marks.SourceUpdated += (_, _) => Preview();
        var list = new DockPanel();
        DockPanel.SetDock(actions, Dock.Top);
        list.Children.Add(actions);
        list.Children.Add(marks);

        fields.Columns.Add(CheckColumn(nameof(SheetField.Selected)));
        TextColumn(fields, "Параметр листа", nameof(SheetField.Name), 320);
        fields.Columns.Add(new DataGridTextColumn
        {
            Header = "Значение для выбранных листов   ·   {марка} подставит Пм-2, Пм-3…",
            Binding = new Binding(nameof(SheetField.Value)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 315
        });
        var tabs = new TabControl();
        tabs.Items.Add(Tab("Марки", list));
        tabs.Items.Add(Tab("Состав листа", new ScrollViewer { Content = contents, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }));
        tabs.Items.Add(Tab("Параметры листа", fields));
        tabs.Items.Add(Tab($"Без марки ({catalog.Empty.Count})", new ListBox { ItemsSource = catalog.Empty }));
        DockPanel.SetDock(source, Dock.Top);
        body.Children.Add(source);
        body.Children.Add(tabs);
        apply = TrueBimUi.CreatePrimaryButton("Применить", TrueBimIcon.Apply, (_, _) => Accept());
        cancel = TrueBimUi.CreateSecondaryButton("Отмена", TrueBimIcon.Close, (_, _) =>
        {
            if (running) stop = true;
            else DialogResult = false;
        });
        cancel.IsCancel = true;
        Closing += (_, args) =>
        {
            if (!running) return;
            stop = true;
            args.Cancel = true;
        };
        ApplyTrueBimShell(TrueBimUi.CreateHeader(Title, "КР  ·  Пилоны и стены", TrueBimIcon.SheetNumbering),
            null, body, status, TrueBimUi.CreateFooter(null, apply, cancel));
        sample.SelectionChanged += (_, _) => LoadSample();
        group.SelectionChanged += (_, _) => Filter();
        search.TextChanged += (_, _) => Filter();
        first.TextChanged += (_, _) => Preview();
        views.Click += (_, _) => Preview();
        missing.Click += (_, _) => Preview();
        sample.SelectedItem = initial;
    }

    private void LoadSample()
    {
        if (sample.SelectedItem is not SheetSample selected) return;
        Layout = new SheetLayout(selected, catalog);
        foreach (var row in catalog.Targets) row.Selected = false;
        var sourceGroup = catalog.Targets.FirstOrDefault(t => t.Existing?.Id == selected.Sheet.Id)?.Group;
        group.SelectedIndex = string.IsNullOrEmpty(sourceGroup) ? 0 : Math.Max(0, group.Items.IndexOf(sourceGroup));
        contents.Children.Clear();
        views.IsChecked = true;
        notes.IsChecked = Layout.Notes.Count > 0;
        notes.IsEnabled = Layout.Notes.Count > 0;
        contents.Children.Add(views);
        contents.Children.Add(style);
        contents.Children.Add(notes);
        foreach (var part in Layout.Parts)
        {
            var check = Choice(part.Name, true);
            check.SetBinding(CheckBox.IsCheckedProperty, new Binding(nameof(SheetPart.Selected)) { Source = part, Mode = BindingMode.TwoWay });
            contents.Children.Add(check);
        }
        fields.ItemsSource = Layout.Fields;
        try { first.Text = SheetRules.NextNumbers(Layout.Source.SheetNumber, catalog.Numbers).First(); }
        catch (InvalidOperationException) { first.Text = ""; }
        Filter();
    }

    private bool Allowed(SheetTarget row) => row.CanSelect && row.Existing?.Id != Layout.Source.Id;

    private void Filter()
    {
        string filter = search.Text.Trim();
        var value = group.SelectedItem as string;
        visible = catalog.Targets.Where(t => t.Existing?.Id != Layout.Source.Id &&
            (group.SelectedIndex == 0 || t.Group == (value == "(пусто)" ? "" : value)) &&
            (t.Mark.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
             t.Element.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
        marks.ItemsSource = visible;
        Preview();
    }

    private void Preview()
    {
        var selected = catalog.Targets.Where(t => t.Selected).ToList();
        missing.IsEnabled = style.IsEnabled = views.IsChecked == true;
        int updates = selected.Count(t => t.Existing != null);
        int hidden = selected.Except(visible).Count();
        string issue = "";
        try { catalog.NumberTargets(first.Text.Trim()); }
        catch (InvalidOperationException ex) { issue = ex.Message; }
        if (views.IsChecked == true && Layout.Problem.Length > 0) issue = Layout.Problem;
        marks.Items.Refresh();
        apply.IsEnabled = selected.Count > 0 && issue.Length == 0;
        status.Text = $"Создать {selected.Count - updates}   ·   Обновить {updates}   ·   Скрыто фильтром из выбранных {hidden}\n" +
            (issue.Length > 0 ? issue : "Существующие листы обновляются только по отметке. Проверьте количество в тексте примечаний после копирования.");
    }

    private void Accept()
    {
        fields.CommitEdit();
        fields.CommitEdit(DataGridEditingUnit.Row, true);
        Layout.PlaceViews = views.IsChecked == true;
        Layout.CreateMissing = missing.IsChecked == true;
        Layout.StyleViews = style.IsChecked == true;
        Layout.CopyNotes = notes.IsChecked == true;
        var selected = catalog.Targets.Where(t => t.Selected).ToList();
        var updates = selected.Where(t => t.Existing != null).Select(t => t.Number).ToList();
        var issues = new List<string>();
        if (updates.Count > 0) issues.Add("Обновить листы " + string.Join(", ", updates) +
            " по выбранным настройкам? Существующие позиции и ручные примечания сохранятся.");
        if (selected.Except(visible).Any()) issues.Add("Включены марки, скрытые фильтром.");
        if (Layout.PlaceViews && !Layout.CreateMissing && selected.Any(t => t.Views.Any(v => v == null)))
            issues.Add("Марки без трёх подготовленных видов будут пропущены.");
        if (issues.Count > 0 && MessageBox.Show(this, string.Join("\n\n", issues), Title,
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        running = true;
        body.IsEnabled = false;
        apply.IsEnabled = false;
        cancel.IsCancel = false;
        int current = 0;
        try
        {
            Result = new SheetComposer(catalog, Layout);
            Result.Apply(selected, mark =>
            {
                if (mark.Length > 0) status.Text = $"Сборка листа {mark}   ·   {++current} из {selected.Count}\nОтмена откатит всю серию после завершения текущего листа.";
                Dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
                if (stop) throw new OperationCanceledException();
            });
        }
        catch (OperationCanceledException) { stop = true; }
        catch (Exception ex) { Error = ex; }
        finally { running = false; }
        DialogResult = !stop;
    }

    private static CheckBox Choice(string title, bool value) => new()
    {
        Content = title, IsChecked = value, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 6, 8, 6)
    };

    private static void AddField(Panel panel, string title, Control input)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 12, 4) };
        stack.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0, 0, 0, 3) });
        input.MinHeight = 29;
        stack.Children.Add(input);
        panel.Children.Add(stack);
    }

    private static TabItem Tab(string header, UIElement content) =>
        new() { Header = header, Content = content, Padding = new Thickness(10, 5, 10, 5) };

    private static DataGrid Table() => new()
    {
        Style = TrueBimStyles.CreateDataGridStyle(), RowHeight = 28,
        AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
        CanUserReorderColumns = false, HeadersVisibility = DataGridHeadersVisibility.Column
    };

    private static DataGridTemplateColumn CheckColumn(string property, string? enabled = null)
    {
        var box = new FrameworkElementFactory(typeof(CheckBox));
        box.SetBinding(CheckBox.IsCheckedProperty, new Binding(property)
        {
            Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged, NotifyOnSourceUpdated = true
        });
        if (enabled != null) box.SetBinding(IsEnabledProperty, new Binding(enabled));
        box.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        box.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        return new DataGridTemplateColumn { Header = "✓", MinWidth = 44, Width = 44, CellTemplate = new DataTemplate { VisualTree = box } };
    }

    private static void TextColumn(DataGrid grid, string header, string property, int width)
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(property)));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(MarginProperty, new Thickness(5, 0, 3, 0)));
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = header, Binding = new Binding(property), Width = width, MinWidth = Math.Min(width, 300),
            IsReadOnly = true, ElementStyle = style
        });
    }
}
