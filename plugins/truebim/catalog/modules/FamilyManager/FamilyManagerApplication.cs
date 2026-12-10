using Autodesk.Revit.UI;
using TrueBIM.App.Modules.BimTools.FamilyManager.UI;

namespace TrueBIM.Catalog;

public sealed class FamilyManagerApplication : IExternalApplication
{
    public Result OnStartup(UIControlledApplication application)
    {
        FamilyManagerDockablePaneProvider.Register(application);
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
}
