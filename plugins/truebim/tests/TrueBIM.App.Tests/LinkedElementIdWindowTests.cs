using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TrueBIM.App.Modules.BimTools.LinkedElementId;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class LinkedElementIdWindowTests
{
    [Fact]
    public void CommandIsInToolsModelMenu()
    {
        var menu = Assert.Single(TrueBimRibbon.Buttons, b => b.Name == "TrueBIM_ModelMenu");
        Assert.Equal(TrueBimRibbon.ToolsPanelName, menu.PanelName);
        Assert.Contains(menu.Items, item => item.Name == "TrueBIM_LinkedElementId");
    }

    [Theory]
    [InlineData(1847293L, "1847293")]
    [InlineData(long.MaxValue, "9223372036854775807")]
    public async Task CopiesOnlyDisplayedDigitsOnClickAndCanRetry(long id, string expected)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            LinkedElementIdWindow? window = null;
            try
            {
                var attempts = new List<string>();
                window = new LinkedElementIdWindow(id, text =>
                {
                    attempts.Add(text);
                    if (attempts.Count == 1) throw new ExternalException("Clipboard busy");
                });
                var body = Assert.IsType<StackPanel>(window.Content);
                var value = Assert.Single(body.Children.OfType<TextBlock>(), t => t.Visibility == Visibility.Visible);
                Assert.Equal(expected, value.Text);
                var actions = Assert.Single(body.Children.OfType<StackPanel>());
                var copy = Assert.Single(actions.Children.OfType<Button>(), b => b.IsDefault);
                Assert.Single(actions.Children.OfType<Button>(), b => b.IsCancel);
                Assert.Empty(attempts);

                copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(expected, Assert.Single(attempts));
                Assert.Contains(body.Children.OfType<TextBlock>(),
                    t => t.Visibility == Visibility.Visible && t.Text.Contains("Буфер обмена занят"));

                copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(new[] { expected, expected }, attempts);
                Assert.Same(value, Assert.Single(body.Children.OfType<TextBlock>(), t => t.Visibility == Visibility.Visible));
                result.SetResult(true);
            }
            catch (Exception exception) { result.SetException(exception); }
            finally { window?.Close(); Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }
}
