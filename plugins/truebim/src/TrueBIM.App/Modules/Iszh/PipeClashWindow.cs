using System.Windows;
using System.Windows.Controls;
using Binding = System.Windows.Data.Binding;
using System.Windows.Input;
using System.Windows.Interop;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using TrueBIM.App.Services;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace TrueBIM.App.Modules.Iszh;

internal sealed class PipeClashWindow : TrueBimWindow, IExternalEventHandler
{
    private readonly Document document;
    private readonly PipeClashQuery query;
    private readonly ExternalEvent request;
    private readonly DataGrid grid = new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
        SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow,
        HeadersVisibility = DataGridHeadersVisibility.Column, RowHeight = 29,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal
    };
    private readonly TextBox search = TrueBimUi.CreateSearchBox("ID трубы или конструкции, модель, категория, тип");
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly TextBlock count = new() { Margin = new Thickness(8, 4, 4, 4) };
    private readonly Button focus, previous, next, select, warnings;
    private PipeClashResult result;
    private Action<UIApplication>? pending;
    private bool closed;

    internal static PipeClashSource[] ChooseSources(IntPtr owner, PipeClashSource[] sources)
    {
        var dialog = new TrueBimWindow
        {
            Title = PipeClashes.Title, Width = 620, Height = 490, MinHeight = 340, MinWidth = 470,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        new WindowInteropHelper(dialog).Owner = owner;
        var panel = new StackPanel();
        var boxes = sources.Select(source => new CheckBox
        {
            Content = source.Name + (source.Loaded ? "" : " · не загружена"),
            IsChecked = source.Suggested, IsEnabled = source.Loaded, Margin = new Thickness(4, 6, 4, 6)
        }).ToArray();
        var run = TrueBimUi.CreatePrimaryButton("Проверить", TrueBimIcon.Search, (_, _) => dialog.DialogResult = true);
        var cancel = TrueBimUi.CreateSecondaryButton("Отмена", TrueBimIcon.Close, (_, _) => dialog.DialogResult = false);
        cancel.IsCancel = true;
        foreach (var box in boxes)
        {
            box.Click += (_, _) => run.IsEnabled = boxes.Any(b => b.IsChecked == true);
            panel.Children.Add(box);
        }
        dialog.Content = TrueBimUi.CreateWindowShell(TrueBimUi.CreateHeader("Где искать пересечения",
                "Трубы берутся с исходного вида. В текущей модели учитываются элементы вида, в выбранных связях — все конструкции, включая скрытые.", TrueBimIcon.ClashReport),
            null, new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto }, null, TrueBimUi.CreateFooter(null, run, cancel));
        return dialog.ShowDialog() == true
            ? sources.Where((_, i) => boxes[i].IsChecked == true).ToArray() : Array.Empty<PipeClashSource>();
    }

    internal PipeClashWindow(Document doc, PipeClashQuery query, PipeClashResult initial, IntPtr owner)
    {
        document = doc;
        this.query = query;
        result = initial;
        Title = PipeClashes.Title + " · " + doc.Title;
        Width = 688;
        Height = 625;
        MinWidth = 624;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        new WindowInteropHelper(this).Owner = owner;
        var source = doc.GetElement(RevitElementIds.Create(query.ViewId)).Name;
        // Leave the middle of the drawing free when navigating with this modeless list.
        Loaded += (_, _) =>
        {
            var area = System.Windows.Forms.Screen.FromHandle(owner).WorkingArea;
            var device = PresentationSource.FromVisual(this)?.CompositionTarget;
            if (device == null) return;
            var origin = PointToScreen(new System.Windows.Point());
            Left += device.TransformFromDevice.Transform(new Vector(area.Left + 12 - origin.X, 0)).X;
        };
        var header = TrueBimUi.CreateHeader($"Проверка труб · {query.PipeIds.Length} шт.",
            source + Environment.NewLine + string.Join("  /  ", query.Sources.Select(x => x.Name)), TrueBimIcon.ClashReport);
        var tools = new DockPanel { Margin = new Thickness(0, 6, 0, 8) };
        var refresh = TrueBimUi.CreateSecondaryButton("Проверить снова", TrueBimIcon.Refresh, (_, _) => Queue(Refresh));
        warnings = TrueBimUi.CreateSecondaryButton("Подробности", TrueBimIcon.Warning, (_, _) =>
            MessageBox.Show(this, string.Join(Environment.NewLine, result.Warnings.Take(12)), "Предупреждения · первые 12"));
        foreach (var item in new FrameworkElement[] { refresh, warnings, count })
        {
            DockPanel.SetDock(item, Dock.Right);
            tools.Children.Add(item);
        }
        search.TextChanged += (_, _) => ApplyFilter();
        tools.Children.Add(new TextBlock { Text = "Поиск", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        tools.Children.Add(search);
        void Column(string title, string name, double width)
        {
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = title, Binding = new Binding(name), SortMemberPath = name, Width = new DataGridLength(width)
            });
        }
        Column("Труба", nameof(PipeClashRow.PipeId), 80);
        Column("Элемент", nameof(PipeClashRow.OtherId), 80);
        Column("Модель · экземпляр", nameof(PipeClashRow.Source), 205);
        Column("Категория", nameof(PipeClashRow.Category), 101);
        Column("Тип", nameof(PipeClashRow.Description), 148);
        Column("X · Y · Z, мм", nameof(PipeClashRow.Location), 190);
        grid.FrozenColumnCount = 2;
        previous = TrueBimUi.CreateSecondaryButton("Назад", TrueBimIcon.Up, (_, _) => Navigate(-1), minWidth: 94);
        next = TrueBimUi.CreateSecondaryButton("Далее", TrueBimIcon.Down, (_, _) => Navigate(1), minWidth: 94);
        focus = TrueBimUi.CreatePrimaryButton("Показать в 3D", TrueBimIcon.SelectionBox, (_, _) => Navigate(0));
        select = TrueBimUi.CreateSecondaryButton("Выделить", TrueBimIcon.Check, (_, _) => SelectVisible(), minWidth: 96);
        select.ToolTip = "Выделить на исходном виде все пары, оставшиеся после фильтра";
        grid.SelectionChanged += (_, _) => UpdateButtons();
        grid.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject obj && ItemsControl.ContainerFromElement(grid, obj) is DataGridRow)
                Navigate(0);
        };
        grid.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Navigate(0); }
        };
        grid.LoadingRow += (_, e) => e.Row.ToolTip = ((PipeClashRow)e.Row.Item).Description;
        Content = BuildShell(header, tools, grid, status, TrueBimUi.CreateFooter(null, select, previous, next, focus));
        request = ExternalEvent.Create(this);
        Closed += (_, _) =>
        {
            closed = true;
            if (pending == null) request.Dispose();
        };
        ApplyFilter();
    }

    private void ApplyFilter(ClashPairId? keep = null)
    {
        keep ??= (grid.SelectedItem as PipeClashRow)?.Key;
        var rows = result.Rows.Where(r => r.Matches(search.Text)).ToList();
        grid.ItemsSource = rows;
        grid.SelectedItem = rows.FirstOrDefault(r => r.Key == keep) ?? rows.FirstOrDefault();
        if (grid.SelectedItem != null) grid.ScrollIntoView(grid.SelectedItem);
        count.Text = $"{rows.Count} из {result.Rows.Count}";
        warnings.Visibility = result.Warnings.Count > 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        status.Text = result.Summary + (result.Rows.Count > 0 ? "  Выберите строку и нажмите Enter или дважды щёлкните по ней." : "");
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        int i = grid.SelectedIndex;
        focus.IsEnabled = i >= 0;
        previous.IsEnabled = i > 0;
        next.IsEnabled = i >= 0 && i < grid.Items.Count - 1;
        select.IsEnabled = grid.Items.Count > 0;
    }

    private void Refresh(UIApplication app)
    {
        var fresh = PipeClashes.Search(document, query, app.MainWindowHandle);
        if (fresh == null) { status.Text = "Повторная проверка отменена. Сохранён прежний список."; return; }
        result = fresh;
        ApplyFilter();
    }

    private void Navigate(int delta)
    {
        if (pending != null) return;
        int index = grid.SelectedIndex + delta;
        if (index < 0 || index >= grid.Items.Count) return;
        grid.SelectedIndex = index;
        var row = (PipeClashRow)grid.Items[index];
        grid.ScrollIntoView(row);
        Queue(app =>
        {
            var zoom = PipeClashNavigator.Focus(app.ActiveUIDocument, row);
            if (zoom != null)
            {
                void OnReady(object? sender, IdlingEventArgs e)
                {
                    app.Idling -= OnReady;
                    if (closed) return;
                    try { zoom(); }
                    catch (Exception ex) { status.Text = "Не удалось приблизить пересечение. " + ex.Message; }
                }
                app.Idling += OnReady;
            }
            status.Text = $"В 3D · труба {row.PipeId} ↔ {row.OtherId} · {row.Source}";
        });
    }

    private void SelectVisible()
    {
        var rows = grid.Items.Cast<PipeClashRow>().ToArray();
        Queue(app =>
        {
            var ui = app.ActiveUIDocument;
            if (document.GetElement(RevitElementIds.Create(query.ViewId)) is not View original)
                throw new InvalidOperationException("Исходный вид удалён.");
            if (ui.ActiveView.Id != original.Id) ui.ActiveView = original;
            PipeClashNavigator.Select(ui, rows);
            status.Text = $"На исходном виде выделены участники всех пар из списка ({rows.Length}).";
        });
    }

    private void Queue(Action<UIApplication> action)
    {
        if (pending != null || closed) return;
        pending = action;
        IsEnabled = false;
        if (request.Raise() == ExternalEventRequest.Accepted) return;
        pending = null;
        IsEnabled = true;
        status.Text = "Revit занят. Повторите действие.";
    }

    public string GetName() => PipeClashes.Title;

    public void Execute(UIApplication app)
    {
        try
        {
            if (closed) return;
            if (!document.IsValidObject || !document.Equals(app.ActiveUIDocument?.Document))
                throw new InvalidOperationException("Вернитесь в исходный документ или начните новую проверку.");
            pending?.Invoke(app);
        }
        catch (Exception ex) { status.Text = ex.Message; }
        finally
        {
            pending = null;
            if (closed) request.Dispose();
            else IsEnabled = true;
        }
    }
}
