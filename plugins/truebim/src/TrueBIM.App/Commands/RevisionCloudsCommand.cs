using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.RevisionClouds;

namespace TrueBIM.App.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class RevisionCloudsCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        => new RevisionCloudsService().Execute(data, ref message, elements);
}
