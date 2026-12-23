using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.GeometricFinishes;

namespace TrueBIM.App.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class CeilingFinishingCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) =>
        GeometricFinishCommand.Execute(data, FinishKind.Ceilings, ref message);
}
