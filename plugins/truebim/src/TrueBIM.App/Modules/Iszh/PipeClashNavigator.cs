using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.Iszh;

internal static class PipeClashNavigator
{
    private const string Stale = "Состав пары изменился. Повторите проверку.";

    private static (Pipe Pipe, RevitLinkInstance? Link, Element Other) Resolve(Document host, ClashPairId id)
    {
        if (host.GetElement(RevitElementIds.Create(id.Pipe)) is not Pipe pipe)
            throw new InvalidOperationException(Stale);
        var link = id.Link < 0 ? null : host.GetElement(RevitElementIds.Create(id.Link)) as RevitLinkInstance;
        var source = id.Link < 0 ? host : link?.GetLinkDocument();
        var other = source?.GetElement(RevitElementIds.Create(id.Other));
        if (other == null) throw new InvalidOperationException(Stale);
        return (pipe, link, other);
    }

    internal static void Select(UIDocument ui, IEnumerable<PipeClashRow> rows)
    {
        var unique = new Dictionary<(long Link, long Element), Reference>();
        foreach (var row in rows)
        {
            var (pipe, link, other) = Resolve(ui.Document, row.Key);
            unique[(-1, row.PipeId)] = new Reference(pipe);
            var target = new Reference(other);
            unique[(row.Key.Link, row.OtherId)] = link == null ? target : target.CreateLinkReference(link);
        }
#if REVIT2023_OR_GREATER
        ui.Selection.SetReferences(unique.Values.ToList());
#else
        ui.Selection.SetElementIds(unique.Values.Select(x => x.ElementId).Distinct().ToList());
#endif
    }

    internal static Action? Focus(UIDocument ui, PipeClashRow row)
    {
        var doc = ui.Document;
        var (pipe, link, other) = Resolve(doc, row.Key);
        XYZ? center = PipeClashSearch.Locate(pipe, other, link?.GetTotalTransform() ?? Transform.Identity);
        if (center == null || center.DistanceTo(new XYZ(row.X, row.Y, row.Z)) > 1e-5)
            throw new InvalidOperationException(Stale);

        // Reserve a small box at the contact, independent of the total length of either object.
        double half = Math.Max(200.0 / 304.8, pipe.Diameter * 1.5);
        var offset = new XYZ(half, half, half);
        using var group = new TransactionGroup(doc, "ИСЖ · Показать пересечение");
        group.Start();
        View3D view;
        using (var tx = new Transaction(doc, "Приблизить место пересечения"))
        {
            tx.Start();
            view = ReviewView(doc);
            view.IsSectionBoxActive = true;
            view.SetSectionBox(new BoundingBoxXYZ { Min = center - offset, Max = center + offset });
            if (tx.Commit() != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit не применил рамку.");
        }
        var actual = view.GetSectionBox();
        if (!view.IsSectionBoxActive || actual.Transform.OfPoint((actual.Min + actual.Max) * .5).DistanceTo(center) > 1e-5)
            throw new InvalidOperationException("Проверьте настройки рамки на 3D-виде коллизий.");
        bool opening = ui.ActiveView.Id != view.Id;
        if (opening) ui.ActiveView = view;
        Select(ui, new[] { row });
        ui.RefreshActiveView();
        if (group.Assimilate() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit отменил изменение вида.");

        // On first activation the UIView can still report 0 x 0. Revit then replaces
        // any early zoom with its default fit. Finish once layout has settled.
        void Zoom()
        {
            if (!doc.IsValidObject || !doc.Equals(ui.Application.ActiveUIDocument?.Document) ||
                !view.IsValidObject || ui.ActiveView.Id != view.Id) return;
            var bounds = view.GetSectionBox();
            if (bounds.Transform.OfPoint((bounds.Min + bounds.Max) * .5).DistanceTo(center) > 1e-5) return;
            var window = ui.GetOpenUIViews().FirstOrDefault(v => v.ViewId == view.Id);
            if (window == null) throw new InvalidOperationException("Не удалось открыть 3D-вид.");
            var diagonal = (view.RightDirection + view.UpDirection) * (half * 1.65);
            window.ZoomAndCenterRectangle(center - diagonal, center + diagonal);
        }

        if (opening) return Zoom;
        Zoom();
        return null;
    }

    private static View3D ReviewView(Document doc)
    {
        string suffix = doc.IsWorkshared ? "_" + new string(doc.Application.Username
            .Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray()) : "";
        string name = "TrueBIM_ИСЖ_Коллизии" + suffix;
        var existing = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
            .FirstOrDefault(x => !x.IsTemplate && !x.IsPerspective && x.Name == name);
        if (existing != null) return existing;
        var type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
            .First(t => t.ViewFamily == ViewFamily.ThreeDimensional);
        var view = View3D.CreateIsometric(doc, type.Id);
        view.Name = name;
        view.ViewTemplateId = ElementId.InvalidElementId;
        view.Discipline = ViewDiscipline.Coordination;
        view.DetailLevel = ViewDetailLevel.Fine;
        view.DisplayStyle = DisplayStyle.Wireframe;
        view.Scale = 10;
        view.AreAnnotationCategoriesHidden = true;
        return view;
    }
}
