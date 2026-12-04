using System.Globalization;
using System.Windows;
using TrueBIM.App.Modules.SystemDesignation;

namespace TrueBIM.App.Modules.EngineeringParameters;

internal partial class EngineeringFillWindow : Window
{
    internal FillOptions Options { get; private set; } = null!;
    internal DesignationScope Scope => (DesignationScope)ScopeBox.SelectedIndex;

    internal EngineeringFillWindow(List<SizeTarget> targets, string remembered, int selectionCount)
    {
        InitializeComponent();
        SelectionItem.Content = $"Выделение ({selectionCount}) и изоляция";
        SelectionItem.IsEnabled = selectionCount > 0;
        TargetBox.ItemsSource = targets;
        TargetBox.SelectedItem = targets.FirstOrDefault(t => t.Key == remembered)
            ?? targets.FirstOrDefault(t => t.Label == "• Размер") ?? targets.FirstOrDefault(t => t.Label == "Размер");
        if (targets.Count == 0)
        {
            SizeBox.IsChecked = false;
            SizeBox.IsEnabled = false;
            ErrorText.Text = "Для записи размера добавьте текстовый параметр экземпляра к нужным категориям.";
        }
    }

    private void ShowHelp(object sender, RoutedEventArgs args)
    {
        new EngineeringHelpWindow { Owner = this }.ShowDialog();
    }

    private void Run(object sender, RoutedEventArgs args)
    {
        bool size = SizeBox.IsChecked == true, dimensions = DimensionBox.IsChecked == true;
        bool mass = MassBox.IsChecked == true, area = AreaBox.IsChecked == true;
        double reserve = 1.1;
        if (!(size || dimensions || mass || area))
            ErrorText.Text = "Выберите хотя бы одну группу параметров.";
        else if (size && TargetBox.SelectedItem == null)
            ErrorText.Text = "Выберите параметр для записи размера.";
        else if (dimensions && (!double.TryParse(ReserveBox.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                     CultureInfo.InvariantCulture, out reserve) || !(reserve > 0) || double.IsInfinity(reserve)))
            ErrorText.Text = "Введите положительный коэффициент запаса длины труб.";
        else
        {
            Options = new(size ? (SizeTarget)TargetBox.SelectedItem : null, dimensions, mass, area, reserve);
            DialogResult = true;
        }
    }
}
