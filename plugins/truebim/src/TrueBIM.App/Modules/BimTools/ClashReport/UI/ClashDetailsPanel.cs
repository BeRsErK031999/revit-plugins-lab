using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TrueBIM.App.Modules.BimTools.ClashReport.Models;

namespace TrueBIM.App.Modules.BimTools.ClashReport.UI;

internal sealed class ClashDetailsPanel : Grid
{
    private readonly TextBlock details = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Image preview = new() { Width = 160, Height = 108, Margin = new Thickness(12, 0, 0, 0) };
    private readonly TextBlock imageStatus = new() { Foreground = Brushes.DimGray, VerticalAlignment = VerticalAlignment.Center };

    public ClashDetailsPanel()
    {
        Margin = new Thickness(6, 8, 6, 0);
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Children.Add(details);
        SetColumn(preview, 1);
        Children.Add(preview);
        SetColumn(imageStatus, 1);
        Children.Add(imageStatus);
        Visibility = Visibility.Collapsed;
    }

    public void Show(ClashItem? item, string reportPath)
    {
        Visibility = item == null ? Visibility.Collapsed : Visibility.Visible;
        if (item == null) return;
        details.Text = string.Join(Environment.NewLine, new[]
        {
            $"Коллизия   {item.ClashId}   ·   {item.Source}",
            $"Первый элемент   {item.ElementId1Text}   {item.Element1Name}",
            $"Второй элемент   {item.ElementId2Text}   {item.Element2Name}",
            item.HasPoint ? $"Точка (футы)   {item.PointText}" : "",
            item.Message
        }.Where(s => s.Length > 0));
        details.ToolTip = item.CommentHistory.Length == 0 ? null : item.CommentHistory;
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

            using FileStream stream = File.OpenRead(path);
            BitmapImage bitmap = new();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 640;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            preview.Source = bitmap;
            preview.Visibility = Visibility.Visible;
            preview.ToolTip = new Image { Source = bitmap, MaxWidth = 580, MaxHeight = 440 };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or FormatException or NotSupportedException or System.Runtime.InteropServices.COMException)
        {
            imageStatus.Text = "Снимок недоступен";
        }
    }
}
