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
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.UI.Vertical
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
        readonly Dictionary<string, ReleaseTurn> releaseTurns = new Dictionary<string, ReleaseTurn>();
        readonly TextBlock selected = new TextBlock();
        readonly TextBlock releaseHint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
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
            Resources = new ResourceDictionary { Source = new Uri("/TrueBIM.Structures.UI;component/Controls.xaml", UriKind.Relative) };
            string header = cage ? "Колонны и пилоны" : "Армирование стен";
            Title = "TrueBIM · КР · " + header;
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

        // Keep selectors stretched. The mark occupies a separate column and never covers the control.
        static DockPanel WithHelp(FrameworkElement control, string title, string help)
        {
            var row = new DockPanel();
            AutomationProperties.SetName(control, title);
            HelpMark.Describe(control, help);
            Place(row, new HelpMark(title, help) { Margin = new Thickness(5, 0, 0, 0) }, Dock.Right);
            row.Children.Add(control);
            return row;
        }

        void Heading(string label, string help = null)
        {
            FrameworkElement title = Text(label, "Primary", 15, true);
            if (help != null) title = HelpMark.Beside(title, label, help);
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

        void Field(string key, string label, double initial, string help, Panel panel = null)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var box = new TextBox { Width = 96, Text = initial.ToString("0.###", CultureInfo.CurrentCulture), Tag = label,
                MaxLength = 12, TextAlignment = TextAlignment.Right };
            AutomationProperties.SetName(box, label);
            HelpMark.Describe(box, help);
            inputs.Add(key, box);
            if (key != "axisOffset" && key != "axisRise") box.TextChanged += delegate { Queue(); };
            box.GotKeyboardFocus += delegate { box.SelectAll(); };
            Place(row, box, Dock.Right);
            Place(row, new HelpMark(label, help) { Margin = new Thickness(0, 0, 5, 0) }, Dock.Right);
            var caption = Text(label, "Ink");
            caption.TextWrapping = TextWrapping.Wrap;
            caption.Margin = new Thickness(0, 0, 5, 0);
            row.Children.Add(caption);
            (panel ?? options).Children.Add(row);
        }

        void Types(ComboBox input, IReadOnlyList<BarTypeSpec> types, double diameter, string label, string help)
        {
            Heading(label, help);
            // Controls.xaml presents the selection as text. Retain the identity
            // by index so equal display names never collapse into the same type.
            input.ItemsSource = types.Select(t => string.Format(CultureInfo.CurrentCulture,
                "{0}  ·  Ø{1:0.##}", t.Name, t.Diameter)).ToArray();
            if (types.Count > 0) input.SelectedIndex = Enumerable.Range(0, types.Count)
                .OrderBy(i => Math.Abs(types[i].Diameter - diameter)).First();
            input.Margin = new Thickness(0, 0, 0, 4);
            input.SelectionChanged += delegate { Queue(); };
            AutomationProperties.SetName(input, label);
            HelpMark.Describe(input, help);
            options.Children.Add(input);
        }

        ChoiceBar Switch(string[] titles)
        {
            return new ChoiceBar(titles, (Style)Resources["Option"], null)
                { Height = 34, Style = (Style)Resources["Choice"], SelectedIndex = 0 };
        }

        StackPanel Toggle(CheckBox control, string label, string help)
        {
            var nested = new StackPanel { Visibility = Visibility.Collapsed };
            control.Content = label;
            control.Checked += delegate { nested.Visibility = Visibility.Visible; Queue(); };
            control.Unchecked += delegate { nested.Visibility = Visibility.Collapsed; Queue(); };
            var row = WithHelp(control, label, help);
            row.Margin = new Thickness(0, 5, 0, 0);
            options.Children.Add(row);
            options.Children.Add(nested);
            return nested;
        }

        void BuildOptions(IReadOnlyList<BarTypeSpec> types, double? cover)
        {
            Heading("Геометрия · мм");
            Field("cover", "Защитный слой", cover ?? 30,
                "Расстояние от поверхности бетона до наружной поверхности ближайшей арматуры, мм. Проверьте значение по проекту.");
            Field("extension", "Общий выпуск над верхом", 0,
                "На сколько миллиметров основные стержни выступают над верхней гранью. Ноль оставляет защитный слой. Для отдельных стержней выпуск можно изменить на плане.");
            Note((cover.HasValue ? "Слой из модели." : "Уточните слой по проекту.") +
                " При нулевом выпуске стержни заканчиваются под защитным слоем.");
            ProjectionFields();
            Types(main, types, cage ? 16 : 12, cage ? "Продольные стержни" : "Вертикальные стержни", cage
                ? "Тип и диаметр продольных стержней по периметру сечения. Список берётся из текущего проекта Revit."
                : "Тип и диаметр вертикальных стержней на обеих гранях стены. Для зон и обрамления можно выбрать отдельный тип.");
            if (cage)
            {
                Field("nx", "Вдоль X, шт. на грань", 3,
                    "Число продольных стержней на каждой грани вдоль местной оси X, включая два угловых. Введите целое число от 2 до 100.");
                Field("ny", "Вдоль Y, шт. на грань", 3,
                    "Число продольных стержней на каждой грани вдоль местной оси Y. Угловые стержни общие для двух граней. Введите целое число от 2 до 100.");
                Note("Количество включает угловые стержни.");
                GapOptions();
            }
            else Field("main", "Максимальный шаг", 200,
                "Предельное расстояние между осями вертикальных стержней вдоль стены, мм. При равномерной раскладке фактический шаг может быть меньше.");

            Types(cross, types, cage ? 8 : 10, cage ? "Поперечная арматура" : "Горизонтальные стержни", cage
                ? "Тип и диаметр хомутов или парных скоб из проекта Revit. Для П-связей можно отдельно выбрать другой тип."
                : "Тип горизонтальных стержней. По умолчанию этот тип используется и для горизонтального усиления, Г-узлов и П-связей.");
            Field("cross", "Максимальный шаг", 200, cage
                ? "Предельный шаг рядов хомутов или парных скоб по высоте, мм. В зонах учащения действует отдельный шаг."
                : "Предельное расстояние между осями горизонтальных стержней по высоте стены, мм. При равномерной раскладке фактический шаг может быть меньше.");
            if (cage)
            {
                ties = Switch(new[] { "Хомут", "Парные П-скобы" });
                ties.Margin = new Thickness(0, 4, 0, 4);
                options.Children.Add(WithHelp(ties, "Форма поперечной арматуры",
                    "Хомут охватывает сечение по периметру. Две встречные П-скобы перекрываются вдоль X и смещены друг относительно друга по высоте."));
                var paired = new StackPanel { Visibility = Visibility.Collapsed };
                Field("lap", "Нахлёст по X", 150,
                    "Длина общего участка полок двух встречных скоб вдоль местной оси X, мм. Проверьте по проекту, что нахлёст помещается между загибами.", paired);
                options.Children.Add(paired);
                ties.Changed += delegate { paired.Visibility = ties.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed; Queue(); };
                SetTieHooks(new Dictionary<string,string>());
                var hookRow = WithHelp(tieHook, "Крюки хомута",
                    "Один тип крюка на обоих концах. Проверяются разрешение для стержня и форма хомута из проекта. В плане показан контур без крюков. Для парных скоб крюки не используются.");
                options.Children.Add(hookRow);
                tieHook.SelectionChanged += delegate { Queue(); };
                ties.Changed += delegate { hookRow.Visibility = ties.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed; };
                Note("Для парных скоб задайте проектный нахлёст и проверьте разбежку по высоте.");
                Heading("Учащение хомутов");
                Field("bottom", "Длина зоны снизу", 0,
                    "Высота участка учащения вверх от первого ряда поперечной арматуры, мм. Ноль отключает нижнюю зону.");
                Field("top", "Длина зоны сверху", 0,
                    "Высота участка учащения вниз от последнего ряда поперечной арматуры, мм. Ноль отключает верхнюю зону.");
                Field("pitch", "Шаг в зонах", 100,
                    "Предельный шаг поперечной арматуры в нижней и верхней зонах, мм. Укажите значение не больше основного шага. При двух нулевых длинах поле не используется.");
            }
            else
            {
                Note("Обе грани. Вертикальная арматура снаружи, горизонтальная внутри.");
                Heading("Локальное усиление");
                WallFields();
                ZoneFieldsPanel();
                JointFields();
            }
            Heading("Поперечные связи");
            var links = Toggle(pins, "П-связи промежуточных пар",
                "Соединяет П-образными связями промежуточные пары основных стержней на противоположных гранях. Крайние пары пропускаются.");
            if (cage) PinOptions(links);
            else WallType(links, wallPin, "Тип П-связей", "Как горизонтальные");
            Field("pinEvery", "Интервал по X, пар", 2,
                "Частота связей вдоль X, от 1 до 10. При 1 связь ставится на каждой промежуточной паре, при 2 — через одну, начиная с первой.", links);
            Field("pinRows", "Интервал по высоте, рядов", 2,
                "Частота связей между рядами поперечной арматуры, от 1 до 10. При 1 используется каждый промежуток, при 2 — каждый второй.", links);
            Field("pinTail", "Длина полки от оси", 70,
                "Расстояние вдоль X от оси перемычки П-связи до конца полки, мм. Полка должна охватывать основной стержень и помещаться до соседней связи.", links);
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
            Place(panel, WithHelp(views, "Вид схемы", cage
                ? "Переключает проекцию предпросмотра. На плане можно выбрать отдельные стержни и задать их выпуски."
                : "На плане можно задать выпуски отдельных стержней. На фасаде можно выбрать зону усиления для редактирования."), Dock.Top);
            var legend = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
            Layer(legend, "Main", cage ? "Продольные" : "Вертикальные", "#235FB8");
            Layer(legend, cage ? "Tie" : "Cross", cage ? "Хомуты / скобы" : "Горизонтальные", "#128370");
            if (!cage && shape.Openings.Count > 0) Layer(legend, "Border", "Проёмы", "#BE6B13");
            if (!cage && shape.Openings.Count > 0)
            {
                Layer(legend, "JambU", "Боковые П", "#14697D");
                Layer(legend, "LintelU", "Верх / низ П", "#9E3756");
            }
            if (!cage && teeOptions.Length > 0) Layer(legend, "TeeU", "Т-стык", "#4A529E");
            if (!cage) Layer(legend, "Extra", "Зоны", "#7A4BC4");
            if (!cage && shape.Contacts != null) Layer(legend, "Edge", "Торцы", "#925B10");
            if (!cage && (shape.StartReturn != null || shape.EndReturn != null))
                Layer(legend, "Joint", "Г-узлы", "#A45118");
            if (shape.Incoming.Count != 0) Layer(legend, "Incoming", "Смежные", "#607288");
            Layer(legend, "Pin", "П-связи", "#B94676");
            Place(panel, WithHelp(legend, "Видимость арматуры", VisibilityHelp), Dock.Top);
            Place(panel, editor, Dock.Top);
            var hint = Text("Вкладка «План» — выпуски по стержням   ·   Колесо — масштаб   ·   Двойной щелчок — вписать", "Muted", 12);
            hint.TextWrapping = TextWrapping.Wrap;
            Place(panel, hint, Dock.Bottom);
            summary.Foreground = Brush("Primary");
            summary.FontWeight = FontWeights.SemiBold;
            summary.TextWrapping = TextWrapping.Wrap;
            summary.Margin = new Thickness(0, 9, 0, 6);
            Place(panel, summary, Dock.Bottom);
            panel.SizeChanged += delegate
            {
                var room = panel.ActualHeight < 445 ? Visibility.Collapsed : Visibility.Visible;
                hint.Visibility = room;
                releaseHint.Visibility = room;
            };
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
            const string releaseTitle = "Индивидуальный выпуск, мм";
            const string releaseHelp = "Выберите точки на плане и нажмите «Назначить». Указанная длина заменит общий выпуск для этих стержней. «Сбросить все» вернёт общий выпуск для всех стержней.";
            AutomationProperties.SetName(edit, releaseTitle);
            HelpMark.Describe(edit, releaseHelp);
            var value = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 6, 0) };
            value.Children.Add(edit);
            value.Children.Add(HelpMark.Beside(Text(" мм", "Muted"), releaseTitle, releaseHelp));
            row.Children.Add(value);
            var turnChoice = new ComboBox
            {
                ItemsSource = new[] { "Как у всех", "Прямой", "Наружу", "+X", "−X", "+Y", "−Y" },
                SelectedIndex = 0, Width = 110
            };
            var turnPicker = WithHelp(turnChoice, "Направление выпуска",
                "Для выбранных точек можно оставить общую настройку, сделать прямой выпуск или указать направление полки. Нулевой выпуск отменяет загиб.");
            turnPicker.Visibility = Visibility.Collapsed;
            turnPicker.Margin = new Thickness(0, 0, 6, 0);
            bend.Checked += delegate { turnPicker.Visibility = Visibility.Visible; };
            bend.Unchecked += delegate { turnChoice.SelectedIndex = 0; turnPicker.Visibility = Visibility.Collapsed; };
            row.Children.Add(turnPicker);
            if (cage) ShiftOptions(row);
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
                AxisShift shift;
                try
                {
                    shift = SelectedShift();
                    if (shift != null && n <= 0) throw new ArgumentException("Введите высоту индивидуального выпуска.");
                }
                catch (ArgumentException ex) { message.Text = ex.Message; message.Foreground = Brush("Danger"); return; }
                foreach (string key in preview.Marked)
                {
                    if (shift == null) shifts.Remove(key); else shifts[key] = shift;
                    releases[key] = n;
                    if (n > 0 && bend.IsChecked == true && turnChoice.SelectedIndex > 0)
                        releaseTurns[key] = (ReleaseTurn)(turnChoice.SelectedIndex - 1);
                    else releaseTurns.Remove(key);
                }
                Queue();
            };
            edit.TextChanged += delegate { edit.ClearValue(Control.BorderBrushProperty); };
            reset.Click += delegate
            {
                if (releases.Count != 0 && MessageBox.Show(this, "Снять все индивидуальные выпуски, направления и смещения?",
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                releases.Clear(); releaseTurns.Clear(); shifts.Clear(); Queue();
            };
            row.Children.Add(assign);
            row.Children.Add(reset);
            preview.SelectionChanged += SelectionStatus;
            SelectionStatus();
            var box = new StackPanel();
            releaseHint.Text = "Выберите точки на плане. Оранжевым отмечены индивидуальные выпуски. Ноль оставляет защитный слой.";
            releaseHint.Foreground = Brush("Muted");
            releaseHint.Margin = new Thickness(0, 0, 0, 6);
            box.Children.Add(releaseHint);
            box.Children.Add(row);
            return new Border { Background = Brush("BlueWash"), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8), Child = box, Visibility = Visibility.Collapsed };
        }

        const string VisibilityHelp = "Флажки показывают или скрывают группы стержней только в предпросмотре. Состав арматуры для размещения в Revit не изменится.";

        void Layer(Panel row, string group, string title, string color)
        {
            var button = new CheckBox { Content = title, IsChecked = true, Margin = new Thickness(0, 0, 14, 0),
                ToolTip = VisibilityHelp,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)) };
            HelpMark.Describe(button, VisibilityHelp);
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
            clearance.Text = riseInfo.Text = "";
            preview.Gap = null;
            proposedRise = null;
            suggest.Visibility = Visibility.Collapsed;
            preview.Marked.Clear();
            SelectionStatus();
            apply.IsEnabled = false;
            // Disable interaction while the previous revision is visible. Avoid flashing
            // an empty view between consecutive keystrokes or zone drag events.
            preview.IsHitTestVisible = false;
            preview.Opacity = 0.62;
            message.Text = "Обновляю схему…";
            summary.Text = "";
            timer.Start();
        }

        void Rebuild()
        {
            try
            {
                preview.IsHitTestVisible = true;
                preview.Opacity = 1;
                preview.Zones = null;
                preview.Frames = null;
                foreach (var box in inputs.Values) box.ClearValue(Control.BorderBrushProperty);
                var p = new VerticalSettings { Cage = cage, Cover = Number("cover"), Extension = Number("extension"),
                    Main = main.SelectedIndex < 0 ? null : barTypes[main.SelectedIndex],
                    Cross = cross.SelectedIndex < 0 ? null : barTypes[cross.SelectedIndex],
                    CrossStep = Number("cross"), Releases = releases, Pins = pins.IsChecked == true };
                ReadBends(p);
                RiseFeedback(p);
                p.AxisShifts = shifts;
                PinSymbolKey = null;
                if (cage && p.Pins && pinMode.SelectedIndex > 0) PinSymbolKey = symbolKeys[(string)pinMode.SelectedItem];
                if (p.Pins)
                {
                    if (cage) p.CagePin = DetailType(pinBar);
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
                    ReadWallFields(p);
                    if (extra.IsChecked == true)
                    {
                        p.Zones = ReadZones();
                        preview.Zones = p.Zones;
                        preview.ActiveZone = activeZone;
                    }
                }
                var paths = BuildWithReleases(p);
                if (paths.Count * hosts > VerticalLayout.Limit)
                    throw new ArgumentException("Более 3 000 стержней в группе. Сократите выбор или измените шаг.");
                var invalidGap = cage ? CheckCage(paths) : null;
                preview.SymbolicPins = PinSymbolKey != null;
                preview.Update(paths, p.Turn == ReleaseTurn.Straight ? 0 : p.ReceivingDepth);
                if (invalidGap != null)
                {
                    message.Text = invalidGap;
                    message.Foreground = Brush("Danger");
                    summary.Text = "Проверьте просвет";
                    apply.IsEnabled = false;
                    Current = null;
                    return;
                }
                Current = paths;
                string[] groups = paths.GroupBy(b => b.Group).Select(g =>
                    (g.Key == "Main" ? (cage ? "Продольные" : "Вертикальные") : g.Key == "Tie" ? (p.Paired ? "Скобы" : "Хомуты") :
                    g.Key == "Cross" ? "Горизонтальные" : g.Key == "Extra" ? "Усиление" :
                    g.Key == "JointStart" ? "Г слева" : g.Key == "JointEnd" ? "Г справа" :
                    g.Key == "EdgeLeft" ? "П слева" : g.Key == "EdgeRight" ? "П справа" :
                    g.Key == "TeeU" ? "Т-стык" : g.Key == "JambU" ? "Боковые П" : g.Key == "LintelU" ? "Верх / низ П" :
                    g.Key == "Pin" ? "П-связи" : "Обрамление") + " " + g.Count()).ToArray();
                summary.Text = string.Join("   ·   ", groups) + "   ·   Всего " + (hosts > 1 ? paths.Count + " × " + hosts + " = " : "") + paths.Count * hosts;
                if (!cage) summary.Text += "   ·   Элементов Revit " + (GroupWallRows ? WallRows.Pack(shape, paths).Count : paths.Count) * hosts;
                if (p.Turn != ReleaseTurn.Straight)
                    summary.Text += "   ·   Г-выпусков " + (paths.Count(b => b.Group == "Main" && b.Points.Count == 3) * hosts);
                if (PinSymbolKey != null)
                {
                    int count = paths.Count(b => b.Group == "Pin");
                    summary.Text = string.Format("Стержней {0}   ·   Условных П-связей {1}   ·   Семейств {2}",
                        (paths.Count - count) * hosts, count * hosts, hosts);
                }
                if (shifts.Count != 0) summary.Text += "   ·   Смещено осей " + shifts.Count;
                apply.IsEnabled = string.IsNullOrEmpty(blocked);
                message.Foreground = Brush(apply.IsEnabled ? "Muted" : "Danger");
                message.Text = !apply.IsEnabled ? blocked :
                    (TieHookKey == null ? "" : "На плане показан контур без крюков. Проверьте выбранный тип и узел замыкания. ") +
                    (p.Turn != ReleaseTurn.Straight ? "Плита показана условно. " : "") +
                    (p.Zones != null ? "Зон усиления " + p.Zones.Count + ". " : "") +
                    (shape.Openings.Count > 0 && !p.Border && p.OpeningU == null ? "Обрамление проёмов отключено. " : "") +
                    (p.OpeningU != null && p.OpeningU.Sides == OpeningEdges.Pier ? "П-скобы только в выбранном простенке. " : "") +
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
