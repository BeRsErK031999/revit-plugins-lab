#if TRUEBIM_SLAB_OPENINGS
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.DB.Structure;

namespace TrueBIM.App.Modules.SlabReinforcement;

// The original command must not create another set over separately managed detailing.
// Check both the recorded owner and the current host, including copied instances.
internal static class OpeningOwnershipGuard
{
    internal static void RequireOriginalLayout(Floor floor)
    {
        Check(floor, new Guid("671ac1c2-60b1-42b1-93e6-a56c4455de72"), "Owner");
        Check(floor, new Guid("36763656-7583-4503-bfbd-29bbd88ae164"), "SlabUniqueId");
        Check(floor, new Guid("53BEF0AF-390B-4A41-B571-5CEBF378A21F"), "Owner");
        Check(floor, new Guid("528DB619-6D65-41AE-9240-0B303E40660A"), "SlabUniqueId");
    }

    private static void Check(Floor floor, Guid id, string field)
    {
        var schema = Schema.Lookup(id);
        if (schema == null) return;
        using var elements = new FilteredElementCollector(floor.Document);
        using var filter = new ExtensibleStorageFilter(id);
        foreach (var item in elements.WherePasses(filter))
        {
            using var tag = item.GetEntity(schema);
            if (item.Id == floor.Id) continue; // An empty roster may remain after removal.
            if (item is Rebar bar && bar.GetHostId() == floor.Id ||
                item is FamilyInstance frame && frame.Host?.Id == floor.Id ||
                tag.IsValid() && tag.Get<string>(field) == floor.UniqueId)
                throw new InvalidOperationException($"На плите {floor.Id} уже есть отдельное обрамление, ID {item.Id}. Обновите его в команде, создавшей раскладку. Повторное размещение отменено.");
        }
    }
}
#endif
