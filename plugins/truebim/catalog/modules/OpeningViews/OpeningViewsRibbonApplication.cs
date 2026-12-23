using Autodesk.Revit.UI;
using TrueBIM.App;
using TrueBIM.App.UI;

namespace TrueBIM.Catalog;

public sealed class OpeningViewsRibbonApplication : IExternalApplication
{
    public Result OnStartup(UIControlledApplication application)
    {
        PulldownMenu.Create(application, "OpeningViews", "Фасады проёмов", TrueBimIcon.OpeningViews, OpeningViewsRibbonItems.All);
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
}
