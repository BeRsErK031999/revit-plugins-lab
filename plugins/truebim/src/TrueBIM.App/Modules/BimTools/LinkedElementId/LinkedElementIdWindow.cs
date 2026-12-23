using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.App.Modules.BimTools.LinkedElementId;

public sealed class LinkedElementIdWindow : TrueBimWindow
{
    public const string Caption = "ID элемента из связи";

    public LinkedElementIdWindow(long elementId, Action<string> copyText)
    {
        Title = Caption;
        Icon = IconFactory.CreateImage(TrueBimIcon.SelectionBox, 32);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        MinWidth = 320;
        MinHeight = 0;
        Background = TrueBimBrushes.Surface;

        string id = elementId.ToString(CultureInfo.InvariantCulture);
        var value = new TextBlock
        {
            Text = id, FontSize = 26, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 16)
        };
        var error = new TextBlock
        {
            Text = "Буфер обмена занят. Повторите копирование.",
            Foreground = TrueBimBrushes.Danger, Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0)
        };
        Button copy = TrueBimUi.CreatePrimaryButton("Копировать", TrueBimIcon.Copy, minWidth: 140);
        copy.IsDefault = true;
        copy.Click += (_, _) =>
        {
            try
            {
                copyText(id);
                error.Visibility = Visibility.Collapsed;
                copy.Content = IconFactory.CreateButtonContent(TrueBimIcon.Check, "Скопировано", Colors.White);
            }
            catch (ExternalException)
            {
                copy.Content = IconFactory.CreateButtonContent(TrueBimIcon.Copy, "Копировать", Colors.White);
                error.Visibility = Visibility.Visible;
            }
        };
        Button close = TrueBimUi.CreateSecondaryButton("Закрыть", TrueBimIcon.Close);
        close.IsCancel = true;
        close.Margin = new Thickness(8, 0, 0, 0);
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { copy, close }
        };
        Content = new StackPanel { Margin = new Thickness(20), Children = { value, actions, error } };
    }
}
