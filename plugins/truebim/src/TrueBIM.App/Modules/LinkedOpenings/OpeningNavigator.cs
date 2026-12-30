#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.SelectionBox;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.LinkedOpenings;

internal static class OpeningNavigator
{
    public static string Navigate(UIDocument ui, OpeningRow row)
    {
        var doc = ui.Document;
        bool show = row.OpeningId.HasValue;
        var id = row.OpeningId ?? row.HostId ?? throw new InvalidOperationException("В отчёте нет ID элемента.");
        var element = doc.GetElement(RevitElementIds.Create(id));
        if (element == null || (row.UniqueId != null && element.UniqueId != row.UniqueId))
            throw new InvalidOperationException($"Элемент ID {id} больше не найден. Возможно, его удалили или отменили создание.");

        if (!show)
        {
            if (element is not HostObject host || !OpeningHosts.Supports(host))
                throw new InvalidOperationException($"Элемент ID {id} не является основой отверстия.");
            ui.Selection.SetElementIds(new[] { element.Id });
            return $"Выбрана основа ID {id}.";
        }

        if (element is not Opening && element is not FamilyInstance { Host: Wall or Floor })
            throw new InvalidOperationException($"Элемент ID {id} не является отверстием на поддерживаемой основе.");
        if (doc.IsReadOnly || doc.IsModifiable)
            throw new InvalidOperationException("Для настройки 3D-вида завершите редактирование и откройте проект для записи.");

        var bounds = element.get_BoundingBox(null)
            ?? throw new InvalidOperationException($"Не удалось определить границы отверстия ID {id}.");
        var section = SelectionBoxBounds.Enclose(SelectionBoxBounds.Corners(bounds, Transform.Identity), Transform.Identity);
        View3D view;
        using (var tx = new Transaction(doc, "Показать отверстие по связи ИОС в 3D"))
        {
            tx.Start();
            view = ReviewView(doc);
            view.IsSectionBoxActive = true;
            view.SetSectionBox(section);
            if (tx.Commit() != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit отменил изменение границ 3D-вида.");
        }
        if (ui.ActiveView.Id != view.Id) ui.ActiveView = view;
        ui.RefreshActiveView();
        ui.Selection.SetElementIds(new[] { element.Id });
        ui.GetOpenUIViews().FirstOrDefault(open => open.ViewId == view.Id)?.ZoomToFit();
        return $"Отверстие ID {id} выделено на виде «{view.Name}».";
    }

    private static View3D ReviewView(Document doc)
    {
        string name = "TrueBIM · Отверстия ИОС";
        if (doc.IsWorkshared)
        {
            var user = doc.Application.Username;
            name += " · " + new string(user.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' ? c : '_').ToArray());
        }
        var existing = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
            .FirstOrDefault(v => !v.IsTemplate && !v.IsPerspective && v.Name == name);
        if (existing != null) return existing;

        var type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
            .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional)
            ?? throw new InvalidOperationException("В проекте нет типа 3D-вида.");
        var view = View3D.CreateIsometric(doc, type.Id);
        view.Name = name;
        return view;
    }
}
#endif
