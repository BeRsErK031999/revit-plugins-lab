#if REVIT2022_OR_GREATER
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.Iszh;
using TrueBIM.App.Modules.LinkedOpenings;
using TrueBIM.App.Services.Logging;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.App.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class LinkedOpeningsCommand : IExternalCommand
{
    private const string Title = "Отверстия по связи ИОС";

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        UIApplication app = commandData.Application;
        var doc = app.ActiveUIDocument?.Document;
        if (doc == null || doc.IsFamilyDocument || doc.IsReadOnly)
        {
            TaskDialog.Show(Title, "Откройте редактируемый проект со связью ИОС.");
            return Result.Cancelled;
        }
        try
        {
            var window = new OpeningWindow(doc);
            new WindowInteropHelper(window).Owner = app.MainWindowHandle;
            if (window.ShowDialog() != true || window.Request is not { } options) return Result.Cancelled;
            OpeningReport? report = null;
            if (!WorkProgress.Run(app.MainWindowHandle, Title,
                    progress => report = OpeningPlacement.Run(doc, options, progress)) || report == null)
                return Result.Cancelled;
            ShowReport(app.MainWindowHandle, report);
            return report.Created.Count == 0 ? Result.Cancelled : Result.Succeeded;
        }
        catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.OperationCanceledException or OperationCanceledException)
        {
            return Result.Cancelled;
        }
        catch (Exception ex)
        {
            new FileTrueBimLogger(new TrueBimLogPaths()).Error("Linked openings failed.", ex);
            message = ex.Message;
            return Result.Failed;
        }
    }

    private static void ShowReport(IntPtr owner, OpeningReport report)
    {
        var window = new TrueBimWindow
        {
            Title = Title, Width = 650, Height = 410, MinHeight = 300, MinWidth = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        new WindowInteropHelper(window).Owner = owner;
        var text = new System.Windows.Controls.TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = TrueBimTheme.ControlPadding, BorderBrush = TrueBimBrushes.Border,
            Text = (report.Created.Count == 0 ? "Нет новых отверстий. Проверьте область и выбранные категории."
                : "ID отверстий: " + string.Join(", ", report.Created)) +
                (report.Notes.Count == 0 ? "" : "\n\nПропуски и замечания\n" + string.Join("\n", report.Notes))
        };
        var close = TrueBimUi.CreatePrimaryButton("Закрыть", TrueBimIcon.Check, (_, _) => window.Close());
        window.Content = TrueBimUi.CreateWindowShell(TrueBimUi.CreateHeader("Результат", report.Summary,
            report.Notes.Count == 0 ? TrueBimIcon.Info : TrueBimIcon.Warning), null, text, null,
            TrueBimUi.CreateFooter(null, close));
        window.ShowDialog();
    }
}
#endif
