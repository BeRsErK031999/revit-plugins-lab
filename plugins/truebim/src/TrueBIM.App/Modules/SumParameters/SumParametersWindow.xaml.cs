using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.App.Modules.SumParameters;

public sealed partial class SumParametersWindow : TrueBimWindow
{
    private ParameterTotals? totals;
    private string summary = "";
    internal event Action? RefreshRequested;

    internal SumParametersWindow()
    {
        InitializeComponent();
        Digits.ItemsSource = Enumerable.Range(0, 6);
        Digits.SelectedIndex = 2;
        Factor.ItemsSource = new[] { "0,000001", "0,001", "0,01", "0,1", "1", "1,05", "1,1", "10", "100", "1000" };
        Factor.Text = "1";
        Digits.SelectionChanged += (_, _) => Render();
        Factor.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => Render()));
    }

    private void RequestSelection(object sender, RoutedEventArgs args)
    {
        ReadButton.IsEnabled = false;
        Status.Text = "Ожидание Revit…";
        RefreshRequested?.Invoke();
    }

    internal void Present(ParameterTotals data, string title)
    {
        ReadButton.IsEnabled = true;
        totals = data;
        summary = $"Элементов: {data.ElementCount}   ·   Категорий: {data.CategoryCount}";
        if (data.Skipped > 0) summary += $"   ·   Пропущено: {data.Skipped}";
        if (title.Length > 0) summary += "   ·   " + title;
        Render();
    }

    internal void ShowError(string error)
    {
        ReadButton.IsEnabled = true;
        totals = null;
        Results.ItemsSource = null;
        Hint.Text = error;
        Status.Text = "";
    }

    private void Render()
    {
        if (totals == null) return;
        bool valid = ParameterTotals.TryParseFactor(Factor.Text, out decimal factor);
        var rows = totals.Calculate(Digits.SelectedIndex, valid ? factor : null);
        var scroll = FindScrollViewer(Results);
        double offset = scroll?.VerticalOffset ?? 0;
        Results.ItemsSource = rows;
        scroll?.ScrollToVerticalOffset(offset);
        Hint.Text = totals.ElementCount == 0 ? "Выберите элементы в Revit и нажмите «Получить»."
            : rows.Count == 0 ? "У выбранных категорий нет общих заполненных числовых или текстовых параметров." : "";
        Status.Foreground = valid ? TrueBimBrushes.TextSecondary : TrueBimBrushes.Danger;
        Status.Text = valid ? summary : "Введите числовой коэффициент, например 1,05.";
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScrollViewer(child) is { } nested) return nested;
        }
        return null;
    }

    private void CopyValue(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: string value } || value.Length == 0) return;
        try
        {
            Clipboard.SetDataObject(value, true);
            Status.Text = "Скопировано   ·   " + summary;
        }
        catch (ExternalException)
        {
            Status.Text = "Буфер обмена занят. Повторите копирование.";
        }
    }
}
