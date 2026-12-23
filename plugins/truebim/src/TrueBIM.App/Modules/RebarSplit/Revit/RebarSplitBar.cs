using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.RebarSplit.Revit;

internal sealed record RebarSplitBar(int Position, ElementId Id, IList<Curve> ExpectedCurves);
