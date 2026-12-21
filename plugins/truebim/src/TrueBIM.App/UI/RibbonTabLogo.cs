using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.App.UI;

// Revit exposes only a string title. Decorate the existing WPF header after layout
// so the tab name, activation, keyboard access and theme remain Revit's own.
internal sealed class RibbonTabLogo(string tabName)
{
    private DispatcherOperation? pending;
    private Image? logo;

    public void EnsureVisible()
    {
        if (logo?.IsLoaded == true || pending?.Status == DispatcherOperationStatus.Pending)
        {
            return;
        }

        pending = Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(Attach));
    }

    public void Detach()
    {
        pending?.Abort();
        pending = null;
        if (logo != null)
        {
            logo.Unloaded -= OnUnloaded;
            (logo.Parent as Panel)?.Children.Remove(logo);
            logo = null;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs args) => EnsureVisible();

    private void Attach()
    {
        pending = null;
        try
        {
            // AdWindows is supplied by the host. A different template must leave a usable text tab.
            Type? manager = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(assembly => assembly.GetName().Name == "AdWindows")
                ?.GetType("Autodesk.Windows.ComponentManager");
            if (manager?.GetProperty("Ribbon")?.GetValue(null) is not Control ribbon ||
                ribbon.Template?.FindName("mMainTabs", ribbon) is not ItemsControl tabs)
            {
                return;
            }

            for (int i = 0; i < tabs.Items.Count; i++)
            {
                if (tabs.ItemContainerGenerator.ContainerFromIndex(i) is not ContentPresenter item ||
                    item.ContentTemplate?.FindName("mStackPanel", item) is not StackPanel header ||
                    header.Orientation != Orientation.Horizontal ||
                    !header.Children.OfType<TextBlock>().Any(label => label.Text == tabName))
                {
                    continue;
                }

                if (logo?.Parent != header)
                {
                    Detach();
                    logo = CreateLogo();
                    header.Children.Insert(0, logo);
                    logo.Unloaded += OnUnloaded;
                }
                return;
            }
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.TraceWarning("TrueBIM tab logo: {0}", exception.Message);
        }
    }

    private static Image CreateLogo()
    {
        // Original transparent favicon from tts/frontend/public/truebim-shift.png.
        using var stream = typeof(RibbonTabLogo).Assembly.GetManifestResourceStream("TrueBIM.TabLogo.png");
        var bitmap = BitmapFrame.Create(stream!, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        bitmap.Freeze();
        var image = new Image
        {
            Source = bitmap,
            Width = TrueBimTheme.IconSizeRibbonSmall,
            Height = TrueBimTheme.IconSizeRibbonSmall,
            Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return image;
    }
}
