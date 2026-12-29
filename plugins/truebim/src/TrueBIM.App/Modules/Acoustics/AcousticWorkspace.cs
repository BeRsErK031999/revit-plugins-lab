using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;
using static TrueBIM.App.UI.DesignSystem.TrueBimBrushes;

namespace TrueBIM.App.Modules.Acoustics;

internal sealed partial class AcousticWindow
{
    private readonly StackPanel menu = new();
    private readonly Dictionary<TabItem, DataGrid> pageTables = new();
    private readonly Dictionary<TabItem, TextBox> pageSearch = new();
    private readonly Dictionary<TabItem, Button> destinations = new();
    private readonly List<Button> reports = new();
    private readonly TextBlock project = Label("", 13, TextSecondary);
    private Button calculate = null!, draw = null!;
    private Assessment? selectedResult;
    private readonly Dictionary<string, Zone> roomNames = new();

    private static TextBlock Label(string text, double size = 13, Brush? ink = null, bool bold = false) => new()
    {
        Text = text, Foreground = ink ?? TextPrimary, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static ComboBox Box() => new()
    {
        MinHeight = 32, Style = TrueBimStyles.CreateComboBoxStyle(), MaxDropDownHeight = 340,
        VerticalContentAlignment = VerticalAlignment.Center
    };

    private static void Put(DockPanel panel, UIElement child, Dock side)
    {
        DockPanel.SetDock(child, side);
        panel.Children.Add(child);
    }

    private static Border PanelBox(UIElement child, int inset = 12) => new()
    {
        Background = Surface, BorderBrush = TrueBimBrushes.Border, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(TrueBimTheme.Radius8), Padding = new Thickness(inset), Child = child
    };

    private static Button Link(string label, Action click, string? tip = null)
    {
        var b = new Button
        {
            Style = TrueBimStyles.CreateButtonStyle(TrueBimButtonStyleKind.Ghost),
            Content = label, ToolTip = tip, Margin = new Thickness(2, 0, 0, 0), Padding = new Thickness(9, 3, 9, 3)
        };
        b.Click += (_, _) => click();
        return b;
    }

    private void BuildShellLayout()
    {
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        title.Children.Add(Label("Звукоизоляция", TrueBimTheme.WindowTitleFontSize, null, true));
        title.Children.Add(project);
        var tools = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        tools.Children.Add(Btn("Читать модель", Scan, TrueBimIcon.Refresh));
        tools.Children.Add(Btn("Открыть", Open, TrueBimIcon.Open));
        tools.Children.Add(Btn("Сохранить", Save, TrueBimIcon.Export));
        tools.Children.Add(Btn("Импорт справочников", Import, TrueBimIcon.Import));
        tools.Children.Add(Btn("Пример", Demo, TrueBimIcon.Preview));
        var pdf = Link("?", OpenManual, "Полная методичка в PDF (F1)");
        AutomationProperties.SetName(pdf, "Методичка PDF");
        pdf.FontWeight = FontWeights.Bold;
        pdf.Margin = new Thickness(3, 4, 0, 4);
        tools.Children.Add(pdf);
        workspace.ColumnDefinitions.Add(new ColumnDefinition());
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(tools, 1);
        workspace.Children.Add(title);
        workspace.Children.Add(tools);
        workspace.Margin = new Thickness(0, 0, 0, 12);

        var navigation = new DockPanel { Margin = new Thickness(0, 0, 8, 0) };
        var guide = TrueBimUi.CreateSecondaryButton("Методичка", TrueBimIcon.Help, (_, _) => ShowGuide());
        guide.ToolTip = "Подсказки по текущей таблице. Полная методичка — F1";
        guide.Margin = new Thickness(0, 0, 0, 8);
        AutomationProperties.SetName(guide, "Методичка");
        Put(navigation, guide, Dock.Top);
        navigation.Children.Add(new ScrollViewer
        {
            Content = menu, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(176) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.Children.Add(navigation);
        // Keep TabControl keyboard semantics while rendering one content presenter next to the grouped menu.
        var visual = new FrameworkElementFactory(typeof(ContentPresenter));
        visual.SetValue(ContentPresenter.ContentSourceProperty, "SelectedContent");
        tabs.Template = new ControlTemplate(typeof(TabControl)) { VisualTree = visual };
        tabs.SelectionChanged += (sender, e) =>
        {
            if (e.OriginalSource == tabs) UpdateNavigation();
        };
        var card = PanelBox(tabs, 12);
        Grid.SetColumn(card, 1);
        body.Children.Add(card);
        var status = new DockPanel();
        Put(status, stop, Dock.Right);
        status.Children.Add(message);
        message.MaxHeight = 42;
        message.TextTrimming = TextTrimming.CharacterEllipsis;
        message.SetBinding(ToolTipProperty, new Binding("Text") { Source = message });
        AutomationProperties.SetLiveSetting(message, System.Windows.Automation.AutomationLiveSetting.Polite);
        stop.Click += (_, _) => { aborted = true; message.Text = "Завершение текущего шага…"; };
        var bottom = new StackPanel();
        bottom.Children.Add(busy);
        bottom.Children.Add(status);
        actions.Children.Add(calculate = Btn("Рассчитать", Calculate, TrueBimIcon.Check, true));
        foreach (var (ext, icon) in new[] { ("docx", TrueBimIcon.Print), ("pdf", TrueBimIcon.Pdf), ("xlsx", TrueBimIcon.ScheduleRegister) })
        {
            var b = Btn(ext.ToUpperInvariant(), () => Export(ext), icon);
            reports.Add(b);
            actions.Children.Add(b);
        }
        actions.Children.Add(draw = Btn("Цветовые планы", Draw, TrueBimIcon.Palette));
        // Closing while Run is active requests cancellation. Closing itself must not use that wrapper.
        var close = TrueBimUi.CreateSecondaryButton("Закрыть", TrueBimIcon.Close, (_, _) => Close(), true, 75);
        close.Margin = new Thickness(3, 4, 3, 4);
        actions.Children.Add(close);
        Content = TrueBimUi.CreateWindowShell(workspace, null, body, bottom, actions);
        PreviewKeyDown += (_, e) =>
        {
            if (running) { if (e.Key == Key.Escape) { aborted = true; e.Handled = true; } return; }
            if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                if (!e.IsRepeat) OpenManual();
                return;
            }
            if (Keyboard.Modifiers != ModifierKeys.Control || e.Key != Key.F || tabs.SelectedItem is not TabItem t || !pageSearch.TryGetValue(t, out var query)) return;
            query.Focus();
            query.SelectAll();
            e.Handled = true;
        };
    }

    internal static string ManualPath => System.IO.Path.Combine(
        System.IO.Path.GetDirectoryName(typeof(AcousticWindow).Assembly.Location)!, "Docs", "assets", "Acoustics.pdf");

    private void OpenManual()
    {
        try
        {
            if (!System.IO.File.Exists(ManualPath))
                throw new System.IO.FileNotFoundException("Переустановите TrueBIM, чтобы восстановить файл методички.");
            using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ManualPath) { UseShellExecute = true })) { }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось открыть PDF. Доступны краткие подсказки.\n" + ex.Message,
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            ShowGuide();
        }
    }

    private void ShowGuide()
    {
        var page = (tabs.SelectedItem as TabItem)?.Header as string;
        new AcousticGuideWindow(page) { Owner = this }.ShowDialog();
    }

    private bool CommitTables()
    {
        foreach (var item in pageTables)
        {
            var grid = item.Value;
            if (grid.IsReadOnly || grid.CommitEdit(DataGridEditingUnit.Cell, true) && grid.CommitEdit(DataGridEditingUnit.Row, true)) continue;
            tabs.SelectedItem = item.Key;
            message.Text = $"Исправьте «{grid.CurrentColumn?.Header}» в разделе «{item.Key.Header}» или нажмите Esc для отмены ввода.";
            grid.Focus();
            return false;
        }
        return true;
    }

    private void UpdateActions()
    {
        bool ready = !stale && output.Count > 0;
        calculate.IsEnabled = Data.Pairs.Count > 0;
        draw.IsEnabled = ready && saved == null;
        draw.ToolTip = saved != null ? "Откройте модель для создания планов. Копии и примеры доступны только для расчёта."
            : ready ? "Создать планы по всем результатам в текущей модели." : "Сначала выполните расчёт.";
        ToolTipService.SetShowOnDisabled(draw, true);
        foreach (var b in reports)
        {
            b.IsEnabled = ready;
            b.ToolTip = ready ? $"В отчёт войдут все пары ({output.Count}), включая скрытые фильтром." : "Сначала выполните расчёт.";
            ToolTipService.SetShowOnDisabled(b, true);
        }
        project.Text = (saved != null ? "Копия  ·  " : "") + (string.IsNullOrEmpty(Data.Project) ? "Новый расчёт" : Data.Project)
            + (Data.Rooms.Count > 0 ? $"  ·  помещений {Data.Rooms.Count}  ·  пар {Data.Pairs.Count}" : "") + (dirty ? "  •" : "");
        if (saved == null && layout.ZeroAreaRooms > 0) project.Text += $"  ·  без площади {layout.ZeroAreaRooms}";
        project.ToolTip = project.Text + (dirty ? "   Есть несохранённые изменения" : "");
        if (outputTab != null && destinations.TryGetValue(outputTab, out var result))
            result.IsEnabled = ready;
    }

    private void BuildNavigation()
    {
        menu.Children.Clear();
        destinations.Clear();
        roomNames.Clear();
        foreach (var z in Data.Rooms) roomNames[z.Key] = z;
        void Section(string title)
        {
            var caption = Label(title, 12, TextSecondary, true);
            caption.Margin = new Thickness(10, menu.Children.Count > 0 ? 13 : 4, 0, 5);
            menu.Children.Add(caption);
        }
        void Add(int number, TrueBimIcon icon)
        {
            var tab = (TabItem)tabs.Items[number];
            var content = new DockPanel { LastChildFill = true, Width = 128 };
            Put(content, new Image { Width = 17, Height = 17, Source = IconFactory.CreateImage(icon, 17), Margin = new Thickness(0, 0, 9, 0) }, Dock.Left);
            var text = Label(tab.Header.ToString()!, 13);
            content.Children.Add(text);
            var button = Link(text.Text, () => { if (!running && CommitTables()) tabs.SelectedItem = tab; });
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(9, 3, 2, 3);
            AutomationProperties.SetName(button, text.Text);
            button.Content = content;
            button.Tag = text;
            destinations.Add(tab, button);
            menu.Children.Add(button);
        }
        Section("РАСЧЁТ");
        Add(0, TrueBimIcon.SelectionBox); Add(1, TrueBimIcon.Copy); Add(2, TrueBimIcon.OpeningViews);
        Add(3, TrueBimIcon.Family); Add(4, TrueBimIcon.JoinCut); Add(5, TrueBimIcon.Check);
        Add(11, TrueBimIcon.ScheduleRegister);
        Section("СПРАВОЧНИКИ");
        Add(6, TrueBimIcon.Settings); Add(7, TrueBimIcon.WallFinishing);
        Add(8, TrueBimIcon.Parameters); Add(9, TrueBimIcon.Palette);
        Section("МОДЕЛЬ");
        Add(10, Data.ModelIssues.Count > 0 ? TrueBimIcon.Warning : TrueBimIcon.Logs);
        UpdateNavigation();
    }

    private void UpdateNavigation()
    {
        foreach (var pair in destinations)
        {
            var active = pair.Key == tabs.SelectedItem;
            if (active) pair.Value.Background = InfoBackground;
            else pair.Value.ClearValue(BackgroundProperty);
            var caption = (TextBlock)pair.Value.Tag;
            caption.Foreground = active ? TrueBimBrushes.Primary : TextSecondary;
            caption.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            if (active) pair.Value.BringIntoView();
        }
    }

    private FrameworkElement Selector()
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        var fields = new[] { ("Область поиска", scope, 1d), ("Источник", from, 1.25), ("Приёмник", to, 1.25), ("Критерий для пар", criterion, 1.2) };
        foreach (var (name, box, width) in fields)
        {
            if (box.Parent is Panel old) old.Children.Remove(box);
            box.SetBinding(ToolTipProperty, new Binding("Text") { Source = box });
            var col = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            col.Children.Add(TrueBimUi.CreateFieldLabel(name));
            AutomationProperties.SetName(box, name);
            col.Children.Add(box);
            Grid.SetColumn(col, row.ColumnDefinitions.Count);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star), MinWidth = box == scope ? 165 : 0 });
            row.Children.Add(col);
        }
        var find = Btn("Найти пары", Find, TrueBimIcon.Search, true);
        find.Margin = new Thickness(0);
        Grid.SetColumn(find, row.ColumnDefinitions.Count);
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(find);
        return row;
    }

    private FrameworkElement Start()
    {
        var intro = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 540 };
        intro.Children.Add(Label("Какие помещения проверить?", 21, null, true));
        intro.Children.Add(new TextBlock
        {
            Text = "Прочитайте помещения и загруженные связи из проекта Revit. Затем выберите два помещения, соседей источника или всё здание.",
            Foreground = TextSecondary, FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 9, 0, 15)
        });
        var start = new WrapPanel();
        start.Children.Add(Btn("Читать модель", Scan, TrueBimIcon.Refresh, true));
        start.Children.Add(Btn("Открыть расчёт", Open, TrueBimIcon.Open));
        start.Children.Add(Btn("Попробовать пример", Demo, TrueBimIcon.Preview));
        intro.Children.Add(start);
        return intro;
    }

    private TabItem Page(string name, string hint, UIElement content)
    {
        var dock = new DockPanel();
        var tab = new TabItem { Header = name, Content = dock };
        tabs.Items.Add(tab);
        if (tabs.Items.Count == 1 && Data.Rooms.Count == 0)
        {
            dock.Children.Add(Start());
            return tab;
        }
        var grid = content as DataGrid;
        var tools = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var title = Label(name, 18, null, true);
        Put(tools, title, Dock.Left);
        Put(dock, tools, Dock.Top);
        var helper = new TextBlock
        {
            Text = hint, TextWrapping = TextWrapping.Wrap, Foreground = TextSecondary, FontSize = 13, Margin = new Thickness(1, 0, 2, 10)
        };
        if (grid != null)
        {
            pageTables[tab] = grid;
            var count = Label("", 13, TextSecondary);
            count.Margin = new Thickness(10, 0, 8, 0);
            Put(tools, count, Dock.Left);
            var view = (ListCollectionView)grid.ItemsSource;
            var query = Search(tab, "Поиск по таблице");
            Put(tools, query, Dock.Right);
            Put(tools, Label("Поиск  ", 13, TextSecondary), Dock.Right);
            var cols = grid.Columns.Select(c => c.SortMemberPath).ToArray();
            void Count()
            {
                int n = view.Count - (grid.CanUserAddRows && view.NewItemPlaceholderPosition != System.ComponentModel.NewItemPlaceholderPosition.None ? 1 : 0);
                count.Text = query.Text.Length == 0 ? n.ToString() : $"{n} из {view.SourceCollection.Cast<object>().Count()}";
            }
            query.TextChanged += (_, _) =>
            {
                if (!CommitTables()) return;
                string q = query.Text.Trim();
                view.Filter = q.Length == 0 ? null : item =>
                {
                    bool Matches(string? raw) => raw?.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
                    bool Room(string key) => roomNames.TryGetValue(key, out var room) && Matches(room.Label);
                    if (item is PathCase p && (Room(p.From) || Room(p.To)) || item is Emitter emitter && Room(emitter.Zone)) return true;
                    return cols.Any(col => Matches(Convert.ToString(item.GetType().GetProperty(col)?.GetValue(item), CultureInfo.CurrentCulture)));
                };
                Count();
            };
            grid.Loaded += (_, _) => Count();
            grid.RowEditEnding += (_, _) => grid.Dispatcher.BeginInvoke(new Action(Count));
            Count();
            var shortcuts = new WrapPanel { Margin = new Thickness(8, 0, 5, 0), HorizontalAlignment = HorizontalAlignment.Right };
            if (tabs.Items.Count == 1)
            {
                if (saved == null)
                {
                    foreach (var (titleText, box) in new[] { ("В источник", from), ("В приёмник", to) })
                    {
                        shortcuts.Children.Add(Link(titleText, () =>
                        {
                            if (grid.SelectedItem is not Zone zone) { message.Text = "Сначала выберите строку помещения."; return; }
                            if (box == to || scope.SelectedIndex == 2) scope.SelectedIndex = 0;
                            box.SelectedItem = zone;
                        }, "Назначить выбранное помещение"));
                    }
                    Put(dock, Selector(), Dock.Top);
                }
                else helper.Text = "Сохранённая копия. Пары и данные можно пересчитать. Для нового поиска и цветовых планов прочитайте модель.";
            }
            if (grid.CanUserAddRows)
            {
                shortcuts.Children.Add(Link("＋ Строка", () =>
                {
                    if (!CommitTables()) return;
                    query.Clear();
                    grid.SelectedItem = CollectionView.NewItemPlaceholder;
                    grid.CurrentCell = new DataGridCellInfo(CollectionView.NewItemPlaceholder, grid.Columns.First(c => !c.IsReadOnly));
                    grid.ScrollIntoView(CollectionView.NewItemPlaceholder, grid.CurrentColumn);
                    grid.UpdateLayout();
                    grid.Focus();
                    grid.BeginEdit();
                }, "Добавить строку. Удаление выбранных строк — Delete."));
                var remove = Link("Удалить", () => RemoveRows(grid, view, name),
                    "Выберите одну или несколько строк для удаления из расчёта. Пустая строка внизу предназначена для ввода.");
                ToolTipService.SetShowOnDisabled(remove, true);
                void UpdateRemove() => remove.IsEnabled = grid.SelectedItems.Cast<object>().Any(IsDataRow);
                grid.SelectionChanged += (_, _) => UpdateRemove();
                UpdateRemove();
                shortcuts.Children.Add(remove);
                CommandManager.AddPreviewExecutedHandler(grid, (_, e) =>
                {
                    if (e.Command != DataGrid.DeleteCommand) return;
                    e.Handled = true;
                    RemoveRows(grid, view, name);
                });
                ((System.Collections.Specialized.INotifyCollectionChanged)view).CollectionChanged += (_, _) => Count();
            }
            tools.Children.Add(shortcuts);
        }
        Put(dock, helper, Dock.Top);
        dock.Children.Add(content);
        return tab;
    }

    private static bool IsDataRow(object item) => item != CollectionView.NewItemPlaceholder;

    private void RemoveRows(DataGrid grid, ListCollectionView view, string page)
    {
        var selected = grid.SelectedItems.Cast<object>().Where(IsDataRow).ToArray();
        if (selected.Length == 0) return;
        var note = page is "Источники" or "Заполнения"
            ? "Элементы в Revit сохранятся."
            : "Проверьте назначения, которые используют удалённые коды.";
        if (!Allow($"Удалить выбранные строки из раздела «{page}» ({selected.Length})?\n{note}")) return;

        // A mistaken row may still be in edit mode, with an invalid number or an incomplete key.
        grid.CancelEdit(DataGridEditingUnit.Cell);
        grid.CancelEdit(DataGridEditingUnit.Row);
        foreach (var item in selected)
            if (view.Contains(item)) view.Remove(item);
        InvalidateInputs();
        message.Text = $"«{page}» · удалено строк: {selected.Length}. {note}";
    }

    private TextBox Search(TabItem tab, string hint)
    {
        var text = TrueBimUi.CreateSearchBox(hint + " · Ctrl+F");
        text.Width = 205;
        text.MinWidth = 100;
        AutomationProperties.SetName(text, hint);
        text.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && text.Text.Length > 0) { text.Clear(); e.Handled = true; }
        };
        pageSearch[tab] = text;
        return text;
    }

    private static Style CellText(bool numeric)
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(8, 1, 8, 1)));
        style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(TextBlock.ToolTipProperty, new Binding("Text") { RelativeSource = RelativeSource.Self }));
        if (numeric) style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
        return style;
    }

    // Display compact values in tables while retaining the complete value when the user enters edit mode.
    private sealed class NumberColumn : DataGridTextColumn
    {
        private readonly string property;
        public NumberColumn(string property) => this.property = property;
        protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem)
        {
            var input = (TextBox)base.GenerateEditingElement(cell, dataItem);
            input.SetBinding(TextBox.TextProperty, new Binding(property)
            {
                Mode = BindingMode.TwoWay, Converter = new DecimalValue(), ValidatesOnExceptions = true,
                ConverterCulture = CultureInfo.GetCultureInfo("ru-RU"), UpdateSourceTrigger = UpdateSourceTrigger.LostFocus
            });
            return input;
        }
    }

    private sealed class PairLabel : IValueConverter
    {
        private readonly Dictionary<string, Zone> rooms;
        public PairLabel(Dictionary<string, Zone> rooms) => this.rooms = rooms;
        public object Convert(object value, Type type, object parameter, CultureInfo culture)
        {
            if (value is not PathCase p) return "";
            string Number(string key) => rooms.TryGetValue(key, out var room) ? room.Name.Split(' ')[0] : key;
            string element = p.Key.IndexOf('@') >= 0 ? p.Key.Substring(p.Key.LastIndexOf('@') + 1) : p.Kind;
            return $"{Number(p.From)} → {Number(p.To)}   ·   {element}";
        }
        public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    private sealed class DecimalValue : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object parameter, CultureInfo culture) => value is double d ? d.ToString("R", culture) : value;
        public object? ConvertBack(object? value, Type type, object parameter, CultureInfo culture)
        {
            string s = (value as string)?.Trim() ?? "";
            if (s.Length == 0 && Nullable.GetUnderlyingType(type) != null) return null;
            return double.TryParse(s.Replace(',', '.').Replace('−', '-'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                && !double.IsInfinity(number) && !double.IsNaN(number) ? number : DependencyProperty.UnsetValue;
        }
    }
}
