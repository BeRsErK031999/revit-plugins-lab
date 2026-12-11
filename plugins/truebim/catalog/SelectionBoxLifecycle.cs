using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using TrueBIM.App.Modules.SelectionBox;

namespace TrueBIM.Catalog;

public sealed class SelectionBoxLifecycle : IExternalApplication
{
    public Result OnStartup(UIControlledApplication application)
    {
        application.ViewActivated += RecordView;
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        application.ViewActivated -= RecordView;
        SelectionBoxRequest.CancelPending();
        return Result.Succeeded;
    }

    private static void RecordView(object sender, ViewActivatedEventArgs args) =>
        SelectionBoxViews.Record(args.CurrentActiveView);
}
