using System;
using System.IO;
using Autodesk.Revit.UI;

public class AcademyRoadmapAcceptance : IExternalApplication
{
    private readonly AcademyEngineeringUI engineering = new AcademyEngineeringUI();
    private readonly StructureQA structure = new StructureQA();
    private bool engineeringAttached;
    private bool structureAttached;

    public Result OnStartup(UIControlledApplication host)
    {
        if (!RoadmapQaRun.IsTargetProcess())
            return Result.Succeeded;
        try
        {
            Directory.CreateDirectory(RoadmapQaRun.Engineering);
            Directory.CreateDirectory(RoadmapQaRun.Structure);
            structureAttached = structure.OnStartup(host) == Result.Succeeded;
            engineeringAttached = engineering.OnStartup(host) == Result.Succeeded;
            if (!structureAttached || !engineeringAttached)
                throw new InvalidOperationException("QA handlers did not attach.");
            Documentation.Attach(host);
            File.WriteAllText(Path.Combine(RoadmapQaRun.Controller, "started.txt"),
                DateTime.Now.ToString("s") + " PID " + System.Diagnostics.Process.GetCurrentProcess().Id);
            return Result.Succeeded;
        }
        catch
        {
            OnShutdown(host);
            throw;
        }
    }

    public Result OnShutdown(UIControlledApplication host)
    {
        Documentation.Detach(host);
        if (engineeringAttached)
            engineering.OnShutdown(host);
        if (structureAttached)
            structure.OnShutdown(host);
        engineeringAttached = false;
        structureAttached = false;
        return Result.Succeeded;
    }
}
