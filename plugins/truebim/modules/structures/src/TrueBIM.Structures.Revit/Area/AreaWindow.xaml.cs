using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.UI;

namespace TrueBIM.Structures.Revit.Area
{
    internal partial class AreaWindow : Window
    {
        private readonly SlabSnapshot slab;
        private readonly double[] cover;
        private readonly CheckBox[] enabled = new CheckBox[4];
        private readonly ComboBox[] types = new ComboBox[4];
        private readonly TextBox[] steps = new TextBox[4];
        private readonly TextBlock[] summaries = new TextBlock[4];
        private AreaLayout layout;
        private bool copying;
        internal AreaRequest Request { get; private set; }
        internal bool Accepted { get; private set; }

        internal AreaWindow(SlabSnapshot host, double[] covers, List<AreaChoice> systems,
            List<BarTypeSpec> bars, AreaRequest request, AreaLayout plan, string problem)
        {
            WindowResources.EnsureLoaded();
            InitializeComponent();
            HelpMark.Describe(Systems, SystemLabel.Help);
            HelpMark.Describe(Major, MajorLabel.Help);
            HelpMark.Describe(ShowTop, VisibilityHelp.Text);
            HelpMark.Describe(ShowBottom, VisibilityHelp.Text);
            slab = host;
            cover = covers;
            Request = request;
            layout = plan;
            HostTitle.Text = string.Format("{0}   ·   {1:0.##} × {2:0.##} × {3:0.##} мм   ·   проёмов {4}",
                host.Name, host.Length, host.Width, host.Thickness, host.Openings.Count);
            HostTitle.ToolTip = HostTitle.Text;
            Covers.Text = string.Format("Верх {0:0.##}   ·   низ {1:0.##}   ·   бок {2:0.##} мм", cover[0], cover[1], cover[2]);
            Systems.ItemsSource = systems;
            Systems.SelectedItem = request == null ? systems[0] : request.System;
            Major.SelectedIndex = request == null || request.MajorX ? 0 : 1;
            for (int i = 0; i < 4; i++) AddRow(i, bars, request == null ? null : request.Layers[i]);
            Systems.SelectionChanged += Invalidate;
            Major.SelectionChanged += Invalidate;
            Diagram.Picked += delegate(string text) { Info.Text = string.IsNullOrEmpty(text) ? Hint() : text; };
            Render();
            if (!string.IsNullOrWhiteSpace(problem)) Warn("Проба отменена. " + problem);
        }

        private void AddRow(int i, List<BarTypeSpec> bars, GridSpec grid)
        {
            var row = new DockPanel { Margin = new Thickness(0, 7, 0, 2) };
            enabled[i] = new CheckBox
            {
                Content = AreaLayout.Labels[i], Width = LayerColumn.Width.Value, IsChecked = grid == null || grid.Enabled,
                Foreground = (Brush)FindResource(i < 2 ? "TopInk" : "BottomInk")
            };
            types[i] = new ComboBox
            {
                ItemsSource = bars, Margin = new Thickness(0, 0, 7, 0),
                SelectedItem = grid == null ? null : grid.Type, IsEnabled = enabled[i].IsChecked == true,
                ToolTip = AreaLayout.Labels[i] + " · тип стержня"
            };
            steps[i] = new TextBox
            {
                Text = grid == null ? "200" : grid.Step.ToString("R"), Width = StepColumn.Width.Value, MaxLength = 12,
                IsEnabled = enabled[i].IsChecked == true, ToolTip = AreaLayout.Labels[i] + " · максимальный шаг, мм"
            };
            HelpMark.Describe(enabled[i], LayerLabel.Help);
            HelpMark.Describe(types[i], BarLabel.Help);
            HelpMark.Describe(steps[i], StepLabel.Help);
            AutomationProperties.SetName(types[i], (string)types[i].ToolTip);
            AutomationProperties.SetName(steps[i], (string)steps[i].ToolTip);
            enabled[i].Click += Invalidate;
            types[i].SelectionChanged += Invalidate;
            steps[i].TextChanged += Invalidate;
            DockPanel.SetDock(steps[i], Dock.Right);
            row.Children.Add(enabled[i]);
            row.Children.Add(steps[i]);
            row.Children.Add(types[i]);
            Rows.Children.Add(row);
            summaries[i] = new TextBlock { Style = (Style)FindResource("Caption"), TextWrapping = TextWrapping.Wrap };
            Rows.Children.Add(summaries[i]);
        }

        private string Hint()
        {
            return layout == null ? "Показан контур плиты. Выберите типы стержней и выполните проверку." :
                "Фактические оси пробной системы. Видимость на схеме не меняет состав записи.";
        }

        private void Render()
        {
            for (int i = 0; i < 4; i++)
            {
                bool active = enabled[i].IsChecked == true;
                steps[i].IsEnabled = types[i].IsEnabled = active;
                summaries[i].Text = layout == null ? (active && types[i].SelectedItem == null ?
                    "Выберите тип стержня" : "") : layout.Summary[i];
            }
            Diagram.ShowPlan(slab, layout == null ? null : layout.Plan);
            Info.Text = Hint();
            Stage.Text = layout == null ? "1   Параметры" : "2   Проверка осей";
            Next.Content = layout == null ? "Проверить в Revit" : "Создать область";
            Status.Foreground = (Brush)FindResource(layout == null ? "Muted" : "Success");
            Status.Text = layout == null ? "Пробное построение будет отменено до показа результата." :
                string.Format("Проба отменена. {0} отрезков   ·   {1:0.##} м. Проверьте слои и шаг перед созданием.",
                    layout.Plan.Bars.Count, layout.Plan.Bars.Sum(b => b.Length) / 1000);
            Status.ToolTip = null;
        }

        private void Invalidate(object sender, RoutedEventArgs args)
        {
            if (!IsInitialized || copying) return;
            bool redraw = layout != null;
            layout = null;
            Request = null;
            if (redraw || !(sender is TextBox)) Render();
            else
            {
                Status.Foreground = (Brush)FindResource("Muted");
                Status.Text = "Проверьте параметры перед пробным построением.";
                Status.ToolTip = null;
            }
        }

        private void CopyToLower(object sender, RoutedEventArgs args)
        {
            copying = true;
            try
            {
                for (int i = 0; i < 2; i++)
                {
                    enabled[i + 2].IsChecked = enabled[i].IsChecked;
                    types[i + 2].SelectedItem = types[i].SelectedItem;
                    steps[i + 2].Text = steps[i].Text;
                }
            }
            finally { copying = false; Invalidate(this, args); }
        }

        private void Warn(string message)
        {
            Status.Text = message;
            Status.ToolTip = message;
            Status.Foreground = (Brush)FindResource("Danger");
        }

        private void Continue(object sender, RoutedEventArgs args)
        {
            try
            {
                if (layout != null && Request != null)
                {
                    if (MessageBox.Show(this, "Создать штатную область на выбранной плите?\n" + HostTitle.Text +
                        "\n\nВключены все отмеченные слои, в том числе скрытые на схеме. Обрамление не создаётся. " +
                        "Подтвердите проверку параметров конструктором.", "TrueBIM · КР • Подтверждение",
                        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    Accepted = true;
                }
                else
                {
                    var grids = new GridSpec[4];
                    for (int i = 0; i < 4; i++)
                    {
                        bool active = enabled[i].IsChecked == true;
                        var type = types[i].SelectedItem as BarTypeSpec;
                        if (active && type == null)
                        {
                            types[i].Focus();
                            Warn(AreaLayout.Labels[i] + " — выберите тип стержня.");
                            return;
                        }
                        double spacing;
                        if (!double.TryParse(steps[i].Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                            CultureInfo.InvariantCulture, out spacing))
                        {
                            if (active) { steps[i].Focus(); Warn(AreaLayout.Labels[i] + " — введите шаг в мм."); return; }
                            spacing = 200;
                        }
                        grids[i] = new GridSpec(active, type, spacing, 0);
                    }
                    Request = new AreaRequest(Systems.SelectedItem as AreaChoice, Major.SelectedIndex == 0, grids);
                    Request.Check(slab, cover);
                }
                DialogResult = true;
            }
            catch (Exception ex) { Warn(ex.Message); }
        }

        private void ToggleLayers(object sender, RoutedEventArgs args)
        {
            Diagram.SetVisible(ShowTop.IsChecked == true, ShowBottom.IsChecked == true, false);
        }
        private void ZoomOut(object sender, RoutedEventArgs args) { Diagram.ZoomBy(0.8); }
        private void ZoomIn(object sender, RoutedEventArgs args) { Diagram.ZoomBy(1.25); }
        private void Fit(object sender, RoutedEventArgs args) { Diagram.Fit(); }
    }
}
