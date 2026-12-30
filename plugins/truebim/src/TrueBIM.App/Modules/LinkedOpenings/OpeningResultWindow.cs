#if REVIT2022_OR_GREATER
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.App.Modules.LinkedOpenings;

internal sealed class OpeningResultWindow : TrueBimWindow
{
    private readonly ComboBox runs = new() { Style = TrueBimStyles.CreateComboBoxStyle(), Margin = new Thickness(0, 0, 0, 10) };
    private readonly TextBox text = new()
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Padding = TrueBimTheme.ControlPadding, BorderBrush = TrueBimBrushes.Border
    };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TabControl tabs = new() { Style = TrueBimStyles.CreateTabControlStyle() };
    private readonly TabItem created = new();
    private readonly TabItem skipped = new();
    private readonly DataGrid openings;
    private readonly DataGrid failures;
    private readonly Button copy;
    private readonly Button export;
    private OpeningResult? selected;

    public OpeningResultWindow(Window owner, List<OpeningEntry> entries, OpeningResult? latest, Action<OpeningRow> navigate)
    {
        Owner = owner;
        Title = "Отверстия по связи ИОС";
        MinWidth = 610; MinHeight = 420;
        Width = Math.Min(740, Math.Max(MinWidth, SystemParameters.WorkArea.Width / 2 - 60));
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        copy = TrueBimUi.CreateSecondaryButton("Копировать ID", TrueBimIcon.Copy, (_, _) => CopyIds());
        export = TrueBimUi.CreateSecondaryButton("Сохранить TXT", TrueBimIcon.Export, (_, _) => Export());
        var close = TrueBimUi.CreatePrimaryButton("Закрыть", TrueBimIcon.Check, (_, _) => Close());
        var header = TrueBimUi.CreateHeader(latest == null ? "История результатов" : "Результат",
            "Выберите запуск. После отмены в Revit или удаления элементов их ID останутся в отчёте.",
            latest?.Notes.Length > 0 ? TrueBimIcon.Warning : TrueBimIcon.Info);
        created.Content = openings = Table(true, navigate);
        skipped.Content = failures = Table(false, navigate);
        tabs.Items.Add(created);
        tabs.Items.Add(skipped);
        tabs.Items.Add(new TabItem { Header = "Полный отчёт", Content = text });
        foreach (TabItem tab in tabs.Items) tab.Padding = new Thickness(12, 6, 12, 6);
        Content = BuildShell(header, runs, tabs, status, TrueBimUi.CreateFooter(null, copy, export, close));
        runs.ItemsSource = entries;
        runs.SelectedIndex = 0;
        Display(entries[0], latest);
        runs.SelectionChanged += (_, _) =>
        {
            if (runs.SelectedItem is OpeningEntry entry) Display(entry, null);
        };
    }

    public void RevealModel()
    {
        if (!Owner.IsVisible) return;
        Owner.Hide();
        // Leave a manually positioned window (including a second monitor) where the user put it.
        var area = SystemParameters.WorkArea;
        double center = area.Left + area.Width / 2;
        if (WindowState == WindowState.Normal && area.Contains(Left, Top) &&
            Left < center && Left + ActualWidth > center && ActualWidth < area.Width)
            Left = area.Right - ActualWidth;
    }

    private static DataGrid Table(bool show, Action<OpeningRow> navigate)
    {
        var grid = new DataGrid
        {
            Style = TrueBimStyles.CreateDataGridStyle(), AutoGenerateColumns = false, IsReadOnly = true,
            CanUserAddRows = false, CanUserDeleteRows = false, CanUserReorderColumns = false,
            CanUserResizeRows = false, SelectionMode = DataGridSelectionMode.Single,
            RowHeight = double.NaN, MinRowHeight = 38, ColumnHeaderHeight = 32
        };
        var cell = new Style(typeof(TextBlock));
        cell.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        cell.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
        cell.Setters.Add(new Setter(MarginProperty, new Thickness(8, 4, 8, 4)));
        void Column(string title, string property, double weight) => grid.Columns.Add(new DataGridTextColumn
        {
            Header = title, Binding = new Binding(property) { TargetNullValue = "—" },
            ElementStyle = cell, Width = new DataGridLength(weight, DataGridLengthUnitType.Star)
        });
        if (show) Column("ID отверстия", nameof(OpeningRow.OpeningId), 1.1);
        Column("ID основы", nameof(OpeningRow.HostId), 1);
        Column("ID в связи", nameof(OpeningRow.Sources), 1.2);
        Column(show ? "Размер, мм" : "Причина", nameof(OpeningRow.Description), show ? 1.2 : 2.5);

        var button = new FrameworkElementFactory(typeof(Button));
        button.SetValue(StyleProperty, TrueBimStyles.CreateButtonStyle());
        button.SetValue(MarginProperty, new Thickness(4, 3, 4, 3));
        button.SetValue(Button.ContentProperty, show ? "Показать в 3D" : "Выбрать основу");
        button.SetValue(ToolTipProperty, show
            ? "Открыть отдельный 3D-вид с рамкой вокруг отверстия и выделить его."
            : "Выделить конструкцию в основной модели по её ID.");
        button.AddHandler(Button.ClickEvent, new RoutedEventHandler((sender, _) =>
        {
            if (((Button)sender).DataContext is not OpeningRow row) return;
            grid.SelectedItem = row;
            navigate(row);
        }));
        grid.Columns.Add(new DataGridTemplateColumn
        {
            Width = 150, CellTemplate = new DataTemplate { VisualTree = button }, CanUserResize = false
        });
        return grid;
    }

    private void DisplayRows(IEnumerable<OpeningRow> rows)
    {
        var items = rows.ToLookup(row => row.OpeningId.HasValue);
        openings.ItemsSource = items[true].ToArray();
        failures.ItemsSource = items[false].ToArray();
        created.Header = $"Создано ({openings.Items.Count})";
        skipped.Header = $"Не создано ({failures.Items.Count})";
        created.IsEnabled = openings.Items.Count > 0;
        skipped.IsEnabled = failures.Items.Count > 0;
        tabs.SelectedIndex = created.IsEnabled ? 0 : skipped.IsEnabled ? 1 : 2;
    }

    private void Display(OpeningEntry entry, OpeningResult? latest)
    {
        try
        {
            selected = latest ?? entry.Read();
            DisplayRows(selected.NavigationRows());
            text.Text = selected.Format();
            text.ScrollToHome();
            copy.IsEnabled = selected.Created.Length > 0;
            export.IsEnabled = true;
            if (entry.Unsaved != null)
                Status("Не удалось записать историю. Сохраните TXT до закрытия команды.", true);
            else Status("Отчёт сохранён на этом компьютере. Открыть повторно можно через «История».");
        }
        catch (Exception)
        {
            selected = null;
            DisplayRows(Array.Empty<OpeningRow>());
            text.Clear();
            copy.IsEnabled = export.IsEnabled = false;
            Status("Не удалось прочитать отчёт. Выберите другой запуск.", true);
        }
    }

    private void CopyIds()
    {
        if (selected == null || selected.Created.Length == 0) return;
        try
        {
            Clipboard.SetText(selected.ClipboardIds());
            Status($"Скопировано ID отверстий: {selected.Created.Length}.");
        }
        catch (Exception) { Status("Буфер обмена недоступен. Повторите копирование или сохраните TXT.", true); }
    }

    private void Export()
    {
        if (selected == null) return;
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "Сохранить отчёт об отверстиях", Filter = "Текстовый документ (*.txt)|*.txt",
                DefaultExt = ".txt", FileName = $"Отверстия {selected.Completed.LocalDateTime:yyyy-MM-dd HH-mm-ss}.txt"
            };
            if (dialog.ShowDialog(this) != true) return;
            selected.Export(dialog.FileName);
            Status("Отчёт сохранён в TXT.");
        }
        catch (Exception) { Status("Не удалось сохранить TXT. Проверьте доступ к папке или выберите другую.", true); }
    }

    public void Status(string value, bool error = false)
    {
        status.Foreground = error ? TrueBimBrushes.Danger : TrueBimBrushes.TextSecondary;
        status.Text = value;
    }
}
#endif
