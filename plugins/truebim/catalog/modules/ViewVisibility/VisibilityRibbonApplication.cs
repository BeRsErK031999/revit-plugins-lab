using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using TrueBIM.App;
using TrueBIM.App.Modules.ViewVisibility.UI;
using TrueBIM.App.Services.Logging;
using TrueBIM.App.UI;

namespace TrueBIM.Catalog;

public sealed class VisibilityRibbonApplication : IExternalApplication
{
    public Result OnStartup(UIControlledApplication application)
    {
        PulldownButton menu = PulldownMenu.Create(application, "ViewVisibility", "Видимость",
            TrueBimIcon.Visibility, ViewVisibilityRibbonItems.All, ViewVisibilityRibbonState.RegisterItem);
        ViewVisibilityRibbonState.RegisterPulldown(menu);
        application.ViewActivated += UpdateVisibility;
        return Result.Succeeded;
    }

    private static void UpdateVisibility(object? sender, ViewActivatedEventArgs args)
    {
        try
        {
            ViewVisibilityRibbonState.Update(args.CurrentActiveView?.Document, args.CurrentActiveView);
        }
        catch (Exception exception)
        {
            new FileTrueBimLogger(new TrueBimLogPaths()).Error("Failed to refresh standalone visibility menu.", exception);
        }
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        application.ViewActivated -= UpdateVisibility;
        return Result.Succeeded;
    }
}
