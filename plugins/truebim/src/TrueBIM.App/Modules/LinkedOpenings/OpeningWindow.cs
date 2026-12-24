#if REVIT2022_OR_GREATER
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;
using ComboBox = System.Windows.Controls.ComboBox;
using Grid = System.Windows.Controls.Grid;

namespace TrueBIM.App.Modules.LinkedOpenings;

internal enum OpeningAction { Open, Refresh, Link, Create }

internal sealed class OpeningWindow : TrueBimWindow
{
    private readonly ComboBox links = Combo();
    private readonly ComboBox scopes = Combo();
    private readonly TextBox gap = Input("10");
    private readonly TextBox section = Input("");
    private readonly ComboBox parameter = Combo();
    private readonly TextBox search = Input("");
    private readonly StackPanel categories = new();
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, Foreground = TrueBimBrushes.Danger };
    private readonly Dictionary<Slot, ComboBox> selectors = new();
    private readonly TextBox pipe = Input("20");
    private readonly TextBox duct = Input("0");
    private readonly TextBox step = Input("10");
    private readonly CheckBox insulation = new()
    {
        Content = "Учитывать наружную изоляцию", Style = TrueBimStyles.CreateCheckBoxStyle()
    };
    private readonly OpeningSettings settings;
    private readonly Action<OpeningAction> request;
    private string? loadedLink;
    private bool updating;
    public event Action? HistoryRequested;
    public string? LinkId => (links.SelectedItem as OpeningItem)?.Id;
    public OpeningSizes? Sizes { get; private set; }

    public OpeningWindow(OpeningSettings settings, Action<OpeningAction> request)
    {
        this.settings = settings;
        this.request = request;
        Title = "TrueBIM · Отверстия по связи ИОС";
        Width = 1020; Height = 820; MinWidth = 840; MinHeight = 540;
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 28);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.42, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.58, GridUnitType.Star) });
        var left = new StackPanel();
        var right = new StackPanel();
        var leftCard = TrueBimUi.CreateSectionCard("Область поиска", left);
        leftCard.Margin = new Thickness(0, 0, 12, 0);
        var rightCard = TrueBimUi.CreateSectionCard("Семейства отверстий", right);
        Grid.SetColumn(rightCard, 1);
        grid.Children.Add(leftCard); grid.Children.Add(rightCard);
        Field(left, "Связь Revit", links);
        Field(left, "Вид или этаж основной модели", scopes);
        Field(left, "Поиск по категориям связи", search);
        search.TextChanged += (_, _) => FilterCategories();
        left.Children.Add(new ScrollViewer
        {
            Height = 130, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = categories,
            Background = TrueBimBrushes.SurfaceAlt, Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 10)
        });
        gap.Text = settings.Gap;
        pipe.Text = settings.MinimumPipe;
        duct.Text = settings.MinimumDuct;
        step.Text = settings.Step;
        insulation.IsChecked = settings.IncludeInsulation;
        Pair(left, "Трубы от, мм", pipe, "Воздуховоды от, мм", duct);
        Pair(left, "Зазор на сторону, мм", gap, "Шаг округления, мм", step);
        left.Children.Add(insulation);
        left.Children.Add(Hint("Для труб — номинальный диаметр, для воздуховодов — диаметр или большая сторона. Округление вверх. 0 отключает порог или округление."));
        foreach (var input in new[] { pipe, duct, gap, step })
            input.TextChanged += (_, _) => Status("", false);
        foreach (Slot slot in Enum.GetValues(typeof(Slot))) AddSelector(right, slot);
        right.Children.Add(Hint("RFA загружает семейство при создании. Без выбранного типа проходы будут пропущены."));
        right.Children.Add(Hint("Если вырезы под трубы касаются или пересекаются, команда создаст одно прямоугольное отверстие с заданным зазором на сторону."));
        Field(right, "Раздел связи", section);
        parameter.IsEditable = true;
        parameter.Text = settings.Parameter;
        Field(right, "Текстовый параметр экземпляра для раздела", parameter);
        right.Children.Add(Hint("Можно ввести имя параметра вручную. Если запись невозможна, отверстие не создаётся."));
        links.SelectionChanged += (_, _) =>
        {
            if (updating || LinkId == null) return;
            RememberLink();
            loadedLink = null;
            categories.Children.Clear();
            section.Clear();
            search.Clear();
            request(OpeningAction.Link);
        };
        var history = TrueBimUi.CreateSecondaryButton("История", TrueBimIcon.Logs, (_, _) => HistoryRequested?.Invoke());
        history.ToolTip = "Открыть отчёты об отверстиях для этого проекта на этом компьютере.";
        var refresh = TrueBimUi.CreateSecondaryButton("Обновить списки", TrueBimIcon.Refresh, (_, _) =>
        {
            Capture();
            request(OpeningAction.Refresh);
        });
        refresh.ToolTip = "Заново прочитать связи, категории, виды, уровни и семейства проекта.";
        var cancel = TrueBimUi.CreateSecondaryButton("Закрыть", TrueBimIcon.Close, (_, _) => Close());
        var apply = TrueBimUi.CreatePrimaryButton("Создать отверстия", TrueBimIcon.Cut, (_, _) => Accept());
        ApplyTrueBimShell(TrueBimUi.CreateHeader("Отверстия по связи ИОС",
            "Можно работать в модели, оставив окно открытым. Создание отверстий отменяется в Revit за один шаг.", TrueBimIcon.Cut),
            null, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = grid },
            null, TrueBimUi.CreateFooter(message, history, refresh, cancel, apply));
    }

    private static ComboBox Combo() => new() { Style = TrueBimStyles.CreateComboBoxStyle(), MinWidth = 0, MaxDropDownHeight = 340 };
    private static TextBox Input(string text) => new() { Text = text, Style = TrueBimStyles.CreateTextBoxStyle() };
    private static TextBlock Hint(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap,
        FontSize = TrueBimTheme.FontSize, Foreground = TrueBimBrushes.TextSecondary, Margin = new Thickness(0, 0, 0, 6) };
    private static void Field(StackPanel panel, string label, FrameworkElement control)
    {
        panel.Children.Add(TrueBimUi.CreateFieldLabel(label));
        control.Margin = new Thickness(0, 0, 0, 8);
        panel.Children.Add(control);
    }

    private static void SelectFile(ComboBox combo, FamilyChoice choice)
    {
        var items = (IList<FamilyChoice>)combo.ItemsSource;
        if (combo.SelectedItem is FamilyChoice { File: not null } previous) items.Remove(previous);
        items.Add(choice);
        combo.SelectedItem = choice;
    }

    private void AddSelector(StackPanel panel, Slot slot)
    {
        var combo = selectors[slot] = Combo();
        combo.SelectionChanged += (_, _) => combo.ToolTip = combo.SelectedItem?.ToString();
        var row = new DockPanel();
        var browse = TrueBimUi.CreateSecondaryButton("RFA", TrueBimIcon.Open, (_, _) =>
        {
            if (combo.ItemsSource == null) { Status("Обновите списки проекта."); return; }
            var dialog = new OpenFileDialog { Filter = "Семейство Revit (*.rfa)|*.rfa", CheckFileExists = true };
            if (dialog.ShowDialog(this) != true) return;
            var choice = new FamilyChoice(Path.GetFileName(dialog.FileName), File: dialog.FileName);
            SelectFile(combo, choice);
        }, minWidth: 75);
        DockPanel.SetDock(browse, Dock.Right);
        browse.Margin = new Thickness(6, 0, 0, 0);
        row.Children.Add(browse); row.Children.Add(combo);
        Field(panel, OpeningPlacement.Label(slot), row);
    }

    private static void Pair(StackPanel panel, string a, TextBox first, string b, TextBox second)
    {
        var row = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        var left = new StackPanel { Margin = new Thickness(0, 0, 5, 0) };
        var right = new StackPanel { Margin = new Thickness(5, 0, 0, 0) };
        Field(left, a, first);
        Field(right, b, second);
        row.Children.Add(left);
        row.Children.Add(right);
        panel.Children.Add(row);
    }

    public void ShowCatalog(OpeningCatalog catalog)
    {
        updating = true;
        try
        {
            links.ItemsSource = catalog.Links;
            links.SelectedItem = catalog.Links.FirstOrDefault(l => l.Id == settings.Link)
                ?? (settings.Link == null ? catalog.Links.FirstOrDefault() : null);
            scopes.ItemsSource = catalog.Scopes;
            scopes.SelectedItem = catalog.Scopes.FirstOrDefault(s => s.Id == (settings.Scope ?? catalog.ActiveView))
                ?? (settings.Scope == null ? catalog.Scopes.FirstOrDefault() : null);
            parameter.ItemsSource = catalog.Parameters;
            parameter.Text = settings.Parameter;
            foreach (var pair in selectors)
            {
                var combo = pair.Value;
                combo.ItemsSource = new System.Collections.ObjectModel.ObservableCollection<FamilyChoice>(catalog.Families[pair.Key]);
                combo.SelectedIndex = 0;
                if (settings.Families.TryGetValue(pair.Key, out var saved))
                {
                    var existing = catalog.Families[pair.Key].FirstOrDefault(c => c.SymbolId == saved.SymbolId);
                    if (saved.File != null)
                    {
                        SelectFile(combo, saved);
                    }
                    else if (existing != null) combo.SelectedItem = existing;
                    else Status("Выбранный тип удалён. Проверьте семейства.");
                }
                else if (catalog.Defaults.TryGetValue(pair.Key, out var preferred)) combo.SelectedItem = preferred;
            }
            loadedLink = null;
            categories.Children.Clear();
            if (LinkId == null) Status("Сохранённая связь недоступна. Выберите другую.");
            else if (scopes.SelectedItem == null) Status("Выберите вид или этаж заново.");
        }
        finally { updating = false; }
    }

    public void ShowLink(LinkContents contents)
    {
        loadedLink = LinkId!;
        settings.Links.TryGetValue(loadedLink, out var saved);
        section.Text = saved?.Section ?? contents.Title;
        search.Text = saved?.Search ?? "";
        categories.Children.Clear();
        foreach (var item in contents.Categories)
            categories.Children.Add(new CheckBox
            {
                Content = item.Label, Tag = item.Id, IsChecked = saved?.Categories?.Contains(item.Id) ?? item.Default,
                Style = TrueBimStyles.CreateCheckBoxStyle(), Margin = new Thickness(0, 3, 0, 3)
            });
        FilterCategories();
    }

    public void UseLoadedFamilies(OpeningReport report)
    {
        foreach (var pair in report.Loaded)
        {
            var combo = selectors[pair.Key];
            var previous = (FamilyChoice)combo.SelectedItem;
            if (previous.SymbolId == pair.Value.SymbolId) continue;
            var loaded = pair.Value with { File = previous.File };
            SelectFile(combo, loaded);
        }
    }

    private long[] SelectedCategories() => categories.Children.Cast<CheckBox>()
        .Where(c => c.IsChecked == true).Select(c => (long)c.Tag).ToArray();

    private void RememberLink()
    {
        if (loadedLink != null)
            settings.Links[loadedLink] = new LinkSettings(section.Text, search.Text, SelectedCategories());
    }

    public void Capture()
    {
        RememberLink();
        if (LinkId != null) settings.Link = LinkId;
        if (scopes.SelectedItem is OpeningItem item) settings.Scope = item.Id;
        settings.Gap = gap.Text;
        settings.MinimumPipe = pipe.Text;
        settings.MinimumDuct = duct.Text;
        settings.Step = step.Text;
        settings.IncludeInsulation = insulation.IsChecked == true;
        settings.Parameter = parameter.Text;
        foreach (var pair in selectors)
            if (pair.Value.SelectedItem is FamilyChoice choice) settings.Families[pair.Key] = choice;
    }

    public void Status(string text, bool error = true)
    {
        message.Foreground = error ? TrueBimBrushes.Danger : TrueBimBrushes.TextSecondary;
        message.Text = text;
    }

    private void FilterCategories()
    {
        foreach (CheckBox box in categories.Children)
            box.Visibility = box.Content.ToString()!.IndexOf(search.Text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0
                ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    }

    private void Accept()
    {
        if (loadedLink == null || LinkId != loadedLink) { Status("Выберите связь и обновите списки."); return; }
        if (SelectedCategories().Length == 0) { Status("Отметьте хотя бы одну категорию связи."); return; }
        if (!OpeningRules.TryGap(gap.Text, out var clearance)) { Status("Укажите зазор от 0 мм."); return; }
        if (!OpeningRules.TryGap(pipe.Text, out var pipeMm)) { Status("Укажите диаметр трубы от 0 мм."); return; }
        if (!OpeningRules.TryGap(duct.Text, out var ductMm)) { Status("Укажите размер воздуховода от 0 мм."); return; }
        if (!OpeningRules.TryGap(step.Text, out var stepMm)) { Status("Укажите шаг округления от 0 мм."); return; }
        if (scopes.SelectedItem == null) { Status("Выберите вид или этаж."); return; }
        if (string.IsNullOrWhiteSpace(section.Text) || string.IsNullOrWhiteSpace(parameter.Text))
        { Status("Задайте раздел и параметр для записи."); return; }
        Capture();
        if (settings.Families.Values.All(f => f.File == null && f.SymbolId == null))
        { Status("Выберите хотя бы одно семейство."); return; }
        Sizes = new OpeningSizes(clearance, pipeMm, ductMm, stepMm, settings.IncludeInsulation);
        request(OpeningAction.Create);
    }
}
#endif
