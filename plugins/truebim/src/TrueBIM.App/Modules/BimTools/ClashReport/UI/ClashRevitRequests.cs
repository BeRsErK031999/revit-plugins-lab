using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using TrueBIM.App.Services.Logging;
using TrueBIM.App.UI;

namespace TrueBIM.App.Modules.BimTools.ClashReport.UI;

/// <summary>Wake the Revit message loop without submitting a second external event.</summary>
internal sealed class ClashRevitRequests
{
    private const uint WmNull = 0;
    private readonly Window report;
    private readonly IntPtr host;
    private readonly RevitActionDispatcher actions;
    private readonly DispatcherTimer wakeTimer = new(DispatcherPriority.Normal);
    private bool waiting;
    private IntPtr restoreDialog;

    public ClashRevitRequests(Window report, IntPtr host, ITrueBimLogger logger)
    {
        this.report = report;
        this.host = host;
        actions = new RevitActionDispatcher("отчёт коллизий", logger);
        wakeTimer.Tick += WakeIfPending;
        report.Closed += (_, _) =>
        {
            restoreDialog = IntPtr.Zero;
            StopWaiting();
        };
        report.Activated += (_, _) =>
        {
            if (waiting && restoreDialog == IntPtr.Zero) wakeTimer.Start();
        };
    }

    public bool Raise(Action action)
    {
        // The dispatcher drains its entire queue in one Execute call on the UI thread.
        if (!actions.Raise(() =>
        {
            StopWaiting();
            action();
        })) return false;

        if (host != IntPtr.Zero && !waiting && report.IsVisible)
        {
            waiting = true;
            PostMessage(host, WmNull, IntPtr.Zero, IntPtr.Zero);
            wakeTimer.Interval = TimeSpan.FromMilliseconds(250);
            wakeTimer.Start();
        }
        return true;
    }

    private void StopWaiting()
    {
        waiting = false;
        wakeTimer.Stop();
        IntPtr dialog = restoreDialog;
        restoreDialog = IntPtr.Zero;
        if (dialog != IntPtr.Zero && report.IsVisible && GetForegroundWindow() == host && IsWindowEnabled(dialog))
            SetActiveWindow(dialog);
    }

    private void WakeIfPending(object? sender, EventArgs args)
    {
        wakeTimer.Stop();
        if (restoreDialog != IntPtr.Zero)
        {
            StopWaiting();
            return;
        }
        if (!waiting || !report.IsVisible || !report.IsActive || !IsWindowEnabled(host)) return;
        IntPtr dialog = new WindowInteropHelper(report).Handle;
        if (dialog == IntPtr.Zero || GetForegroundWindow() != dialog) return;

        // Some Revit sessions defer ExternalEvent until the owner is activated.
        // Stay on the same UI thread and never bring another application to the front.
        // Keep the host active until Execute starts; reverting in the same tick
        // can leave the event pending. Bound the handoff if Revit remains busy.
        restoreDialog = dialog;
        SetActiveWindow(host);
        if (!waiting) return;
        wakeTimer.Interval = TimeSpan.FromSeconds(2);
        wakeTimer.Start();
    }

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr SetActiveWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr window);
}
