using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.BimTools.ClashReport.Models;
using TrueBIM.App.Modules.SelectionBox;
using TrueBIM.App.Services.Logging;
using RevitColor = Autodesk.Revit.DB.Color;

namespace TrueBIM.App.Modules.BimTools.ClashReport.Services;

public sealed class ClashViewNavigator
{
    private const string ViewName = "BIM_Clash_Report_3D";
    private readonly ITrueBimLogger logger;

    private readonly Dictionary<ElementId, OverrideGraphicSettings> previousOverrides = new();
    private string? previousViewId;

    public ClashViewNavigator(ITrueBimLogger logger)
    {
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public ClashNavigationResult Focus(UIDocument uiDocument, Document document, ClashItem item, ClashReportProfile profile)
    {
        Guard.NotNull(uiDocument, nameof(uiDocument));
        Guard.NotNull(document, nameof(document));
        Guard.NotNull(item, nameof(item));
        Guard.NotNull(profile, nameof(profile));

        XYZ? point = item.HasPoint ? new XYZ(item.X!.Value, item.Y!.Value, item.Z!.Value) : null;
        BoundingBoxXYZ? sectionBox = null;
        if (item.IsNavisworks)
        {
            if (point is null)
                return new ClashNavigationResult(false,
                    "Не удалось прочитать точку коллизии. При выгрузке XML из Navisworks включите «Точка конфликта».",
                    string.Empty, 0);

            XYZ center = document.ActiveProjectLocation.GetTotalTransform().OfPoint(point);
            sectionBox = Padded(center, center);
        }

        IReadOnlyList<ClashEndpoint> pair = new ClashElementResolver().ResolvePair(document, item);
        sectionBox ??= BuildLegacySectionBox(pair, point, item.Bounds);
        if (sectionBox is null)
            return new ClashNavigationResult(false, "Нет найденных элементов или координат для построения рамки.", string.Empty, 0);

        bool isolate = profile.IsolateOnNavigate && pair.Count > 0;
        List<ClashLinkPreview.Batch> previews = new();
        string note = "";
        if (isolate)
        {
            try
            {
                foreach (var endpoint in pair.Where(p => p.Link != null))
                {
                    var color = !profile.HighlightOnNavigate ? new RevitColor(165, 165, 165)
                        : endpoint == pair[0] ? new RevitColor(220, 100, 75) : new RevitColor(90, 145, 210);
                    var geometry = ClashLinkPreview.Build(endpoint, color);
                    if (geometry.Count == 0)
                    {
                        isolate = false;
                        previews.Clear();
                        note = "Для элемента связи нет поверхностей. Показано окружение внутри рамки.";
                        break;
                    }
                    previews.AddRange(geometry);
                }
                if (previews.Count > 0) ClashLinkPreview.Register(document);
            }
            catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ApplicationException or InvalidOperationException or ArgumentException)
            {
                logger.Warning($"Clash link preview unavailable: {ex.Message}");
                previews.Clear();
                isolate = false;
                note = "Revit не смог построить геометрию элемента связи. Показано окружение внутри рамки.";
            }
        }

        View3D? view = null;
        using (Transaction transaction = new(document, "TrueBIM: показать коллизию"))
        {
            transaction.Start();
            view = FindOrCreateView(document);
            if (view.IsTemporaryHideIsolateActive())
                view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
            // Set defaults on first use, then respect manual changes during this session.
            if (previousViewId != view.UniqueId)
            {
                if (view.get_Parameter(BuiltInParameter.MODEL_GRAPHICS_STYLE)?.IsReadOnly != true)
                    view.DisplayStyle = DisplayStyle.ShadingWithEdges;
                if (view.get_Parameter(BuiltInParameter.VIEW_DETAIL_LEVEL)?.IsReadOnly != true)
                    view.DetailLevel = ViewDetailLevel.Fine;
            }
            view.IsSectionBoxActive = true;
            view.SetSectionBox(sectionBox);

            if (isolate)
            {
                document.Regenerate();
                var visible = new FilteredElementCollector(document, view.Id)
                    .OfCategory(BuiltInCategory.OST_SectionBox).ToElementIds().ToList();
                visible.AddRange(pair.Where(p => p.Link == null).Select(p => p.Element.Id));
                view.IsolateElementsTemporary(visible.Distinct().ToList());
            }

            if (previousViewId == view.UniqueId)
                foreach (var saved in previousOverrides.Where(p => document.GetElement(p.Key) != null))
                    view.SetElementOverrides(saved.Key, saved.Value);

            var originals = new Dictionary<ElementId, OverrideGraphicSettings>();
            if (profile.HighlightOnNavigate)
            {
                for (int i = 0; i < pair.Count; i++)
                {
                    ClashEndpoint endpoint = pair[i];
                    if (endpoint.Link != null || originals.ContainsKey(endpoint.Element.Id)) continue;
                    originals.Add(endpoint.Element.Id, view.GetElementOverrides(endpoint.Element.Id));
                    view.SetElementOverrides(endpoint.Element.Id, CreateOverride(i == 0
                        ? new RevitColor(255, 60, 40) : new RevitColor(30, 120, 255)));
                }
            }

            if (transaction.Commit() != TransactionStatus.Committed)
                return new ClashNavigationResult(false, "Revit отменил изменение границ вида.", view.Name, 0);
            previousViewId = view.UniqueId;
            previousOverrides.Clear();
            foreach (var original in originals) previousOverrides.Add(original.Key, original.Value);
        }

        try
        {
            ClashLinkPreview.Set(view, sectionBox, previews);
            uiDocument.ActiveView = view;
            uiDocument.RefreshActiveView();
            ClashElementResolver.Select(uiDocument, pair);
            uiDocument.GetOpenUIViews().FirstOrDefault(open => open.ViewId == view.Id)?.ZoomToFit();
        }
        catch (Exception exception) when (exception is InvalidOperationException or Autodesk.Revit.Exceptions.InvalidOperationException)
        {
            logger.Warning($"Failed to activate clash report view '{view.Name}': {exception.Message}");
            return new ClashNavigationResult(false, $"Section box обновлен, но Revit не переключил активный вид: {exception.Message}", view.Name, pair.Count);
        }

        logger.Info($"Clash '{item.ClashId}' focused in '{view.Name}' with {pair.Count} resolved elements.");
        string message = note.Length > 0 ? note : isolate
            ? $"В рамке изолировано элементов: {pair.Count}."
            : "Открыта секущая рамка вокруг коллизии.";
        return new ClashNavigationResult(true, message, view.Name, pair.Count);
    }

    private static View3D FindOrCreateView(Document document)
    {
        string viewName = document.IsWorkshared
            ? $"{ViewName}_{SanitizeUserName(document.Application.Username)}"
            : ViewName;
        View3D? existing = new FilteredElementCollector(document)
            .OfClass(typeof(View3D))
            .Cast<View3D>()
            .FirstOrDefault(view => !view.IsTemplate && string.Equals(view.Name, viewName, StringComparison.CurrentCultureIgnoreCase));
        if (existing is not null)
        {
            return existing;
        }

        ViewFamilyType viewFamilyType = new FilteredElementCollector(document)
            .OfClass(typeof(ViewFamilyType))
            .Cast<ViewFamilyType>()
            .First(type => type.ViewFamily == ViewFamily.ThreeDimensional);
        View3D view3D = View3D.CreateIsometric(document, viewFamilyType.Id);
        view3D.Name = viewName;
        return view3D;
    }

    private static string SanitizeUserName(string name)
    {
        string cleaned = new(name.Select(character => char.IsLetterOrDigit(character) || character is ' ' or '-' or '_'
            ? character : '_').ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "Пользователь" : cleaned.Trim();
    }

    private static BoundingBoxXYZ? BuildLegacySectionBox(IReadOnlyList<ClashEndpoint> pair, XYZ? point, ClashItem.NavigationBounds? bounds)
    {
        if (bounds != null)
            return Padded(new XYZ(bounds.MinX, bounds.MinY, bounds.MinZ), new XYZ(bounds.MaxX, bounds.MaxY, bounds.MaxZ));

        List<BoundingBoxXYZ> boxes = [];
        foreach (ClashEndpoint endpoint in pair)
        {
            if (endpoint.Element.get_BoundingBox(null) is not { } box) continue;
            var corners = SelectionBoxBounds.Corners(box, endpoint.Link?.GetTotalTransform() ?? Transform.Identity).ToList();
            boxes.Add(new BoundingBoxXYZ
            {
                Min = new XYZ(corners.Min(p => p.X), corners.Min(p => p.Y), corners.Min(p => p.Z)),
                Max = new XYZ(corners.Max(p => p.X), corners.Max(p => p.Y), corners.Max(p => p.Z))
            });
        }

        const double tolerance = SelectionBoxBounds.PaddingFeet;
        if (point != null && boxes.All(b =>
                point.X >= b.Min.X - tolerance && point.X <= b.Max.X + tolerance &&
                point.Y >= b.Min.Y - tolerance && point.Y <= b.Max.Y + tolerance &&
                point.Z >= b.Min.Z - tolerance && point.Z <= b.Max.Z + tolerance))
            return Padded(point, point);

        if (boxes.Count == 0) return null;
        // For clearance clashes the two nearest faces bound the gap on the separated axis.
        return Padded(new XYZ(boxes.Max(b => b.Min.X), boxes.Max(b => b.Min.Y), boxes.Max(b => b.Min.Z)),
            new XYZ(boxes.Min(b => b.Max.X), boxes.Min(b => b.Max.Y), boxes.Min(b => b.Max.Z)));
    }

    private static BoundingBoxXYZ Padded(XYZ a, XYZ b)
    {
        double margin = SelectionBoxBounds.PaddingFeet;
        return new BoundingBoxXYZ
        {
            Min = new XYZ(Math.Min(a.X, b.X) - margin, Math.Min(a.Y, b.Y) - margin, Math.Min(a.Z, b.Z) - margin),
            Max = new XYZ(Math.Max(a.X, b.X) + margin, Math.Max(a.Y, b.Y) + margin, Math.Max(a.Z, b.Z) + margin)
        };
    }

    private static OverrideGraphicSettings CreateOverride(RevitColor color)
    {
        OverrideGraphicSettings settings = new();
        settings.SetProjectionLineColor(color);
        settings.SetProjectionLineWeight(6);
        return settings;
    }
}
