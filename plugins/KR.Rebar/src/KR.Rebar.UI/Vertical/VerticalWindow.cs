using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using KR.Rebar.Core;
using KR.Rebar.Slabs.Vertical;

namespace KR.Rebar.UI.Vertical
{
    // Modal editor, disconnected from Revit for its entire lifetime.
    public sealed partial class VerticalWindow : Window
    {
        readonly VerticalSection shape;
        readonly bool cage;
        readonly int hosts;
        readonly string blocked;
        readonly IReadOnlyList<BarTypeSpec> barTypes;
        readonly IReadOnlyDictionary<string, double> tieBends;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        readonly Dictionary<string, TextBox> inputs = new Dictionary<string, TextBox>();
        readonly ComboBox main = new ComboBox(), cross = new ComboBox();
        readonly StackPanel options = new StackPanel();
        readonly Button apply = new Button();
        readonly TextBlock message = new TextBlock(), summary = new TextBlock();
        readonly CheckBox border = new CheckBox(), extra = new CheckBox(), pins = new CheckBox();
        readonly Dictionary<string, double> releases = new Dictionary<string, double>();
        readonly TextBlock selected = new TextBlock();
        readonly Button assign = new Button(), reset = new Button();
        readonly VerticalPreview preview;
        ChoiceBar ties;
        bool ready;
        public IReadOnlyList<BarPath> Current { get; private set; }

        public VerticalWindow(VerticalSection shape, bool cage, int count, string element,
            IReadOnlyList<BarTypeSpec> types, IReadOnlyDictionary<string, double> tieBends,
            double? cover, int existing, string blocked, string setName = null)
        {
            this.shape = shape;
            this.cage = cage;
            this.hosts = count;
            this.blocked = blocked;
            barTypes = types;
            this.tieBends = tieBends;
            preview = new VerticalPreview(shape, cage);
            preview.Changed = releases;
            Resources = new ResourceDictionary { Source = new Uri("/KR.Rebar.UI;component/Controls.xaml", UriKind.Relative) };
            string header = cage ? "Колонны и пилоны" : "Армирование стен";
            Title = "KR.Rebar · " + header;
            Width = Math.Min(1180, SystemParameters.WorkArea.Width);
            Height = Math.Min(800, SystemParameters.WorkArea.Height);
            MinWidth = Math.Min(850, Width);
            MinHeight = Math.Min(540, Height);
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            UseLayoutRounding = true;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 13;
            Foreground = Brush("Ink");
            Background = new SolidColorBrush(Color.FromRgb(245, 247, 250));
            var root = new DockPanel { Margin = new Thickness(16, 12, 16, 14) };
            var title = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var badge = new Border { Background = Brush("BlueWash"), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 8, 14, 8), VerticalAlignment = VerticalAlignment.Center,
                Child = Text(count == 1 ? "1 элемент" : "В группе · " + count, "Primary", 13, true) };
            Place(title, badge, Dock.Right);
            Place(title, ProfileButtons(), Dock.Right);
            var heading = new StackPanel();
            heading.Children.Add(Text(header, "Ink", 21, true));
            var subtitle = Text(element + string.Format(CultureInfo.CurrentCulture, "   ·   {0:0.#} × {1:0.#} × {2:0.#} мм",
                shape.Length, shape.Depth, shape.Height) + (cage ? "" : "   ·   Проёмов " + shape.Openings.Count), "Muted");
            subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
            heading.Children.Add(subtitle);
            title.Children.Add(heading);
            Place(root, title, Dock.Top);

            var bottom = new DockPanel { Margin = new Thickness(0, 12, 0, 0), MinHeight = 42 };
            apply.Content = existing == 0 ? "Разместить…" : "Обновить…";
            apply.Style = (Style)Resources["PrimaryButton"];
            apply.Margin = new Thickness(8, 0, 0, 0);
            apply.MinWidth = 136;
            apply.Click += delegate { if (Current != null && apply.IsEnabled) DialogResult = true; };
            Place(bottom, apply, Dock.Right);
            if (!string.IsNullOrEmpty(setName))
            {
                var store = new Button { Content = "Сохранить ТЗА", Margin = new Thickness(8, 0, 0, 0),
                    ToolTip = "Сохранить настройки группы «" + setName + "» только в локальный реестр" };
                store.Click += delegate
                {
                    if (Current == null) { MessageBox.Show(this, "Проверьте параметры схемы.", Title); return; }
                    SaveOnly = true;
                    DialogResult = true;
                };
                Place(bottom, store, Dock.Right);
            }
            Place(bottom, new Button { Content = "Отмена", IsCancel = true, MinWidth = 92 }, Dock.Right);
            message.VerticalAlignment = VerticalAlignment.Center;
            message.TextWrapping = TextWrapping.Wrap;
            message.Margin = new Thickness(0, 0, 10, 0);
            bottom.Children.Add(message);
            Place(root, bottom, Dock.Bottom);

            BuildOptions(types, cover);
            options.Margin = new Thickness(14, 6, 14, 14);
            var left = Card(new ScrollViewer { Content = options, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            left.Width = 358;
            left.Margin = new Thickness(0, 0, 12, 0);
            Place(root, left, Dock.Left);
            root.Children.Add(Card(PreviewPanel()));
            var surface = new Grid { Background = Background };
            surface.Children.Add(root);
            Content = surface;
            timer.Tick += delegate { timer.Stop(); Rebuild(); };
            Closed += delegate { timer.Stop(); ready = false; };
            ready = true;
            Rebuild();
        }

        static void Place(DockPanel panel, UIElement element, Dock side)
        {
            DockPanel.SetDock(element, side);
            panel.Children.Add(element);
        }

        Brush Brush(string key) { return (Brush)Resources[key]; }

        Border Card(UIElement content)
        {
            return new Border { Style = (Style)Resources["Card"], Child = content };
        }

        TextBlock Text(string text, string color, double size = 13, bool bold = false)
        {
            return new TextBlock { Text = text, Foreground = Brush(color), FontSize = size,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        }

        void Heading(string label)
        {
            var title = Text(label, "Primary", 15, true);
            title.Margin = new Thickness(0, 10, 0, 5);
            options.Children.Add(title);
        }

        void Note(string label)
        {
            var note = Text(label, "Muted", 12);
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(0, 4, 0, 4);
            options.Children.Add(note);
        }

        void Field(string key, string label, double initial, Panel panel = null)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var box = new TextBox { Width = 96, Text = initial.ToString("0.###", CultureInfo.CurrentCulture), Tag = label,
                MaxLength = 12, TextAlignment = TextAlignment.Right };
            AutomationProperties.SetName(box, label);
            inputs.Add(key, box);
            box.TextChanged += delegate { Queue(); };
            box.GotKeyboardFocus += delegate { box.SelectAll(); };
            Place(row, box, Dock.Right);
            var caption = Text(label, "Ink");
            caption.TextWrapping = TextWrapping.Wrap;
            caption.Margin = new Thickness(0, 0, 5, 0);
            row.Children.Add(caption);
            (panel ?? options).Children.Add(row);
        }

        void Types(ComboBox input, IReadOnlyList<BarTypeSpec> types, double diameter, string label)
        {
            // Controls.xaml presents the selection as text. Retain the identity
            // by index so equal display names never collapse into the same type.
            input.ItemsSource = types.Select(t => string.Format(CultureInfo.CurrentCulture,
                "{0}  ·  Ø{1:0.##}", t.Name, t.Diameter)).ToArray();
            if (types.Count > 0) input.SelectedIndex = Enumerable.Range(0, types.Count)
                .OrderBy(i => Math.Abs(types[i].Diameter - diameter)).First();
            input.Margin = new Thickness(0, 0, 0, 4);
            input.SelectionChanged += delegate { Queue(); };
            AutomationProperties.SetName(input, label);
            options.Children.Add(input);
        }

        ChoiceBar Switch(string[] titles)
        {
            return new ChoiceBar(titles, (Style)Resources["Option"], null)
                { Height = 34, Style = (Style)Resources["Choice"], SelectedIndex = 0 };
        }

        StackPanel Toggle(CheckBox control, string label)
        {
            var nested = new StackPanel { Visibility = Visibility.Collapsed };
            control.Content = label;
            control.Margin = new Thickness(0, 5, 0, 0);
            control.Checked += delegate { nested.Visibility = Visibility.Visible; Queue(); };
            control.Unchecked += delegate { nested.Visibility = Visibility.Collapsed; Queue(); };
            options.Children.Add(control);
            options.Children.Add(nested);
            return nested;
        }

        void BuildOptions(IReadOnlyList<BarTypeSpec> types, double? cover)
        {
            Heading("Геометрия · мм");
            Field("cover", "Защитный слой", cover ?? 30);
            Field("extension", "Общий выпуск над верхом", 0);
            Note((cover.HasValue ? "Слой из модели." : "Уточните слой по проекту.") +
                " При нулевом выпуске стержни заканчиваются под защитным слоем.");
            Heading(cage ? "Продольные стержни" : "Вертикальные стержни");
            Types(main, types, cage ? 16 : 12, "Продольная арматура");
            if (cage)
            {
                Field("nx", "Вдоль X, шт. на грань", 3);
                Field("ny", "Вдоль Y, шт. на грань", 3);
                Note("Количество включает угловые стержни.");
            }
            else Field("main", "Максимальный шаг", 200);

            Heading(cage ? "Поперечная арматура" : "Горизонтальные стержни");
            Types(cross, types, cage ? 8 : 10, "Поперечная арматура");
            Field("cross", "Максимальный шаг", 200);
            if (cage)
            {
                ties = Switch(new[] { "Хомут", "Парные П-скобы" });
                ties.Margin = new Thickness(0, 4, 0, 4);
                options.Children.Add(ties);
                var paired = new StackPanel { Visibility = Visibility.Collapsed };
                Field("lap", "Нахлёст по X", 150, paired);
                options.Children.Add(paired);
                ties.Changed += delegate { paired.Visibility = ties.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed; Queue(); };
                Note("Формы без крюков. Для скоб задайте проектный нахлёст и проверьте разбежку по высоте.");
                Heading("Учащение хомутов");
                Field("bottom", "Длина зоны снизу", 0);
                Field("top", "Длина зоны сверху", 0);
                Field("pitch", "Шаг в зонах", 100);
            }
            else
            {
                Note("Обе грани. Вертикальная арматура снаружи, горизонтальная внутри.");
                Heading("Локальное усиление");
                if (shape.Openings.Count > 0)
                    Field("tail", "Выпуск за проём", 300, Toggle(border, "Обрамить проёмы прямыми"));
                ZoneFieldsPanel();
            }
            Heading("Поперечные связи");
            var links = Toggle(pins, "П-связи промежуточных пар");
            Field("pinEvery", "Интервал по X, пар", 2, links);
            Field("pinRows", "Интервал по высоте, рядов", 2, links);
            Field("pinTail", "Длина полки от оси", 70, links);
            var reminder = Text("Связи из поперечной арматуры между рядами. Форма из трёх отрезков без крюков.", "Muted", 12);
            reminder.TextWrapping = TextWrapping.Wrap;
            links.Children.Add(reminder);
        }

        DockPanel PreviewPanel()
        {
            var panel = new DockPanel { Margin = new Thickness(14, 12, 14, 12) };
            var views = Switch(new[] { "Обзор", "План", "Фасад", "Торец" });
            var editor = ReleaseEditor();
            views.Changed += delegate
            {
                preview.SelectView(views.SelectedIndex);
                editor.Visibility = views.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            };
            Place(panel, views, Dock.Top);
            var legend = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
            Layer(legend, "Main", cage ? "Продольные" : "Вертикальные", "#235FB8");
            Layer(legend, cage ? "Tie" : "Cross", cage ? "Хомуты / скобы" : "Горизонтальные", "#128370");
            if (!cage && shape.Openings.Count > 0) Layer(legend, "Border", "Проёмы", "#BE6B13");
            if (!cage) Layer(legend, "Extra", "Зоны", "#7A4BC4");
            Layer(legend, "Pin", "П-связи", "#B94676");
            Place(panel, legend, Dock.Top);
            Place(panel, editor, Dock.Top);
            var hint = Text("Вкладка «План» — выпуски по стержням   ·   Колесо — масштаб   ·   Двойной щелчок — вписать", "Muted", 12);
            hint.TextWrapping = TextWrapping.Wrap;
            Place(panel, hint, Dock.Bottom);
            summary.Foreground = Brush("Primary");
            summary.FontWeight = FontWeights.SemiBold;
            summary.TextWrapping = TextWrapping.Wrap;
            summary.Margin = new Thickness(0, 9, 0, 6);
            Place(panel, summary, Dock.Bottom);
            panel.Children.Add(preview);
            return panel;
        }

        void SelectionStatus()
        {
            selected.Text = "Выбрано " + preview.Marked.Count + "  ·  Назначено " + releases.Count;
            assign.IsEnabled = preview.Marked.Count > 0 && Current != null;
            reset.IsEnabled = releases.Count + preview.Marked.Count > 0;
        }

        Border ReleaseEditor()
        {
            var row = new WrapPanel();
            selected.VerticalAlignment = VerticalAlignment.Center;
            selected.Margin = new Thickness(0, 0, 12, 0);
            selected.Foreground = Brush("Primary");
            row.Children.Add(selected);
            var edit = new TextBox { Width = 70, Text = "0", MaxLength = 10, TextAlignment = TextAlignment.Right };
            AutomationProperties.SetName(edit, "Индивидуальный выпуск, мм");
            row.Children.Add(edit);
            row.Children.Add(Text(" мм  ", "Muted"));
            assign.Content = "Назначить";
            reset.Content = "Сбросить все";
            reset.Margin = new Thickness(6, 0, 0, 0);
            assign.Click += delegate
            {
                double n;
                if (!double.TryParse(edit.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out n) || n < 0 || n > 100000)
                {
                    edit.BorderBrush = Brush("Danger");
                    edit.Focus();
                    edit.SelectAll();
                    return;
                }
                foreach (string key in preview.Marked) releases[key] = n;
                Queue();
            };
            edit.TextChanged += delegate { edit.ClearValue(Control.BorderBrushProperty); };
            reset.Click += delegate { releases.Clear(); Queue(); };
            row.Children.Add(assign);
            row.Children.Add(reset);
            preview.SelectionChanged += SelectionStatus;
            SelectionStatus();
            var box = new StackPanel();
            var note = Text("Выберите точки на плане. Оранжевым отмечены индивидуальные выпуски. Ноль оставляет защитный слой.", "Muted", 12);
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(0, 0, 0, 6);
            box.Children.Add(note);
            box.Children.Add(row);
            return new Border { Background = Brush("BlueWash"), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8), Child = box, Visibility = Visibility.Collapsed };
        }

        void Layer(Panel row, string group, string title, string color)
        {
            var button = new CheckBox { Content = title, IsChecked = true, Margin = new Thickness(0, 0, 14, 0),
                ToolTip = "Только видимость. Состав размещаемой арматуры не изменится.",
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)) };
            button.Checked += delegate { preview.Toggle(group, true); };
            button.Unchecked += delegate { preview.Toggle(group, false); };
            row.Children.Add(button);
        }

        double Number(string key, bool integer = false)
        {
            TextBox box = inputs[key];
            double n;
            if (!double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out n) || n < 0 || n > 1000000 || (integer && Math.Truncate(n) != n))
            {
                box.BorderBrush = Brush("Danger");
                throw new ArgumentException("Проверьте поле «" + box.Tag + "». " +
                    (integer ? "Введите целое число." : "Введите неотрицательное число в мм."));
            }
            return n;
        }

        void Queue()
        {
            if (!ready || loadingZone) return;
            timer.Stop();
            Current = null;
            preview.Marked.Clear();
            SelectionStatus();
            apply.IsEnabled = false;
            preview.Update(null, 0);
            preview.Zones = null;
            message.Text = "Обновляю схему…";
            summary.Text = "";
            timer.Start();
        }

        void Rebuild()
        {
            try
            {
                foreach (var box in inputs.Values) box.ClearValue(Control.BorderBrushProperty);
                var p = new VerticalSettings { Cage = cage, Cover = Number("cover"), Extension = Number("extension"),
                    Main = main.SelectedIndex < 0 ? null : barTypes[main.SelectedIndex],
                    Cross = cross.SelectedIndex < 0 ? null : barTypes[cross.SelectedIndex],
                    CrossStep = Number("cross"), Releases = releases, Pins = pins.IsChecked == true };
                if (p.Pins)
                {
                    p.PinEvery = (int)Number("pinEvery", true);
                    p.PinRows = (int)Number("pinRows", true);
                    p.PinTail = Number("pinTail");
                }
                if (cage)
                {
                    p.RowsX = (int)Number("nx", true);
                    p.RowsY = (int)Number("ny", true);
                    p.BottomZone = Number("bottom");
                    p.TopZone = Number("top");
                    if (p.BottomZone + p.TopZone > 0) p.DenseStep = Number("pitch");
                    p.Paired = ties.SelectedIndex == 1;
                    if (p.Paired) p.Lap = Number("lap");
                    if (p.Cross != null) tieBends.TryGetValue(p.Cross.Key, out p.TieBend);
                }
                else
                {
                    p.MainStep = Number("main");
                    p.Border = border.IsChecked == true;
                    if (p.Border) p.BorderTail = Number("tail");
                    if (extra.IsChecked == true)
                    {
                        p.Zones = ReadZones();
                        preview.Zones = p.Zones;
                        preview.ActiveZone = activeZone;
                    }
                }
                var paths = VerticalLayout.Build(shape, p);
                if (paths.Count * hosts > VerticalLayout.Limit)
                    throw new ArgumentException("Более 3 000 стержней в группе. Сократите выбор или измените шаг.");
                Current = paths;
                preview.Update(paths, p.Extension);
                string[] groups = paths.GroupBy(b => b.Group).Select(g =>
                    (g.Key == "Main" ? (cage ? "Продольные" : "Вертикальные") : g.Key == "Tie" ? (p.Paired ? "Скобы" : "Хомуты") :
                    g.Key == "Cross" ? "Горизонтальные" : g.Key == "Extra" ? "Усиление" :
                    g.Key == "Pin" ? "П-связи" : "Обрамление") + " " + g.Count()).ToArray();
                summary.Text = string.Join("   ·   ", groups) + "   ·   Всего " + (hosts > 1 ? paths.Count + " × " + hosts + " = " : "") + paths.Count * hosts;
                apply.IsEnabled = string.IsNullOrEmpty(blocked);
                message.Foreground = Brush(apply.IsEnabled ? "Muted" : "Danger");
                message.Text = !apply.IsEnabled ? blocked :
                    (p.Zones != null ? "Зон усиления " + p.Zones.Count + ". " : "") +
                    (shape.Openings.Count > 0 && !p.Border ? "Обрамление проёмов отключено. " : "") +
                    "Проверьте защитные слои, анкеровку и выпуски. Скрытые слои также войдут в модель.";
            }
            catch (Exception ex)
            {
                Current = null;
                apply.IsEnabled = false;
                preview.Update(null, 0);
                message.Foreground = Brush("Danger");
                message.Text = ex is ArgumentException ? ex.Message : "Не удалось построить схему. Проверьте параметры.";
                summary.Text = "Размещение приостановлено";
            }
        }
    }
}
