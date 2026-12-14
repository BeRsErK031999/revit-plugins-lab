using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal static class PlanProgress
{
    // Keep Revit modal throughout. The dispatcher only updates the progress dialog between operations.
    public static bool Run(IntPtr owner, PlanContext plan, Action action)
    {
        var window = new Window
        {
            Title = "TrueBIM · Оформление планов", Width = 480, Height = 190,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        TrueBimWindowChrome.Apply(window);
        window.MinHeight = 170;
        new WindowInteropHelper(window).Owner = owner;
        var current = new TextBlock { Text = "Поиск привязок на плане…", TextTrimming = TextTrimming.CharacterEllipsis };
        var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        bool cancelled = false, running = true;
        var cancel = TrueBimUi.CreateSecondaryButton("Отмена", TrueBimIcon.Close, (_, _) => cancelled = true);
        window.Closing += (_, e) =>
        {
            if (running) { e.Cancel = true; cancelled = true; }
        };
        window.Content = TrueBimUi.CreateWindowShell(current, null,
            new ProgressBar { Height = 5, IsIndeterminate = true },
            null, TrueBimUi.CreateFooter(count, cancel));
        Exception? error = null;
        window.ContentRendered += (_, _) =>
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            plan.Progress = text =>
            {
                if (timer.ElapsedMilliseconds < 120) return;
                current.Text = text;
                count.Text = $"Марок: {plan.Tags}    Отметок: {plan.Spots}    Цепочек: {plan.Chains}";
                window.Dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
                if (cancelled) throw new OperationCanceledException();
                timer.Restart();
            };
            try { action(); }
            catch (OperationCanceledException) { cancelled = true; }
            catch (Exception ex) { error = ex; }
            finally
            {
                plan.Progress = null;
                running = false;
                window.Close();
            }
        };
        window.ShowDialog();
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        return !cancelled;
    }
}
