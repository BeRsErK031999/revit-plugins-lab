using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;
using Grid = System.Windows.Controls.Grid;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed class PlanWindow : Window
{
    private sealed record Option(ElementType Type)
    {
        public override string ToString() => $"{Type.FamilyName} · {Type.Name}";
    }

    private sealed record Row(PlanRule Rule, Grid Container, CheckBox Enabled, ComboBox Type, TextBox Filter);

    private readonly PlanContext plan;
    private readonly List<Row> rows = [];
    private readonly ComboBox mode = new() { ItemsSource = new[] { "Маркировочный", "Кладочный" }, Width = 165 };
    private readonly ComboBox sample = new() { MinWidth = 210, MaxWidth = 420, IsTextSearchEnabled = true };
    private readonly ComboBox corridorSource = new()
    {
        MinWidth = 210, MaxWidth = 420, IsTextSearchEnabled = true,
        ToolTip = "При автоматическом поиске учитываются совпадающие цепочки на листах этого уровня. " +
            "Если планы расходятся, опору определяет геометрия. Числа и марки размещаются заново."
    };
    private readonly ComboBox apartment = new() { Width = 290 };
    private readonly CheckBox entries = new()
    {
        Content = "Подписать «Кв.» у новых входных дверей со стороны МОП (текст)",
        ToolTip = "Номер берётся из помещения квартиры. Текст не обновляется при перенумерации."
    };
    private readonly ComboBox dimensionType = new() { MinWidth = 250, MaxWidth = 340 };
    private readonly CheckBox selected = new();
    private readonly CheckBox everyFloor = new() { Content = "Отметка на каждом полу, в том числе на одинаковой высоте" };
    private readonly CheckBox belowCut = new()
    {
        Content = "В кирпичных перегородках пропускать отверстия выше среза",
        ToolTip = "Проверяется низ отверстия по параметру «Смещение от уровня этажа». Снимите флажок для маркировки всех высот.",
        IsChecked = true
    };
    private readonly CheckBox pairedSlabs = new()
    {
        Content = "Одна марка на пару одинаковых отверстий в плите",
        ToolTip = "Одинаковая марка и габариты, в одном ряду до 4 мм на бумаге. Привязка к левому или нижнему отверстию.",
        IsChecked = true
    };
    private readonly CheckBox repeatDimensions = new() { Content = "Повторить линейные размеры образца на том же уровне" };
    private readonly CheckBox details = new() { Content = "Перенести также текст, линии, области и узлы на чистый план" };
    private readonly CheckBox revisions = new() { Content = "Включить неутверждённые облака изменений и их марки" };
    private readonly CheckBox separate = new()
    {
        Content = "Создать новый независимый план со всем оформлением образца",
        ToolTip = "Сохраняет графику линий и положение узлов. Текущий план останется без изменений."
    };
    public bool Separate => separate.Visibility == System.Windows.Visibility.Visible && separate.IsChecked == true;
    private readonly CheckBox grids = new() { Content = "Шаги осей и общий габарит", IsChecked = true };
    private readonly CheckBox walls = new() { Content = "Стены, привязки и проёмы" };
    private readonly CheckBox pick = new() { Content = "Внутренняя цепочка по трём точкам" };
    private readonly TextBox offset = new() { Text = "10", Width = 50 };
    private readonly TextBox spacing = new() { Text = "6", Width = 50 };
    private readonly TextBox facade = new() { Width = 150, ToolTip = "Часть имени типа наружной стены. Очистите для расчёта только по срезу." };
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, Foreground = TrueBimBrushes.Danger };
    private readonly StackPanel rules = new();
    private readonly List<ViewPlan> samples;
    public PlanSettings? Settings { get; private set; }

    public PlanWindow(PlanContext plan)
    {
        this.plan = plan;
        var view = plan.View;
        Title = "TrueBIM · Оформление планов";
        Width = 860;
        MinWidth = 800;
        Height = Math.Min(820, SystemParameters.WorkArea.Height * 0.9);
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        TrueBimWindowChrome.Apply(this);
        selected.Content = $"Только выделенные ({plan.Selection.Count})";
        selected.IsEnabled = plan.Selection.Count > 0;
        selected.IsChecked = selected.IsEnabled;
        samples = new FilteredElementCollector(plan.Document).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
            .Where(p => p.Id != view.Id && !p.IsTemplate && p.ViewType == ViewType.FloorPlan &&
                p.Scale == view.Scale && p.RightDirection.IsAlmostEqualTo(view.RightDirection))
            .OrderByDescending(p => p.GenLevel?.Id == view.GenLevel?.Id).ThenBy(p => p.Name).ToList();
        sample.Items.Add("Расставить по правилам");
        foreach (var p in samples) sample.Items.Add(p.Name);
        sample.SelectedIndex = 0;
        corridorSource.Items.Add("По геометрии модели");
        corridorSource.Items.Add("Автоматически по листам уровня");
        foreach (var p in samples.Where(p => p.GenLevel?.Id == view.GenLevel.Id)) corridorSource.Items.Add(p.Name);
        corridorSource.SelectedIndex = 0;
        var clean = PlanDetails.CanTransfer(view);
        revisions.ToolTip = "Revit может предупредить о повторяющихся марках. Утверждённые облака не переносятся.";
        void ChangeSource()
        {
            rules.Visibility = sample.SelectedIndex == 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            bool sameLevel = sample.SelectedIndex > 0 && samples[sample.SelectedIndex - 1].GenLevel?.Id == view.GenLevel.Id &&
                selected.IsChecked != true;
            separate.IsChecked = false;
            separate.Visibility = sameLevel && samples[sample.SelectedIndex - 1].CanViewBeDuplicated(ViewDuplicateOption.AsDependent)
                ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            repeatDimensions.Visibility = sameLevel ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            repeatDimensions.IsChecked = sameLevel;
            details.Visibility = sameLevel && clean ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            details.IsChecked = false;
            revisions.IsChecked = false;
            revisions.Visibility = System.Windows.Visibility.Collapsed;
        }
        sample.SelectionChanged += (_, _) => ChangeSource();
        selected.Checked += (_, _) => ChangeSource();
        selected.Unchecked += (_, _) => ChangeSource();

        var types = new FilteredElementCollector(plan.Document).WhereElementIsElementType()
            .Where(e => e is FamilySymbol or DimensionType).Cast<ElementType>().ToList();
        var dimensions = types.OfType<DimensionType>().Where(d => d.StyleType == DimensionStyleType.Linear)
            .OrderBy(d => d.Name).ToArray();
        dimensionType.Items.Add("Размер по умолчанию");
        foreach (var d in dimensions) dimensionType.Items.Add(new Option(d));
        dimensionType.SelectedIndex = 0;
        var parameters = plan.Visible.OfType<Room>().Take(10).SelectMany(r => r.Parameters.Cast<Parameter>())
            .Where(p => p.StorageType is StorageType.String or StorageType.Integer)
            .Select(p => p.Definition.Name).Distinct().OrderBy(n => n).ToArray();
        apartment.ItemsSource = parameters;
        apartment.SelectedItem = new[] { "• Группа помещений • Номер", "GP_23_НомерКв", "Номер квартиры", "GP_Номер квартиры" }
            .FirstOrDefault(parameters.Contains);

        var header = TrueBimUi.CreateHeader("Оформление планов", $"{view.Name}   ·   1:{view.Scale}", TrueBimIcon.AutoTags);
        var clear = TrueBimUi.CreateSecondaryButton("Только внутренняя цепочка", TrueBimIcon.AutoDimensions, (_, _) =>
        {
            sample.SelectedIndex = 0;
            foreach (var row in rows) row.Enabled.IsChecked = false;
            walls.IsChecked = false;
            grids.IsChecked = false;
            pick.IsChecked = true;
        });
        var bar = TrueBimUi.CreateCommandBar(mode, selected, clear);
        var body = new StackPanel();
        var tags = new StackPanel();
        tags.Children.Add(TrueBimUi.CreateCommandBar(Label("Оформление"), sample));
        tags.Children.Add(Label("Для повторения ручной расстановки выберите готовый вид того же уровня. Для нового плана оставьте правила."));
        tags.Children.Add(rules);
        rules.Children.Add(Label("Фильтр по семейству или типу. Варианты через |, исключения с !. Пустое поле охватывает все типы."));
        foreach (var rule in PlanRules.All) AddRow(rule, types);
        var noTypes = rows.Where(r => !r.Enabled.IsEnabled).ToList();
        if (noTypes.Count > 0)
        {
            var missing = new StackPanel();
            foreach (var row in noTypes)
            {
                rules.Children.Remove(row.Container);
                missing.Children.Add(row.Container);
            }
            rules.Children.Add(new Expander { Header = "Категории без загруженных марок", Content = missing });
        }
        rules.Children.Add(TrueBimUi.CreateCommandBar(Label("Номер квартиры из параметра"), apartment));
        entries.IsChecked = apartment.SelectedIndex >= 0;
        rules.Children.Add(entries);
        rules.Children.Add(belowCut);
        rules.Children.Add(pairedSlabs);
        var spotRule = rows.First(r => r.Rule.Role == PlanRole.Elevation);
        everyFloor.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding("IsChecked") { Source = spotRule.Enabled });
        rules.Children.Add(everyFloor);
        body.Children.Add(TrueBimUi.CreateSectionCard("Марки и отметки", tags));

        var chains = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        chains.Children.Add(TrueBimUi.CreateCommandBar(walls, grids));
        if (plan.Walls.Any(w => PlanLayout.MatchesFilter(w.Name, "облицовочн"))) facade.Text = "облицовочн";
        var facadeRow = TrueBimUi.CreateCommandBar(Label("Наружный ряд по типу стены"), facade, Label("Пусто — по срезу"));
        facadeRow.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding("IsChecked") { Source = walls });
        chains.Children.Add(facadeRow);
        var corridorRow = TrueBimUi.CreateCommandBar(Label("Привязки в коридорах"), corridorSource);
        void UpdateCorridorRow() => corridorRow.Visibility =
            walls.IsChecked == true && selected.IsChecked != true && sample.SelectedIndex == 0 &&
            corridorSource.Items.Count > 2 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        sample.SelectionChanged += (_, _) => UpdateCorridorRow();
        walls.Checked += (_, _) => UpdateCorridorRow();
        walls.Unchecked += (_, _) => UpdateCorridorRow();
        selected.Checked += (_, _) => UpdateCorridorRow();
        selected.Unchecked += (_, _) => UpdateCorridorRow();
        UpdateCorridorRow();
        chains.Children.Add(corridorRow);
        chains.Children.Add(TrueBimUi.CreateCommandBar(pick, Label("Начало, конец и положение линии размера")));
        chains.Children.Add(TrueBimUi.CreateCommandBar(dimensionType, Label("Отступ, мм"), offset, Label("Шаг, мм"), spacing));
        chains.Children.Add(Label("Отступ от фасада и шаг между рядами заданы в мм на бумаге. Если числа пересекаются, ряд сдвигается наружу."));
        var chainPanel = new StackPanel();
        chainPanel.Children.Add(repeatDimensions);
        chainPanel.Children.Add(details);
        chainPanel.Children.Add(revisions);
        details.Checked += (_, _) => revisions.Visibility = System.Windows.Visibility.Visible;
        details.Unchecked += (_, _) =>
        {
            revisions.IsChecked = false;
            revisions.Visibility = System.Windows.Visibility.Collapsed;
        };
        details.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding("IsChecked") { Source = repeatDimensions });
        repeatDimensions.Unchecked += (_, _) => details.IsChecked = false;
        chainPanel.Children.Add(chains);
        repeatDimensions.Checked += (_, _) => chains.IsEnabled = false;
        repeatDimensions.Unchecked += (_, _) => chains.IsEnabled = true;
        ChangeSource();
        var chainCard = TrueBimUi.CreateSectionCard("Размерные цепочки", chainPanel);
        var apply = TrueBimUi.CreatePrimaryButton("Показать на плане", TrueBimIcon.Preview, (_, _) => Accept());
        var previewContent = apply.Content;
        tags.Children.Add(separate);
        separate.Checked += (_, _) =>
        {
            repeatDimensions.IsChecked = true;
            details.IsChecked = false;
            chainCard.Visibility = System.Windows.Visibility.Collapsed;
            apply.Content = "Создать отдельный план";
        };
        separate.Unchecked += (_, _) =>
        {
            chainCard.Visibility = System.Windows.Visibility.Visible;
            apply.Content = previewContent;
        };
        chainCard.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(chainCard);
        var cancel = TrueBimUi.CreateSecondaryButton("Отмена", TrueBimIcon.Close);
        cancel.IsCancel = true;
        apply.IsDefault = true;
        var footer = TrueBimUi.CreateFooter(message, cancel, apply);
        Content = TrueBimUi.CreateWindowShell(header, bar,
            new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, null, footer);

        mode.SelectionChanged += (_, _) =>
        {
            var masonry = mode.SelectedIndex == 1;
            walls.IsChecked = masonry;
            foreach (var row in rows)
            {
                row.Container.Visibility = row.Rule.Applies(masonry) ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
                if (row.Rule.Role == PlanRole.Door)
                {
                    SelectType(row, masonry ? "марка проема|марка проёма" : "маркировка типоразмера|марка типоразмера");
                    var masonryFilter = PlanRules.MasonryDoorFilter;
                    if (row.Filter.Text == row.Rule.Filter || row.Filter.Text == masonryFilter)
                        row.Filter.Text = masonry ? masonryFilter : row.Rule.Filter;
                }
            }
            ((FrameworkElement)apartment.Parent).Visibility = masonry ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
            entries.Visibility = ((FrameworkElement)apartment.Parent).Visibility;
            belowCut.Visibility = pairedSlabs.Visibility = masonry ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            var missing = rules.Children.OfType<Expander>().FirstOrDefault();
            if (missing != null)
                missing.Visibility = rows.Any(r => !r.Enabled.IsEnabled && r.Rule.Applies(masonry))
                    ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        };
        mode.SelectedIndex = view.Name.IndexOf("кладоч", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0;
        if (mode.SelectedIndex == 1) offset.Text = "15";
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        Foreground = TrueBimBrushes.TextSecondary, Margin = new Thickness(0, 2, 0, 4)
    };

    private void AddRow(PlanRule rule, List<ElementType> types)
    {
        var matches = types.Where(t => rule.Role == PlanRole.Elevation
                ? t is DimensionType { StyleType: DimensionStyleType.SpotElevation }
                : PlanContext.CategoryOf(t) == rule.Tag)
            .Select(t => new Option(t)).OrderBy(t => t.ToString()).ToList();
        var enabled = new CheckBox { Content = rule.Title, IsEnabled = matches.Count > 0, VerticalAlignment = VerticalAlignment.Center };
        if (rule.Role == PlanRole.Floor)
            enabled.ToolTip = rule.Host == BuiltInCategory.OST_Floors
                ? "Марка читается с перекрытия. Если один пол проходит через несколько помещений, в каждом будет своя марка."
                : "Тип пола записан в параметрах помещения. Используйте семейство марки помещения, которое читает этот параметр.";
        if (rule.Role == PlanRole.Elevation)
            enabled.ToolTip = "Отметки полов в МОП и лестничных площадок. Учитываются и скрытые на плане помещения этого этажа.";
        var combo = new ComboBox { Margin = new Thickness(0, 0, 8, 0), IsEnabled = enabled.IsEnabled };
        if (matches.Count == 0) combo.Items.Add("Нет загруженных типов");
        else combo.ItemsSource = matches;
        combo.SelectedIndex = 0;
        var filter = new TextBox { Text = rule.Filter, ToolTip = "Часть имени семейства или типа", IsEnabled = enabled.IsEnabled };
        combo.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding("IsChecked") { Source = enabled });
        filter.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding("IsChecked") { Source = enabled });
        combo.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("Text") { Source = combo });
        var line = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(202) });
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
        line.Children.Add(enabled);
        Grid.SetColumn(combo, 1);
        Grid.SetColumn(filter, 2);
        line.Children.Add(combo);
        line.Children.Add(filter);
        var row = new Row(rule, line, enabled, combo, filter);
        rows.Add(row);
        rules.Children.Add(line);
        var hint = rule.Role switch
        {
            PlanRole.Wall => "стена · (рамка) марка типа",
            PlanRole.Room => "помещение · номер",
            PlanRole.Floor when rule.Host == BuiltInCategory.OST_Floors => ") пол · маркировка",
            _ => rule.Hint
        };
        var preferred = SelectType(row, hint);
        if (!preferred && rule.Host == BuiltInCategory.OST_Rooms)
            SelectType(row, "помещение · номер");
        enabled.IsChecked = enabled.IsEnabled && rule.Role != PlanRole.Panel &&
            (rule.Role switch
            {
                PlanRole.Apartment => preferred && apartment.SelectedIndex >= 0,
                PlanRole.FireRating => preferred,
                PlanRole.Floor when rule.Host == BuiltInCategory.OST_Rooms => preferred &&
                    !rows.Any(r => r.Rule.Role == PlanRole.Floor && r.Rule.Host == BuiltInCategory.OST_Floors && r.Enabled.IsChecked == true),
                PlanRole.Shaft when rule.Host == BuiltInCategory.OST_Rooms => preferred,
                _ => true
            });
    }

    private static bool SelectType(Row row, string hint)
    {
        if (hint.Length == 0) return false;
        var match = hint.Split('|').Select(term => row.Type.Items.OfType<Option>()
            .FirstOrDefault(o => o.ToString().IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0))
            .FirstOrDefault(o => o != null);
        if (match == null) return false;
        row.Type.SelectedItem = match;
        return true;
    }

    private void Accept()
    {
        var source = sample.SelectedIndex > 0 ? samples[sample.SelectedIndex - 1] : null;
        var choices = rows.Where(r => source == null && r.Container.Visibility == System.Windows.Visibility.Visible && r.Enabled.IsChecked == true)
            .Select(r => new TagChoice(r.Rule, ((Option)r.Type.SelectedItem).Type, r.Filter.Text.Trim())).ToList();
        if (choices.Count(c => c.Rule.Role == PlanRole.Floor) > 1)
        {
            message.Text = "Оставьте один источник марки покрытия — пол или помещение.";
            return;
        }
        if (choices.Any(c => c.Rule.Role == PlanRole.Apartment) && apartment.SelectedItem == null)
        {
            message.Text = "Выберите параметр с номером квартиры.";
            return;
        }
        if (source == null && choices.Count == 0 && grids.IsChecked != true && walls.IsChecked != true && pick.IsChecked != true)
        {
            message.Text = "Выберите марки или размерные цепочки.";
            return;
        }
        bool copy = repeatDimensions.IsChecked == true;
        int first = 10, step = 6;
        if (!copy && (!int.TryParse(offset.Text, out first) || first is < 1 or > 100 ||
            !int.TryParse(spacing.Text, out step) || step is < 1 or > 100))
        {
            message.Text = "Укажите отступ и шаг от 1 до 100 мм целыми числами.";
            return;
        }
        var transfer = copy && details.Visibility == System.Windows.Visibility.Visible && details.IsChecked == true;
        bool corridor = !copy && source == null && selected.IsChecked != true && walls.IsChecked == true;
        Settings = new(choices, apartment.Text, selected.IsChecked == true, !copy && grids.IsChecked == true,
            !copy && walls.IsChecked == true, !copy && pick.IsChecked == true, (dimensionType.SelectedItem as Option)?.Type as DimensionType,
            first, step, source, copy, everyFloor.IsChecked == true, facade.Text.Trim(),
            transfer, transfer && revisions.IsChecked == true,
            source == null && mode.SelectedIndex == 0 && entries.IsChecked == true && apartment.SelectedIndex >= 0 &&
            choices.Any(c => c.Rule.Role == PlanRole.Door),
            mode.SelectedIndex == 1 && belowCut.IsChecked == true,
            mode.SelectedIndex == 1 && pairedSlabs.IsChecked == true,
            corridor && corridorSource.SelectedIndex > 1
                ? samples.FirstOrDefault(p => p.GenLevel?.Id == plan.View.GenLevel.Id &&
                    p.Name == (corridorSource.SelectedItem as string)) : null,
            corridor && corridorSource.SelectedIndex == 1);
        DialogResult = true;
    }
}
