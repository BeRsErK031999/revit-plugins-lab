using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TrueBIM.Structures.UI.OpeningReview
{
    // The host invokes this window modally. Only Calculate may call the Revit
    // delegate, on the same thread, and the result expires on the next edit.
    public partial class OpeningWindow : Window
    {
        OpeningContext context;
        readonly ReinforcementDrafts draft;
        public Func<double, OpeningContext> Regroup { get; set; }
        double activeGap;
        readonly Func<OpeningInput, OpeningPreview> check;
        readonly List<TextBox> diameters = new List<TextBox>(), depths = new List<TextBox>();
        readonly List<TextBox> edits = new List<TextBox>();
        readonly CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
        bool busy, ready;
        int revision;
        Control invalid;

        sealed class FrameChoice
        {
            public string Key { get; set; }
            public string Name { get; set; }
            public override string ToString() { return Name; }
        }

        public OpeningWindow(OpeningContext context, Func<OpeningInput, OpeningPreview> preview)
            : this(context, preview, null) { }

        public OpeningWindow(OpeningContext context, Func<OpeningInput, OpeningPreview> preview, ReinforcementDrafts draft)
        {
            if (context == null || preview == null) throw new ArgumentNullException(context == null ? "context" : "preview");
            this.context = context;
            this.draft = draft;
            activeGap = context.GroupGap;
            check = preview;
            InitializeComponent();
            SizeChanged += delegate
            {
                // Preserve an interactive drawing when the check returns many notices.
                double extra = Math.Max(0, ActualHeight - MinHeight);
                SummaryScroll.MaxHeight = Math.Min(56, 35 + extra * .25);
                Warnings.MaxHeight = Math.Min(86, 35 + extra * .35);
            };
            Height = Math.Min(Height, SystemParameters.WorkArea.Height - 12);
            Width = Math.Min(Width, SystemParameters.WorkArea.Width - 12);
            Subtitle.Text = context.Caption;
            Subtitle.ToolTip = context.Caption;
            Counts.Text = string.Format("Отверстий {0}   ·   Групп со стержнями {1}   ·   Перешейков {2}",
                context.Holes, context.Groups, context.Piers);
            Note.Text = context.Notice;
            GroupGap.Text = activeGap.ToString("R", ru);
            if (context.Holes < 2) GapRow.Visibility = Visibility.Collapsed;
            else Remember(GroupGap, GroupGap.Name);
            if (context.Groups == 0) Distances.Visibility = LayerPanel.Visibility = Visibility.Collapsed;
            else SetupLayers();
            if (context.Groups == 0 && context.Piers == 0) Anchors.Visibility = Visibility.Collapsed;
            if (context.ConcreteB40) Concrete.Text = "1,40";
            if (context.Piers == 0) Piers.Visibility = Visibility.Collapsed;
            else
            {
                FrameType.ItemsSource = context.FrameTypes.Select(f => new FrameChoice { Key = f.Key, Name = f.Value }).ToArray();
                FrameType.SelectedValue = PreferredFrame();
                if (context.FrameTypes.Count == 0)
                {
                    NoFrame.Visibility = Visibility.Visible;
                    FrameType.IsEnabled = Calculate.IsEnabled = false;
                }
            }
            FrameType.SelectionChanged += delegate
            {
                if (!busy && draft != null && FrameType.SelectedValue is string)
                    draft.FrameKey = (string)FrameType.SelectedValue;
                InvalidateResult();
            };
            foreach (var box in new[] { OffsetA, PitchB, Cover, Steel, Concrete, Extension }) Remember(box, box.Name);
            edits.AddRange(new[] { OffsetA, PitchB, Cover, Steel, Concrete, GroupGap, Extension });
            GroupGap.TextChanged += delegate { if (!busy && Regroup != null) Calculate.IsEnabled = true; };
            foreach (var box in edits) box.TextChanged += delegate { InvalidateResult(); };

            Plan.SetBase(context.Paths);
            Plan.Selection = text => Pick.Text = text ?? "Колесо — масштаб   ·   Перетаскивание — сдвиг";
            Plan.Scaled = factor => Scale.Text = factor.ToString("P0", ru);
            Plan.Fit();
            Fit.Click += delegate { Plan.Fit(); };
            Smaller.Click += delegate { Plan.Zoom(.8); };
            Larger.Click += delegate { Plan.Zoom(1.25); };
            foreach (var toggle in new[] { ShowTop, ShowBottom, ShowBends, ShowFrames })
            {
                toggle.Checked += VisibilityChanged;
                toggle.Unchecked += VisibilityChanged;
            }
            Calculate.Click += Verify;
            Confirm.Checked += Confirmed;
            Confirm.Unchecked += Confirmed;
            Write.Click += delegate { if (Accepted()) DialogResult = true; };
            Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) { if (busy) e.Cancel = true; };
            InvalidateResult();
        }

        string PreferredFrame()
        {
            if (draft == null || draft.FrameKey == null) return context.PreviousFrameKey;
            // A deleted type must not silently turn into another type.
            return context.FrameTypes.ContainsKey(draft.FrameKey) ? draft.FrameKey : null;
        }

        void Remember(TextBox box, string key)
        {
            if (draft == null) return;
            string value;
            if (draft.Opening.TryGetValue(key, out value)) box.Text = value;
            // Subscribe after initialization. An untouched model default
            // (e.g. concrete B40) must not override a different floor.
            box.TextChanged += delegate { draft.Opening[key] = box.Text; };
        }

        void VisibilityChanged(object sender, RoutedEventArgs e)
        {
            Plan.ShowLayers(ShowTop.IsChecked == true, ShowBottom.IsChecked == true,
                ShowBends.IsChecked == true, ShowFrames.IsChecked == true);
        }

        void SetupLayers()
        {
            bool hasSource = context.Background.Any(row => row != null && row.Count != 0);
            if (!hasSource)
            {
                SourceColumn.Width = new GridLength(0);
                SourceHeader.Visibility = Visibility.Collapsed;
            }
            string[] labels = { "Верх · буквы", "Верх · цифры", "Низ · буквы", "Низ · цифры" };
            for (int i = 0; i < labels.Length; i++)
            {
                Layers.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var caption = new TextBlock { Text = labels[i], VerticalAlignment = VerticalAlignment.Center,
                    Foreground = Brush(i < 2 ? "TopInk" : "BottomInk") };
                Cell(caption, i, 0);
                var diameter = LayerBox("Diameter", labels[i] + ", диаметр", "10", i, 1);
                var depth = LayerBox("Depth", labels[i] + ", до оси", i == 0 || i == 3 ? "45" : "35", i, 2);
                diameters.Add(diameter);
                depths.Add(depth);
                if (i >= context.Background.Length || context.Background[i] == null || context.Background[i].Count == 0) continue;
                var source = new ComboBox
                {
                    ItemsSource = context.Background[i].Select(l => new { Value = l,
                        Name = string.Format(ru, "Ø{0:g} · {1:g}", l.Diameter, l.Depth) }).ToArray(),
                    DisplayMemberPath = "Name", SelectedValuePath = "Value",
                    ToolTip = "Подставить диаметр и расстояние до оси из фона"
                };
                RegisterName("FromBackground" + i, source);
                AutomationProperties.SetName(source, labels[i] + ", из фона");
                source.SelectionChanged += delegate
                {
                    var value = source.SelectedValue as LayerInput;
                    if (value == null) return;
                    diameter.Text = value.Diameter.ToString("g", ru);
                    depth.Text = value.Depth.ToString("g", ru);
                    source.SelectedIndex = -1;
                };
                Cell(source, i, 3);
            }
        }

        void Cell(FrameworkElement element, int index, int column)
        {
            element.Margin = new Thickness(0, 5, column < 3 ? 5 : 0, 0);
            Grid.SetRow(element, index + 1);
            Grid.SetColumn(element, column);
            Layers.Children.Add(element);
        }

        TextBox LayerBox(string id, string label, string value, int i, int col)
        {
            var box = new TextBox { Text = value };
            AutomationProperties.SetName(box, label);
            RegisterName(id + i, box);
            Remember(box, id + i);
            box.TextChanged += delegate { InvalidateResult(); };
            Cell(box, i, col);
            return box;
        }

        Brush Brush(string key) { return (Brush)FindResource(key); }

        void Message(string text, string key)
        {
            Status.Text = text;
            Status.Foreground = Brush(key);
            var scroll = Status.Parent as ScrollViewer;
            if (scroll != null) scroll.ScrollToTop();
        }

        void InvalidateResult()
        {
            revision++;
            ready = Write.IsEnabled = false;
            if (invalid != null)
            {
                invalid.ClearValue(BorderBrushProperty);
                invalid = null;
            }
            Confirm.IsChecked = false;
            Confirm.Visibility = Warnings.Visibility = Visibility.Collapsed;
            Warnings.Clear();
            SummaryScroll.ScrollToTop();
            Plan.SetOverlay(null);
            Straight.Text = Bends.Text = Frames.Text = Replaced.Text = "—";
            Summary.Text = context.Groups == 0 && context.Piers == 0
                ? "Новых деталей нет. Проверьте, остались ли элементы от предыдущего запуска."
                : "Пока показана геометрия плиты. Проверьте параметры, чтобы увидеть раскладку.";
            double gap;
            if (context.Holes > 1 && !ReinforcementDrafts.TryGap(GroupGap.Text, out gap))
                Message("Исправьте порог объединения. Пока показаны группы для " + activeGap.ToString("0.###", ru) + " мм.", "Danger");
            else if (context.Piers > 0 && context.FrameTypes.Count == 0)
                Message(NoFrame.Text, "Danger");
            else Message("Пробная запись в Revit с откатом. В совместной модели может потребоваться заимствование элементов.", "Muted");
        }

        double Number(TextBox field)
        {
            double value;
            if (double.TryParse(field.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out value) && value > 0 && !double.IsInfinity(value)) return value;
            invalid = field;
            throw new InvalidOperationException(AutomationProperties.GetName(field) + " — введите число больше нуля.");
        }

        OpeningInput Read()
        {
            var input = new OpeningInput { Cover = Number(Cover), GroupGap = activeGap };
            if (context.Groups > 0)
            {
                input.A = Number(OffsetA);
                input.B = Number(PitchB);
                input.Layers = new LayerInput[4];
                for (int i = 0; i < 4; i++) input.Layers[i] = new LayerInput(Number(diameters[i]), Number(depths[i]));
            }
            if (context.Groups > 0 || context.Piers > 0)
            {
                input.Rs = Number(Steel);
                input.Rbt = Number(Concrete);
            }
            if (context.Piers > 0)
            {
                input.FrameKey = FrameType.SelectedValue as string;
                if (!string.IsNullOrWhiteSpace(Extension.Text)) input.MinExtension = Number(Extension);
                if (string.IsNullOrEmpty(input.FrameKey))
                {
                    invalid = FrameType;
                    throw new InvalidOperationException("Выберите тип погонного каркаса для перешейков.");
                }
            }
            return input;
        }

        void Verify(object sender, RoutedEventArgs e)
        {
            if (busy || !Calculate.IsEnabled) return;
            InvalidateResult();
            int requested = revision;
            busy = true;
            try
            {
                double gap = Number(GroupGap);
                if (gap != activeGap)
                {
                    if (Regroup == null) throw new InvalidOperationException("Перечитайте отверстия в Revit.");
                    var refreshed = Regroup(gap);
                    var key = FrameType.SelectedValue as string;
                    context = refreshed;
                    activeGap = gap;
                    Counts.Text = string.Format("Отверстий {0}   ·   Групп со стержнями {1}   ·   Перешейков {2}",
                        context.Holes, context.Groups, context.Piers);
                    Distances.Visibility = LayerPanel.Visibility = context.Groups > 0 ? Visibility.Visible : Visibility.Collapsed;
                    if (context.Groups > 0 && diameters.Count == 0) SetupLayers();
                    Anchors.Visibility = context.Groups + context.Piers > 0 ? Visibility.Visible : Visibility.Collapsed;
                    Piers.Visibility = context.Piers > 0 ? Visibility.Visible : Visibility.Collapsed;
                    FrameType.ItemsSource = context.FrameTypes.Select(f => new FrameChoice { Key = f.Key, Name = f.Value }).ToArray();
                    FrameType.SelectedValue = key != null && context.FrameTypes.ContainsKey(key) ? key : PreferredFrame();
                    FrameType.IsEnabled = context.FrameTypes.Count > 0;
                    NoFrame.Visibility = FrameType.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
                    Plan.SetBase(context.Paths);
                    Plan.Fit();
                    Message("Порог изменён. Сверьте группы и тип каркаса. Снова нажмите «Проверить раскладку».", "Primary");
                    return;
                }
                OpeningInput input = Read();
                Cursor = Cursors.Wait;
                Calculate.IsEnabled = Fields.IsEnabled = false;
                Message("Проверяю раскладку в выбранной плите…", "Primary");
                var result = check(input);
                if (requested != revision) return;
                if (result == null) throw new InvalidOperationException("Проверка не вернула результата.");
                Plan.SetOverlay(result.Paths);
                Straight.Text = result.Straight.ToString(ru);
                Bends.Text = result.Bends.ToString(ru);
                Frames.Text = result.Frames.ToString(ru);
                Replaced.Text = result.Replaced.ToString(ru);
                Summary.Text = result.Summary;
                SummaryScroll.ScrollToTop();
                if (result.Warnings.Count > 0)
                {
                    Warnings.Text = string.Join(Environment.NewLine, result.Warnings);
                    Warnings.Visibility = Visibility.Visible;
                    Warnings.ScrollToHome();
                }
                ready = result.CanApply;
                if (ready && (result.Replaced > 0 || result.Warnings.Count > 0 ||
                    (result.Straight == 0 && result.Bends == 0 && result.Frames == 0)))
                    Confirm.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                // A failed check must not allow the last successful plan to be applied.
                ready = false;
                if (invalid != null)
                {
                    invalid.BorderBrush = Brush("Danger");
                    invalid.BringIntoView();
                    invalid.Focus();
                    var box = invalid as TextBox;
                    if (box != null) box.SelectAll();
                }
                Message(ex.Message, "Danger");
                return;
            }
            finally
            {
                Cursor = null;
                Calculate.IsEnabled = Fields.IsEnabled = true;
                busy = false;
            }
            Confirmed(null, null);
        }

        bool Accepted() { return ready && !busy && (Confirm.Visibility != Visibility.Visible || Confirm.IsChecked == true); }

        void Confirmed(object sender, RoutedEventArgs e)
        {
            Write.IsEnabled = Accepted();
            if (!ready) Message("Запись недоступна. Проверьте итог и замечания.", "Caution");
            else if (!Write.IsEnabled) Message("Проверьте изменения и подтвердите их под планом.", "Caution");
            else Message("Раскладка проверена. Запись изменит выбранную плиту.", "Success");
        }
    }
}
