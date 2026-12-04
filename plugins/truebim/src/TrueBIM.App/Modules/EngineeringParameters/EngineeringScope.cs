using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using TrueBIM.App.Modules.SystemDesignation;

namespace TrueBIM.App.Modules.EngineeringParameters;

internal static class EngineeringScope
{
    internal static readonly BuiltInCategory[] SizeCategories =
        [BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting];

    public static ICollection<Element> Collect(Document doc, DesignationScope scope, ICollection<ElementId> selected, View view)
    {
        using var filter = new ElementMulticategoryFilter(
            [.. SizeCategories, BuiltInCategory.OST_PipeInsulations, BuiltInCategory.OST_DuctInsulations]);
        IEnumerable<Element> candidates;
        if (scope == DesignationScope.Selection)
        {
            var ids = new HashSet<ElementId>(selected);
            foreach (ElementId id in selected)
            {
                var host = doc.GetElement(id);
                if (SupportsInsulation(host))
                    ids.UnionWith(InsulationLiningBase.GetInsulationIds(doc, id));
            }
            candidates = ids.Select(doc.GetElement).Where(e => e != null && filter.PassesFilter(e));
        }
        else
        {
            if (scope == DesignationScope.View && !FilteredElementCollector.IsViewValidForElementIteration(doc, view.Id))
                throw new InvalidOperationException("Revit не поддерживает выбор элементов на этом виде.");
            using FilteredElementCollector collector = scope == DesignationScope.View ? new(doc, view.Id) : new(doc);
            candidates = collector.WhereElementIsNotElementType().WherePasses(filter).ToElements();
        }

        bool temporary = scope == DesignationScope.View && view.IsTemporaryHideIsolateActive();
        var result = candidates.Where(e => Supported(e) && (!temporary ||
            view.IsElementVisibleInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate, e.Id))).ToDictionary(e => e.Id);
        if (scope == DesignationScope.View && result.Count > 0) DesignationViewVisibility.Restrict(doc, view, result);
        return result.Values;
    }

    private static bool SupportsInsulation(Element? host) =>
        host is Pipe or Duct ? Supported(host) :
        host?.Category?.Id == new ElementId(BuiltInCategory.OST_DuctFitting);

    private static bool Supported(Element element) => element switch
    {
        Pipe pipe => !pipe.IsPlaceholder,
        Duct duct => !duct.IsPlaceholder && duct.DuctType.Shape is ConnectorProfileType.Round or ConnectorProfileType.Rectangular,
        InsulationLiningBase insulation => SupportsInsulation(element.Document.GetElement(insulation.HostElementId)),
        FamilyInstance => true, // Category filter admits pipe families and duct fittings.
        _ => false
    };
}

internal sealed record SizeTarget(InternalDefinition Definition, string Key, string Label)
{
    internal static List<SizeTarget> List(Document doc)
    {
        var categories = EngineeringScope.SizeCategories.Select(id => Category.GetCategory(doc, id)).ToList();
        var targets = new List<SizeTarget>();
        using var it = doc.ParameterBindings.ForwardIterator();
        while (it.MoveNext())
        {
            if (it.Current is not InstanceBinding binding || !categories.Any(binding.Categories.Contains) ||
                it.Key is not InternalDefinition definition) continue;
#if REVIT2022_OR_GREATER
            if (definition.GetDataType() != SpecTypeId.String.Text) continue;
#else
            if (definition.ParameterType != ParameterType.Text) continue;
#endif
            if (doc.GetElement(definition.Id) is ParameterElement parameter)
                targets.Add(new(definition, parameter.UniqueId, definition.Name));
        }
        return targets.GroupBy(t => t.Label).SelectMany(group => group.Count() == 1 ? group.AsEnumerable()
                : group.Select(t => t with { Label = t.Label + " (ID " + t.Definition.Id + ")" }))
            .OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
