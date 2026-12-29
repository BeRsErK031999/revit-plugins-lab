using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace TrueBIM.Structures.UI.Vertical
{
    public sealed class WallSelection
    {
        public long Id;
        public int Group;
        public string Dimensions, Difference, Block;
        public bool Included;
    }

    public sealed class WallSelectionWindow : Window
    {
        readonly WallSelection[] walls;
        readonly Button next = new Button();
        readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        public bool Locate { get; private set; }

        public WallSelectionWindow(IEnumerable<WallSelection> entries)
        {
            walls = entries.ToArray();
            Resources = new ResourceDictionary { Source = new Uri("/TrueBIM.Structures.UI;component/Controls.xaml", UriKind.Relative) };
            Title = "TrueBIM · КР · Состав групп стен";
            Width = Math.Min(980, SystemParameters.WorkArea.Width);
            Height = Math.Min(580, SystemParameters.WorkArea.Height);
            MinWidth = Math.Min(710, Width);
            MinHeight = Math.Min(370, Height);
            Background = new SolidColorBrush(Color.FromRgb(245, 247, 250));
            Foreground = (Brush)Resources["Ink"];
            FontFamily = new FontFamily("Segoe UI");
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            var panel = new DockPanel { Margin = new Thickness(18) };
            Content = panel;
            var heading = new StackPanel();
            heading.Children.Add(new TextBlock { Text = "Проверьте группы стен", FontSize = 21, FontWeight = FontWeights.SemiBold });
            heading.Children.Add(new TextBlock { Text = "У каждой группы своя схема. Снимите отметки у исключаемых стен. " +
                "Все изменения применятся вместе после последнего подтверждения.", Margin = new Thickness(0, 4, 0, 14),
                TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Resources["Muted"] });
            DockPanel.SetDock(heading, Dock.Top);
            panel.Children.Add(heading);
            var actions = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            DockPanel.SetDock(actions, Dock.Bottom);
            panel.Children.Add(actions);
            next.Content = "Подтвердить состав";
            next.Style = (Style)Resources["PrimaryButton"];
            next.Click += delegate { DialogResult = true; };
            DockPanel.SetDock(next, Dock.Right);
            actions.Children.Add(next);
            var cancel = new Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(6, 0, 8, 0) };
            DockPanel.SetDock(cancel, Dock.Right);
            actions.Children.Add(cancel);
            if (walls.Any(w => !string.IsNullOrEmpty(w.Block)))
            {
                var locate = new Button { Content = "Выделить проблемные", ToolTip = "Закрыть и выбрать в Revit основания с препятствиями" };
                locate.Click += delegate { Locate = true; DialogResult = false; };
                DockPanel.SetDock(locate, Dock.Right);
                actions.Children.Add(locate);
            }
            actions.Children.Add(status);
            var rows = new StackPanel();
            rows.Children.Add(Row(null));
            foreach (var wall in walls.OrderBy(w => w.Group == 0 ? int.MaxValue : w.Group).ThenBy(w => w.Id))
                rows.Children.Add(Row(wall));
            panel.Children.Add(new Border { Style = (Style)Resources["Card"], Padding = new Thickness(8),
                Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = rows } });
            UpdateState();
        }

        Grid Row(WallSelection wall)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            foreach (int width in new[] { 110, 66, 236, 0 })
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = width == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
            if (wall == null)
            {
                row.Background = (Brush)Resources["BlueWash"];
                Cell(row, 0, "ID стены");
                Cell(row, 1, "Группа");
                Cell(row, 2, "Д × Т × В · слой · проёмы");
                Cell(row, 3, "Отличия от первой стены / причина");
                return row;
            }
            wall.Included = true;
            var check = new CheckBox { Content = wall.Id.ToString(), IsChecked = true, Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(check, "Включить стену " + wall.Id);
            HelpMark.Describe(check, "Снимите отметку, чтобы исключить эту стену из общей записи.");
            check.Click += delegate { wall.Included = check.IsChecked == true; UpdateState(); };
            row.Children.Add(check);
            Cell(row, 1, wall.Group == 0 ? "—" : wall.Group.ToString());
            Cell(row, 2, wall.Dimensions);
            bool error = !string.IsNullOrEmpty(wall.Block);
            Cell(row, 3, error ? wall.Block : wall.Difference, error);
            return row;
        }

        void Cell(Grid row, int i, string text, bool error = false)
        {
            var cell = new TextBlock { Text = text, Margin = new Thickness(5, 7, 5, 7), TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Resources[error ? "Danger" : "Ink"], VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(cell, i);
            row.Children.Add(cell);
        }

        void UpdateState()
        {
            var selected = walls.Where(w => w.Included).ToArray();
            int blocked = selected.Count(w => !string.IsNullOrEmpty(w.Block));
            next.IsEnabled = selected.Length > 0 && blocked == 0;
            status.Text = blocked > 0 ? "Снимите отметки у проблемных стен (" + blocked + ")." :
                string.Format("Выбрано {0} из {1} · групп {2}", selected.Length, walls.Length, selected.Select(w => w.Group).Distinct().Count());
            status.Foreground = (Brush)Resources[blocked > 0 ? "Danger" : "Muted"];
        }
    }
}
