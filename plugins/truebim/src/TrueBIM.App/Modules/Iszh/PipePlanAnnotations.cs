using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;

namespace TrueBIM.App.Modules.Iszh;

public sealed class PipePlanResult
{
    public int Created { get; internal set; }
    public int Existing { get; internal set; }
    public int Skipped { get; internal set; }
    public List<string> Issues { get; } = new();

    internal List<ElementId> MissingDimensions { get; } = new();

    internal void Skip(Element e, string reason)
    {
        if (e is Dimension dim && dim.Curve is Line) MissingDimensions.Add(dim.Id);
        Skipped++;
        Issues.Add($"ID {e.Id} · {reason}");
    }
}

public static class PipePlanAnnotations
{
    internal static bool IsPlan(ViewPlan v) =>
        (v.ViewType == ViewType.FloorPlan || v.ViewType == ViewType.EngineeringPlan) && !v.IsTemplate && v.GenLevel != null &&
        v.GetPrimaryViewId() == ElementId.InvalidElementId;

    /// <summary>Apply to a distinct plan within the caller's open transaction.</summary>
    public static PipePlanResult Apply(ViewPlan source, ViewPlan target) => Run(source, target, _ => { });

    internal static PipePlanResult Run(ViewPlan source, ViewPlan target, Action<string> progress)
    {
        if (!source.Document.Equals(target.Document))
            throw new ArgumentException("Образец и активный план должны принадлежать одному проекту.");
        if (source.Id == target.Id)
            throw new ArgumentException("Укажите в качестве образца другой вид.");
        if (!IsPlan(source))
            throw new ArgumentException($"Образец {source.Id} не является самостоятельным планом этажа. Вид {source.ViewType}, основной вид {source.GetPrimaryViewId()}.");
        if (!IsPlan(target))
            throw new ArgumentException($"Цель {target.Id} не является самостоятельным планом этажа. Вид {target.ViewType}, основной вид {target.GetPrimaryViewId()}.");
        if (source.ViewType != target.ViewType)
            throw new ArgumentException("Образец и цель должны быть планами одного вида.");
        if (source.Scale != target.Scale || !source.RightDirection.IsAlmostEqualTo(target.RightDirection) ||
            !source.UpDirection.IsAlmostEqualTo(target.UpDirection))
            throw new ArgumentException("Проверьте масштаб и поворот планов. Они должны совпадать.");
        if (!target.Document.IsModifiable)
            throw new InvalidOperationException("Документ не открыт для записи.");
        progress("Проверка видимости труб и оформления");
        return new PipePlanTransfer(source, target, progress).Execute();
    }
}

internal sealed partial class PipePlanTransfer
{
    private readonly ViewPlan source, target;
    private readonly Document doc;
    private readonly Action<string> progress;
    private readonly PipePlanResult result = new();
    private readonly Dictionary<ElementId, Pipe> pipes;
    private readonly bool sameLevel;

    internal PipePlanTransfer(ViewPlan source, ViewPlan target, Action<string> progress)
    {
        this.source = source;
        this.target = target;
        this.progress = progress;
        doc = target.Document;
        sameLevel = source.GenLevel.Id == target.GenLevel.Id;
        pipes = new FilteredElementCollector(doc, target.Id).OfClass(typeof(Pipe)).Cast<Pipe>().ToDictionary(p => p.Id);
    }

    private Pipe? Match(Pipe host)
    {
        if (pipes.TryGetValue(host.Id, out var exact)) return exact;
        if (sameLevel || host.Location is not LocationCurve { Curve: Line baseline }) return null;
        static PipePlanGeometry Shape(Line line, ViewPlan view)
        {
            (double, double, double) Point(XYZ pt) => (pt.X, pt.Y, pt.Z - view.GenLevel.ProjectElevation);
            return new PipePlanGeometry(Point(line.GetEndPoint(0)), Point(line.GetEndPoint(1)));
        }
        var shape = Shape(baseline, source);
        var matches = pipes.Values.Where(p =>
            p.GetTypeId() == host.GetTypeId() &&
            p.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)?.AsElementId() ==
            host.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)?.AsElementId() &&
            Math.Abs(p.Diameter - host.Diameter) < 1e-6 &&
            p.Location is LocationCurve { Curve: Line line } && shape.Matches(Shape(line, target))).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }
}
