using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.App.Modules.Iszh;

internal static class WorkProgress
{
    // Stay on the Revit thread. Yield to the modal window at safe boundaries.
    public static bool Run(IntPtr owner, string title, Action<Action<string>> work)
    {
        var window = new TrueBimWindow
        {
            Title = "TrueBIM · " + title, Width = 520, Height = 175, MinHeight = 160,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        new WindowInteropHelper(window).Owner = owner;
        var label = new TextBlock { Text = "Подготовка…", TextTrimming = TextTrimming.CharacterEllipsis };
        bool cancelled = false, running = true;
        var cancel = TrueBimUi.CreateSecondaryButton("Отмена", TrueBimIcon.Close, (_, _) => cancelled = true);
        window.Closing += (_, e) => { if (running) { e.Cancel = true; cancelled = true; } };
        window.Content = TrueBimUi.CreateWindowShell(label, null, new ProgressBar { Height = 5, IsIndeterminate = true },
            null, TrueBimUi.CreateFooter(null, cancel));
        Exception? error = null;
        window.ContentRendered += (_, _) =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                work(text =>
                {
                    if (clock.ElapsedMilliseconds < 100) return;
                    label.Text = text;
                    window.Dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
                    if (cancelled) throw new OperationCanceledException();
                    clock.Restart();
                });
            }
            catch (OperationCanceledException) { cancelled = true; }
            catch (Exception ex) { error = ex; }
            finally { running = false; window.Close(); }
        };
        window.ShowDialog();
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        return !cancelled;
    }
}
