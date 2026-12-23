using Autodesk.Revit.UI;
using TrueBIM.App.Services.Runtime;

namespace TrueBIM.Catalog;

public sealed class ScheduleImportApplication : IExternalApplication
{
    public Result OnStartup(UIControlledApplication application)
    {
        NetFrameworkAssemblyResolver.Register();
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        NetFrameworkAssemblyResolver.Unregister();
        return Result.Succeeded;
    }
}
