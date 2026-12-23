#if REVIT2024_OR_GREATER && NET48
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.SumParameters;
using TrueBIM.App.Services.Logging;

namespace TrueBIM.App.Commands;

[Transaction(TransactionMode.ReadOnly)]
public sealed class SumParametersCommand : IExternalCommand
{
    private static Session? current;

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        UIApplication app = commandData.Application;
        try
        {
            if (current == null)
            {
                current = new Session(app.MainWindowHandle);
                current.Window.Show();
            }
            else
            {
                if (current.Window.WindowState == System.Windows.WindowState.Minimized)
                    current.Window.WindowState = System.Windows.WindowState.Normal;
                current.Window.Activate();
            }
            current.Execute(app);
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            current?.Window.Close();
            message = ex.Message;
            return Result.Failed;
        }
    }

    internal static void Shutdown() => current?.Window.Close();

    private sealed class Session : IExternalEventHandler
    {
        internal readonly SumParametersWindow Window = new();
        private readonly ExternalEvent request;

        internal Session(IntPtr owner)
        {
            new WindowInteropHelper(Window).Owner = owner;
            request = ExternalEvent.Create(this);
            Window.RefreshRequested += Request;
            Window.Closed += (_, _) =>
            {
                current = null;
                request.Dispose();
            };
        }

        public string GetName() => "TrueBIM • Сумма параметров";

        private void Request()
        {
            try
            {
                if (request.Raise() is not (ExternalEventRequest.Accepted or ExternalEventRequest.Pending))
                    Window.ShowError("Revit занят. Завершите текущую команду и нажмите «Получить».");
            }
            catch (Exception ex) { Report(ex); }
        }

        public void Execute(UIApplication app)
        {
            if (current != this) return;
            try
            {
                if (app.ActiveUIDocument is not { } ui)
                    Window.ShowError("Откройте документ и нажмите «Получить».");
                else
                    Window.Present(new SelectionReader().Read(ui), ui.Document.Title);
            }
            catch (Exception ex) { Report(ex); }
        }

        private void Report(Exception ex)
        {
            Window.ShowError("Не удалось прочитать выделение. " + ex.Message);
            new FileTrueBimLogger(new TrueBimLogPaths()).Error("Sum parameters failed.", ex);
        }
    }
}
#endif
