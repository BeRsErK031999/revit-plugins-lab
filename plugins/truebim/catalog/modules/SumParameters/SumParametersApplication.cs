using Autodesk.Revit.UI;
using TrueBIM.App.Commands;

namespace TrueBIM.Catalog;

public sealed class SumParametersApplication : IExternalApplication
{
    public Result OnStartup(UIControlledApplication application) => Result.Succeeded;

    public Result OnShutdown(UIControlledApplication application)
    {
        SumParametersCommand.Shutdown();
        return Result.Succeeded;
    }
}
