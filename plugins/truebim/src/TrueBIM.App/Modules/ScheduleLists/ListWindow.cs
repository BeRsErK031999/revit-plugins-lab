#nullable disable
#if REVIT2022_OR_GREATER && NET48
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace TrueBIM.App.Modules.ScheduleLists
{
    internal sealed class ListWindow : Window
    {
        private static readonly Brush Teal = new SolidColorBrush(Color.FromRgb(16, 94, 103));
        private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(28, 48, 65));
        private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(72, 94, 114));
        private static readonly Brush BorderColor = new SolidColorBrush(Color.FromRgb(200, 212, 222));
        private static readonly Brush Paper = new SolidColorBrush(Color.FromRgb(241, 245, 249));
        private readonly ITable table;
        internal readonly ParameterBox SourceBox = new ParameterBox(), TargetBox = new ParameterBox();
        internal readonly ComboBox SeparatorBox = new ComboBox(), RangeBox = new ComboBox();
        private readonly DataGrid grid = new DataGrid();
        private readonly TextBlock status = Text("", 13, false);
        internal readonly Button GuideButton = new Button
        {
            Content = "?", FontWeight = FontWeights.SemiBold, Height = 25, Width = 27,
            ToolTip = "Открыть методичку (PDF)"
        };
        internal readonly Button ApplyButton = new Button();
        internal readonly CheckBox ScheduleOnly = new CheckBox { Content = "Только поля спецификации",
            Margin = new Thickness(12,3,0,1), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Оба списка в порядке полей спецификации, включая скрытые столбцы." };
        private bool updating;
        private Choice cachedSource, cachedTarget;
        private Value[] values;
        public string[] Current { get; private set; }
        public List<PreviewRow> Rows { get; private set; }
        public Choice Target { get { return (Choice)TargetBox.SelectedItem; } }
        public Preferences Options
        {
            get { return new Preferences {
                Source = ((Choice)SourceBox.SelectedItem).Key, Target = Target.Key,
                ScheduleOnly = ScheduleOnly.IsChecked == true,
                Separator = SeparatorBox.SelectedIndex, Range = RangeBox.SelectedIndex
            }; }
        }

        public ListWindow(ITable data, Preferences last)
        {
            table = data;
            Title = "Перечень значений";
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 14;
            Foreground = Ink;
            Background = Paper;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            UseLayoutRounding = true;
            MinWidth = 570; Width = Math.Min(870, SystemParameters.WorkArea.Width - 40);
            MinHeight = 450; Height = Math.Min(595, SystemParameters.WorkArea.Height - 30);
            var layout = new DockPanel { Margin = new Thickness(18, 14, 18, 14) };
            Content = layout;

            var top = new StackPanel();
            DockPanel.SetDock(top, Dock.Top);
            layout.Children.Add(top);
            var titleBar = new DockPanel();
            System.Windows.Automation.AutomationProperties.SetName(GuideButton, "Открыть методичку (PDF)");
            GuideButton.Click += OpenGuide;
            DockPanel.SetDock(GuideButton, Dock.Right);
            titleBar.Children.Add(GuideButton);
            titleBar.Children.Add(Text(table.Title, 17, true));
            top.Children.Add(titleBar);
            var subtitle = Text(table.Grouping, 13, false);
            subtitle.Foreground = Muted;
            subtitle.Margin = new Thickness(0, 3, 0, 1);
            var mode = new DockPanel();
            DockPanel.SetDock(ScheduleOnly,Dock.Right);
            mode.Children.Add(ScheduleOnly);
            mode.Children.Add(subtitle);
            top.Children.Add(mode);
            top.Children.Add(Pair("Откуда брать значения", SourceBox, "Куда записывать", TargetBox));
            top.Children.Add(Pair("Разделитель", SeparatorBox, "Формат диапазонов", RangeBox));
            ScheduleOnly.IsChecked = last.ScheduleOnly;
            FillChoices(last);
            ScheduleOnly.Checked += delegate { FillChoices(null); };
            ScheduleOnly.Unchecked += delegate { FillChoices(null); };
            SeparatorBox.ItemsSource = new[] { "Запятая с пробелом", "Точка с запятой и пробел", "Косая черта с пробелами", "С новой строки" };
            RangeBox.ItemsSource = new[] { "Все значения (1, 2, 3, 4)", "Две точки (1..4)", "Дефис (1-4)" };
            SeparatorBox.SelectedIndex = last.Separator;
            RangeBox.SelectedIndex = last.Range;
            RangeBox.ToolTip = "Сворачивать от трёх значений подряд с одинаковым префиксом.";
            SourceBox.SetBinding(ToolTipProperty, new Binding("SelectedItem") { Source = SourceBox,
                TargetNullValue = "Видимые в свойствах параметры экземпляров и типов." });
            TargetBox.SetBinding(ToolTipProperty, new Binding("SelectedItem") { Source = TargetBox,
                TargetNullValue = "Видимые текстовые параметры экземпляра, доступные для записи у всех элементов вне сортировки и фильтров." });
            var header = new DockPanel { Margin = new Thickness(0, 16, 0, 7) };
            var summary = Text("Групп — " + data.Groups.Length + "     Элементов — " + data.Groups.Sum(g => g.Length), 13, false);
            summary.Foreground = Muted;
            DockPanel.SetDock(summary, Dock.Right);
            header.Children.Add(summary);
            header.Children.Add(Text("Предпросмотр записи", 14, true));
            top.Children.Add(header);

            var footer = new DockPanel { Margin = new Thickness(0, 13, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom);
            layout.Children.Add(footer);
            var cancel = new Button { Content = "Отмена", Width = 92, Height = 34, IsCancel = true };
            ApplyButton.Content = "Записать";
            ApplyButton.Width = 108; ApplyButton.Height = 34;
            ApplyButton.Margin = new Thickness(8, 0, 8, 0);
            ApplyButton.Background = Teal; ApplyButton.Foreground = Brushes.White;
            ApplyButton.BorderBrush = Teal;
            ApplyButton.Click += Submit;
            DockPanel.SetDock(cancel, Dock.Right); DockPanel.SetDock(ApplyButton, Dock.Right);
            footer.Children.Add(cancel); footer.Children.Add(ApplyButton); footer.Children.Add(status);

            grid.AutoGenerateColumns = false;
            grid.CanUserAddRows = false; grid.CanUserDeleteRows = false; grid.IsReadOnly = true;
            grid.CanUserSortColumns = false; grid.CanUserReorderColumns = false;
            grid.CanUserResizeRows = false;
            grid.EnableRowVirtualization = true;
            grid.HeadersVisibility = DataGridHeadersVisibility.Column;
            grid.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
            grid.HorizontalGridLinesBrush = BorderColor;
            grid.BorderBrush = BorderColor; grid.Background = Brushes.White;
            grid.ColumnHeaderHeight = 32;
            grid.Columns.Add(Column("Сейчас", "Before", false));
            grid.Columns.Add(Column("После записи", "After", true));
            layout.Children.Add(grid);
            foreach (var box in new[] { SourceBox, TargetBox, SeparatorBox, RangeBox })
                box.SelectionChanged += delegate { RefreshPreview(); };
            SourceBox.SearchChanged += RefreshPreview;
            TargetBox.SearchChanged += RefreshPreview;
            RefreshPreview();
        }

        internal static string GuidePath => System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(typeof(ListWindow).Assembly.Location),
            "Docs", "assets", "ScheduleLists.pdf");

        private void OpenGuide(object sender, RoutedEventArgs args)
        {
            try
            {
                if (!System.IO.File.Exists(GuidePath))
                    throw new System.IO.FileNotFoundException("Файл методички отсутствует. Переустановите TrueBIM.");
                using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    { FileName = GuidePath, UseShellExecute = true })) { }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Не удалось открыть методичку.\n" + ex.Message,
                    Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private static TextBlock Text(string text, int size, bool bold)
        {
            return new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = Ink,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        }

        private static Grid Pair(string left, ComboBox a, string right, ComboBox b)
        {
            var panel = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            panel.ColumnDefinitions.Add(new ColumnDefinition());
            panel.ColumnDefinitions.Add(new ColumnDefinition());
            foreach (var box in new[] { a, b })
            {
                bool first = box == a;
                var group = new StackPanel { Margin = first ? new Thickness(0, 0, 7, 0) : new Thickness(7, 0, 0, 0) };
                group.Children.Add(Text(first ? left : right, 14, true));
                box.Margin = new Thickness(0, 4, 0, 0);
                box.Height = 32; box.VerticalContentAlignment = VerticalAlignment.Center;
                box.IsTextSearchEnabled = !(box is ParameterBox);
                box.IsSynchronizedWithCurrentItem = false;
                box.MaxDropDownHeight = 340;
                System.Windows.Automation.AutomationProperties.SetName(box, first ? left : right);
                group.Children.Add(box);
                Grid.SetColumn(group, first ? 0 : 1);
                panel.Children.Add(group);
            }
            return panel;
        }

        private static DataGridTextColumn Column(string header, string binding, bool result)
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
            style.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(9, 7, 9, 7)));
            style.Setters.Add(new Setter(TextBlock.ForegroundProperty, Muted));
            var changed = new DataTrigger { Binding = new Binding("Changed"), Value = true };
            changed.Setters.Add(new Setter(TextBlock.ForegroundProperty, result ? Teal : Ink));
            if (result) changed.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
            style.Triggers.Add(changed);
            var selected = new DataTrigger { Binding = new Binding("IsSelected") {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGridRow), 1) }, Value = true };
            selected.Setters.Add(new Setter(TextBlock.ForegroundProperty, SystemColors.HighlightTextBrush));
            style.Triggers.Add(selected);
            return new DataGridTextColumn { Header = header, Binding = new Binding(binding), ElementStyle = style,
                Width = new DataGridLength(1, DataGridLengthUnitType.Star) };
        }

        private void FillChoices(Preferences last)
        {
            SourceBox.EndSearch();
            TargetBox.EndSearch();
            bool only = ScheduleOnly.IsChecked == true;
            var sources = Choice.Filter(table.Sources, only);
            var targets = Choice.Filter(table.Targets, only);
            var source = last == null ? SourceBox.SelectedItem as Choice : Preferences.Find(sources, last.Source);
            var target = last == null ? Target : Preferences.Find(targets, last.Target);
            updating = true;
            try
            {
                SourceBox.ItemsSource = sources;
                TargetBox.ItemsSource = targets;
                SourceBox.SelectedItem = sources.Contains(source) ? source : null;
                TargetBox.SelectedItem = targets.Contains(target) ? target : null;
            }
            finally { updating = false; }
            if (last == null) RefreshPreview();
        }

        private void RefreshPreview()
        {
            if (updating) return;
            ApplyButton.IsEnabled = false;
            status.Foreground = Muted;
            if (SourceBox.Searching || TargetBox.Searching)
            {
                var active = SourceBox.Searching ? SourceBox : TargetBox;
                status.Text = active.Items.Count == 0 ? "Совпадений нет. Измените запрос или нажмите Esc."
                    : "Найдено — " + active.Items.Count + ". Выберите параметр или нажмите Esc.";
                return;
            }
            grid.ItemsSource = null;
            Rows = null;
            if (TargetBox.Items.Count == 0)
            {
                status.Text = "Нет поля для записи. Снимите флажок или добавьте текстовый параметр в спецификацию.";
                return;
            }
            var source = (Choice)SourceBox.SelectedItem;
            if (source == null || Target == null)
            {
                status.Text = "Выберите исходный и целевой параметры.";
                return;
            }
            if (source == Target)
            {
                status.Text = "Выберите два разных параметра.";
                return;
            }
            try
            {
                if (cachedSource != source) { values = table.ReadSource(source); cachedSource = source; }
                if (cachedTarget != Target) { Current = table.ReadTarget(Target); cachedTarget = Target; }
                Rows = table.Groups.Select(g => new PreviewRow(g, values, Current,
                    SeparatorBox.SelectedIndex, RangeBox.SelectedIndex)).ToList();
                grid.ItemsSource = Rows;
                int count = Rows.Sum(x => x.Changes.Length), empty = Rows.Count(x => x.Empty);
                status.Text = count == 0 ? "Нет изменений." : "Элементов к изменению — " + count;
                if (empty > 0) status.Text += "   Пустых групп пропущено — " + empty;
                ApplyButton.IsEnabled = count > 0;
            }
            catch (Exception ex)
            {
                status.Foreground = Brushes.DarkRed;
                status.Text = ex.Message;
            }
        }

        private void Submit(object sender, RoutedEventArgs args)
        {
            if (Rows == null || !ApplyButton.IsEnabled) return;
            if (Rows.Any(r => r.Overwrites) && MessageBox.Show(this,
                "В параметре «" + Target.Label + "» уже есть текст. Заменить его по предпросмотру?",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            DialogResult = true;
        }
    }
}
#endif
