using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.App.Modules.Acoustics;

internal sealed partial class AcousticWindow
{
    private TextBox lookup = null!;
    private ComboBox statusFilter = null!, graphMode = null!, detailMode = null!;
    private TextBlock summary = null!, selectedCaption = null!;
    private TextBox details = null!;
    private OctaveChart chart = null!;
    private WrapPanel jump = null!;
    private string? lastResultKey;

    private void BuildOutput()
    {
        results = Table(output, false, false, ("Status", "Решение", 182), ("Name", "Источник", 182), ("Receiver", "Приёмник", 182),
            ("Total", "Сумма, дБА", 96), ("Limit", "Предел, дБА", 98), ("Margin", "Запас, дБ", 88), ("Critical", "Гц", 64),
            ("Rw", "Rw, дБ", 69), ("Ln", "Lnw, дБ", 78), ("AirA", "Возд., дБА", 93), ("Wm", "Wm, дБ", 78), ("Summary", "Проверка", 408));
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
        style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(8, 6, 2, 6)));
        void Tone(Verdict key, string text, string fill)
        {
            var trigger = new DataTrigger { Binding = new Binding(nameof(Assessment.Verdict)), Value = key };
            trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, new BrushConverter().ConvertFromString(text)));
            trigger.Setters.Add(new Setter(TextBlock.BackgroundProperty, new BrushConverter().ConvertFromString(fill)));
            style.Triggers.Add(trigger);
        }
        Tone(Verdict.Review, "#805300", "#FFF2C8");
        Tone(Verdict.Exceeded, "#95212F", "#FFE5E1");
        Tone(Verdict.Pass, "#166241", "#DEF5E9");
        ((DataGridTextColumn)results.Columns[0]).ElementStyle = style;
        results.SelectionMode = DataGridSelectionMode.Single;
        var view = new Grid();
        view.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        view.RowDefinitions.Add(new RowDefinition { Height = new GridLength(.78, GridUnitType.Star), MinHeight = 93 });
        view.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
        view.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        view.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.38, GridUnitType.Star), MinHeight = 148 });
        outputTab = new TabItem { Header = "Результат", Content = view };
        tabs.Items.Add(outputTab);

        var filter = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        lookup = Search(outputTab, "Номер, помещение или ID");
        Put(filter, lookup, Dock.Right);
        Put(filter, Label("Поиск  ", 13, TrueBimBrushes.TextSecondary), Dock.Right);
        statusFilter = Box();
        statusFilter.Width = 187;
        statusFilter.Margin = new Thickness(6, 0, 14, 0);
        AutomationProperties.SetName(statusFilter, "Фильтр по решению");
        Put(filter, statusFilter, Dock.Right);
        filter.Children.Add(summary = Label("Результат", 17, null, true));
        view.Children.Add(filter);
        Grid.SetRow(results, 1);
        view.Children.Add(results);
        var split = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Rows, Background = TrueBimBrushes.SurfaceAlt, Margin = new Thickness(0, 2, 0, 2),
            ToolTip = "Перетащите, чтобы изменить высоту таблицы"
        };
        Grid.SetRow(split, 2); view.Children.Add(split);
        var selection = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        jump = new WrapPanel();
        jump.Children.Add(Link("Пара", () => Jump(1), "Открыть ограждение и критерии выбранной пары"));
        jump.Children.Add(Link("Пути", () => Jump(4), "Проверить обходные пути, каналы, фон и максимальный уровень"));
        jump.Children.Add(Link("Проверка", () => Jump(5), "Открыть исходные данные и обоснование"));
        Put(selection, jump, Dock.Right);
        selection.Children.Add(selectedCaption = Label("", 15, null, true));
        Grid.SetRow(selection, 3); view.Children.Add(selection);

        var analysis = new Grid();
        analysis.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        analysis.ColumnDefinitions.Add(new ColumnDefinition());
        var graph = new DockPanel();
        graphMode = Box();
        graphMode.ItemsSource = new[] { "Шум в приёмнике по октавам", "Расчётная звукоизоляция R′" };
        graphMode.SelectedIndex = 0;
        AutomationProperties.SetName(graphMode, "Выбор графика");
        Put(graph, graphMode, Dock.Top);
        graph.Children.Add(chart = new OctaveChart { Margin = new Thickness(3, 10, 4, 0) });
        var graphPanel = PanelBox(graph, 8);
        graphPanel.Margin = new Thickness(0, 0, 6, 0);
        analysis.Children.Add(graphPanel);

        var info = new DockPanel();
        detailMode = Box();
        detailMode.ItemsSource = new[] { "Что проверить", "Ход расчёта", "Подбор защиты", "Весь расчёт" };
        detailMode.SelectedIndex = 0;
        AutomationProperties.SetName(detailMode, "Подробности результата");
        Put(info, detailMode, Dock.Top);
        details = new TextBox
        {
            IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap, FontSize = 13.5,
            Padding = new Thickness(2, 7, 4, 3), BorderThickness = new Thickness(0), Background = Brushes.Transparent
        };
        info.Children.Add(details);
        var infoPanel = PanelBox(info, 9);
        infoPanel.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(infoPanel, 1); analysis.Children.Add(infoPanel);
        Grid.SetRow(analysis, 4); view.Children.Add(analysis);
        statusFilter.SelectionChanged += (_, _) => FilterResults();
        lookup.TextChanged += (_, _) => FilterResults();
        graphMode.SelectionChanged += (_, _) => ShowSelection();
        detailMode.SelectionChanged += (_, _) => ShowSelection();
        results.SelectionChanged += (sender, e) =>
        {
            if (e.OriginalSource != results) return;
            selectedResult = results.SelectedItem as Assessment;
            if (selectedResult != null) lastResultKey = selectedResult.Pair.Key;
            ShowSelection();
        };
    }

    private void ShowResults()
    {
        string? previous = lastResultKey;
        int choice = statusFilter.SelectedIndex;
        results.ItemsSource = new ListCollectionView(output);
        statusFilter.ItemsSource = new[]
        {
            $"Все решения  ·  {output.Count}",
            $"Превышение  ·  {output.Count(r => r.Verdict == Verdict.Exceeded)}",
            $"Уточнить  ·  {output.Count(r => r.Verdict == Verdict.Review)}",
            $"Соответствуют  ·  {output.Count(r => r.Verdict == Verdict.Pass)}"
        };
        statusFilter.SelectedIndex = Math.Max(0, choice);
        tabs.SelectedItem = outputTab;
        FilterResults();
        var match = output.FirstOrDefault(x => x.Pair.Key == previous);
        if (match != null && results.Items.Contains(match))
        {
            results.SelectedItem = match;
            results.ScrollIntoView(match);
        }
        UpdateActions();
    }

    private void FilterResults()
    {
        if (results.ItemsSource is not ListCollectionView list) return;
        string q = lookup.Text.Trim();
        var mode = statusFilter.SelectedIndex;
        list.Filter = item =>
        {
            var a = (Assessment)item;
            if (mode == 1 && a.Verdict != Verdict.Exceeded || mode == 2 && a.Verdict != Verdict.Review || mode == 3 && a.Verdict != Verdict.Pass) return false;
            return q.Length == 0 || (a.Name + " " + a.Receiver + " " + a.Pair.Key + " " + a.Pair.Element).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
        };
        summary.Text = list.Count == output.Count ? $"Результат  ·  {list.Count}" : $"Найдено {list.Count} из {output.Count}";
        if (list.Count > 0 && results.SelectedIndex < 0) results.SelectedIndex = 0;
        ShowSelection();
    }

    private void ShowSelection()
    {
        var row = selectedResult;
        chart.Show(row, graphMode.SelectedIndex == 1);
        jump.IsEnabled = row != null;
        selectedCaption.Text = row == null ? "Нет совпадений. Измените фильтр или поиск." :
            $"{row.Name} → {row.Receiver}   ·   {row.Pair.Kind}";
        selectedCaption.ToolTip = row == null ? null : $"{row.Name} → {row.Receiver}\n{row.Pair.Kind} · {row.Pair.Key}";
        if (row == null) { details.Clear(); return; }
        var lines = new List<string>();
        switch (detailMode.SelectedIndex)
        {
            case 1:
                lines.AddRange(row.Details);
                break;
            case 2:
                lines.AddRange(row.Advice.Distinct());
                if (lines.Count == 0) lines.Add("Варианты не подобраны. Проверьте критерии, расчётные уровни и характеристики систем защиты.");
                break;
            case 3:
                lines.AddRange(row.Lines());
                break;
            default:
                if (row.Margin >= 0) lines.Add($"Наименьший запас {Spectrum.F(row.Margin)} дБ при {row.Critical} Гц.");
                if (row.Failures.Count > 0 && row.Gaps.Count > 0) lines.Add("* Есть превышение при неполных или условных данных.");
                lines.AddRange(row.Failures.Distinct().Select(s => "Превышение · " + s));
                lines.AddRange(row.Gaps.Distinct().Select(s => "•  " + s));
                lines.Add(row.Lines().Last());
                if (row.JournalNote.Length > 0) lines.Add(row.JournalNote);
                break;
        }
        details.Text = string.Join(detailMode.SelectedIndex == 0 ? Environment.NewLine + Environment.NewLine : Environment.NewLine, lines);
        details.ScrollToHome();
    }

    private void Jump(int index)
    {
        if (selectedResult == null || !CommitTables()) return;
        var tab = (TabItem)tabs.Items[index];
        pageSearch[tab].Clear();
        tabs.SelectedItem = tab;
        var table = pageTables[tab];
        table.SelectedItem = selectedResult.Pair;
        table.ScrollIntoView(selectedResult.Pair);
        table.Focus();
    }
}
