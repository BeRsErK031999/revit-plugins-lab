using Autodesk.Revit.UI;
using TrueBIM.App.Modules.Lagarma;

namespace TrueBIM.LocalTests;

public sealed class LocalApplication : IExternalApplication
{
    public Result OnStartup(UIControlledApplication application)
    {
        try { application.CreateRibbonTab("TrueBIM"); }
        catch (System.Exception) when (application.GetRibbonPanels("TrueBIM") != null) { }
        LagarmaRibbon.Register(application, "TrueBIM");
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        LagarmaRibbon.Unregister(application);
        return Result.Succeeded;
    }
}
