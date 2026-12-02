using System.Windows;
using System.Windows.Controls;

namespace TrueBIM.App.Modules.EngineeringParameters;

internal sealed class EngineeringWarningsWindow : Window
{
    internal EngineeringWarningsWindow(Dictionary<string, List<long>> warnings)
    {
        Title = "Заполнение параметров • Предупреждения";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = 720;
        Height = 370;
        MinWidth = 400;
        MinHeight = 230;
        var panel = new DockPanel { Margin = new Thickness(12) };
        var reasons = new ComboBox { Margin = new Thickness(0, 0, 0, 8) };
        var ids = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(6), ToolTip = "ID элементов можно выделить и скопировать."
        };
        var label = new TextBlock { Text = "ID элементов", Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(reasons, Dock.Top);
        DockPanel.SetDock(label, Dock.Top);
        panel.Children.Add(reasons);
        panel.Children.Add(label);
        panel.Children.Add(ids);
        var groups = warnings.OrderByDescending(g => g.Value.Count).ThenBy(g => g.Key).ToList();
        reasons.ItemsSource = groups.Select(g => g.Key + " (" + g.Value.Count + ")").ToList();
        reasons.SelectionChanged += (_, _) =>
        {
            if (reasons.SelectedIndex >= 0)
            {
                ids.Text = string.Join(", ", groups[reasons.SelectedIndex].Value);
                ids.ScrollToHome();
            }
        };
        reasons.SelectedIndex = 0;
        Content = panel;
    }
}
