using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Runtime.InteropServices;
using System.Windows.Media;
using TrueBIM.App.UI.DesignSystem;
using System.Windows.Media.Imaging;
using TrueBIM.App.Modules.BimTools.ClashReport.Models;

namespace TrueBIM.App.Modules.BimTools.ClashReport.UI;

internal sealed class ClashDetailsPanel : Grid
{
    private readonly TextBlock summary = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock feedback = new() { Foreground = TrueBimBrushes.TextSecondary, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Image preview = new() { Width = 160, Height = 108, Margin = new Thickness(12, 0, 0, 0), Cursor = Cursors.Hand };
    private readonly TextBlock imageStatus = new() { Foreground = Brushes.DimGray, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    private readonly Popup imagePopup = new() { Placement = PlacementMode.Center, StaysOpen = false };
    private string? imagePath;

    public ClashDetailsPanel()
    {
        Margin = new Thickness(6, 8, 6, 0);
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int i = 0; i < 4; i++) RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        SetColumnSpan(summary, 3);
        Children.Add(summary);
        AddCard("Первый элемент", nameof(ClashItem.ElementId1Text), nameof(ClashItem.Element1Info), 0);
        AddCard("Второй элемент", nameof(ClashItem.ElementId2Text), nameof(ClashItem.Element2Info), 1);
        SetColumn(preview, 2);
        SetRow(preview, 1);
        Children.Add(preview);
        preview.MouseLeftButtonDown += OpenImage;
        Children.Add(imagePopup);
        Unloaded += (_, _) => imagePopup.IsOpen = false;
        SetColumn(imageStatus, 2);
        SetRow(imageStatus, 1);
        Children.Add(imageStatus);

        DockPanel commentPanel = new() { Margin = new Thickness(0, 4, 0, 2) };
        commentPanel.Children.Add(new TextBlock { Text = "Комментарий", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        TextBox comment = new() { MaxHeight = 52, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        comment.SetBinding(TextBox.TextProperty, new Binding(nameof(ClashItem.Comment)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        comment.SetBinding(ToolTipProperty, new Binding(nameof(ClashItem.CommentHistory)));
        commentPanel.Children.Add(comment);
        SetRow(commentPanel, 2);
        SetColumnSpan(commentPanel, 3);
        Children.Add(commentPanel);
        SetRow(feedback, 3);
        SetColumnSpan(feedback, 3);
        feedback.SetBinding(TextBlock.TextProperty, new Binding(nameof(ClashItem.Message)));
        Children.Add(feedback);
        Visibility = Visibility.Collapsed;
    }

    private void AddCard(string title, string idPath, string infoPath, int column)
    {
        Grid fields = new();
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        fields.ColumnDefinitions.Add(new ColumnDefinition());
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        string[] labels = { "ID", "Имя", "Тип", "Документ" };
        string[] paths = { idPath, infoPath + ".Name", infoPath + ".Type", infoPath + ".Document" };
        for (int i = 0; i < labels.Length; i++)
        {
            fields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TextBlock label = new() { Text = labels[i], Foreground = TrueBimBrushes.TextSecondary, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            SetRow(label, i);
            fields.Children.Add(label);
            if (i == 0) continue;
            TextBlock value = new() { TextTrimming = TextTrimming.CharacterEllipsis };
            value.SetBinding(TextBlock.TextProperty, new Binding(paths[i]));
            value.SetBinding(ToolTipProperty, new Binding(paths[i]));
            SetRow(value, i);
            SetColumn(value, 1);
            SetColumnSpan(value, 2);
            fields.Children.Add(value);
        }

        TextBox id = new() { IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center };
        id.SetBinding(TextBox.TextProperty, new Binding(idPath) { Mode = BindingMode.OneWay });
        SetColumn(id, 1);
        fields.Children.Add(id);
        Button copy = new() { Content = "Копировать", Padding = new Thickness(6, 1, 6, 1), ToolTip = "Скопировать ID элемента" };
        id.TextChanged += (_, _) => copy.IsEnabled = id.Text.Length > 0;
        copy.IsEnabled = false;
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(id.Text); }
            catch (ExternalException) { feedback.SetCurrentValue(TextBlock.TextProperty, "Буфер обмена занят. Повторите копирование."); }
        };
        SetColumn(copy, 2);
        fields.Children.Add(copy);
        GroupBox card = new() { Header = title, Content = fields, Padding = new Thickness(6, 2, 6, 4), Margin = new Thickness(0, 2, 4, 0) };
        SetColumn(card, column);
        SetRow(card, 1);
        Children.Add(card);
    }

    public void Show(ClashItem? item, string reportPath)
    {
        imagePopup.IsOpen = false;
        imagePath = null;
        DataContext = item;
        Visibility = item == null ? Visibility.Collapsed : Visibility.Visible;
        if (item == null) return;
        feedback.GetBindingExpression(TextBlock.TextProperty)?.UpdateTarget();
        summary.Text = string.Join("   ·   ", new[] { item.Name, item.LocationText, item.ClashId, item.HasPoint ? "Точка (футы) " + item.PointText : "" }.Where(s => s.Length > 0));
        summary.ToolTip = summary.Text;
        preview.Source = null;
        preview.ToolTip = null;
        imageStatus.Text = "";
        preview.Visibility = Visibility.Collapsed;
        if (string.IsNullOrWhiteSpace(item.ImageReference)) return;
        try
        {
            string folder = Path.GetFullPath(Path.GetDirectoryName(reportPath)!).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string relative = Uri.UnescapeDataString(item.ImageReference).Replace('/', Path.DirectorySeparatorChar);
            string path = Path.GetFullPath(Path.Combine(folder, relative));
            if (Path.IsPathRooted(relative) || !path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            {
                imageStatus.Text = "Снимок недоступен";
                return;
            }

            BitmapImage bitmap = ReadImage(path, 640);
            imagePath = path;
            preview.Source = bitmap;
            preview.Visibility = Visibility.Visible;
            preview.ToolTip = new Image { Source = bitmap, MaxWidth = 580, MaxHeight = 440 };
        }
        catch (Exception e) when (IsImageError(e))
        {
            imageStatus.Text = "Снимок недоступен";
        }
    }

    private void OpenImage(object sender, MouseButtonEventArgs e)
    {
        if (imagePopup.IsOpen || imagePath == null || preview.Source is not BitmapSource thumbnail || Window.GetWindow(this) is not Window owner)
            return;

        e.Handled = true;
        Image enlarged = new() { Source = thumbnail, MaxWidth = owner.ActualWidth * 0.9, MaxHeight = owner.ActualHeight * 0.9 };
        double width = Math.Min(enlarged.MaxWidth, enlarged.MaxHeight * thumbnail.Width / thumbnail.Height);
        enlarged.Width = width;
        int pixelWidth = (int)Math.Ceiling(width * VisualTreeHelper.GetDpi(owner).DpiScaleX);
        if (pixelWidth > thumbnail.PixelWidth)
        {
            try { enlarged.Source = ReadImage(imagePath, pixelWidth); }
            catch (Exception error) when (IsImageError(error)) { /* The cached preview is still available. */ }
        }

        ToolTipService.SetIsEnabled(preview, false);
        imagePopup.PlacementTarget = (UIElement)owner.Content;
        imagePopup.Child = enlarged;
        owner.PreviewKeyDown += DismissOnEscape;
        imagePopup.Closed += OnImageClosed;
        imagePopup.IsOpen = true;

        void DismissOnEscape(object _, KeyEventArgs key)
        {
            if (key.Key != Key.Escape) return;
            key.Handled = true;
            imagePopup.IsOpen = false;
        }

        void OnImageClosed(object? _, EventArgs args)
        {
            owner.PreviewKeyDown -= DismissOnEscape;
            imagePopup.Closed -= OnImageClosed;
            imagePopup.Child = null;
            ToolTipService.SetIsEnabled(preview, true);
        }
    }

    private static BitmapImage ReadImage(string path, int pixelWidth)
    {
        using FileStream stream = File.OpenRead(path);
        BitmapImage bitmap = new();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = pixelWidth;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private static bool IsImageError(Exception e) =>
        e is IOException or UnauthorizedAccessException or ArgumentException or FormatException or NotSupportedException or InvalidOperationException or COMException;
}
