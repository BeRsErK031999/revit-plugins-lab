#nullable enable
using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace TrueBIM.Structures.Revit;

// Standalone commands have distinct AddInIds. Only the TrueBIM vendor can write
// the new records. Existing application-owned records are read, never modified.
internal static class ModelStorage
{
    private static readonly Guid LegacyApplication = new("33a29403-6fbc-4a92-a616-bd7c48db46ab");
    private static readonly Dictionary<Guid, (Guid Id, string Name)> Previous = new()
    {
        [new Guid("1200baf7-07bb-4adc-a805-cbaad48dd9f5")] = (new Guid("347018bf-9b99-43ae-8c11-274da9580ddf"), "KRRebarSlabV1"),
        [new Guid("9bd0b5c8-f884-423e-bd32-13d632d6d843")] = (new Guid("e2297a87-f4d7-4558-8951-0221aeedd679"), "KRRebarVerticalV1"),
        [new Guid("7c791fa0-e72a-46ec-82c6-53f75335cae2")] = (new Guid("26aecb7f-b840-4643-8636-97dcfd90f031"), "KRRebarSheetSourceV1"),
        [new Guid("3171d16a-9567-4367-bf78-ef78e9c81ac8")] = (new Guid("022194a9-6cad-4804-b58b-13aeaff26548"), "KRRebarIsoOverlayV1"),
        [new Guid("671ac1c2-60b1-42b1-93e6-a56c4455de72")] = (new Guid("53BEF0AF-390B-4A41-B571-5CEBF378A21F"), "KRRebarOpeningBarsV1"),
        [new Guid("435a245a-9bfc-4ed8-907c-03532b14e318")] = (new Guid("728C6A46-B5DF-413D-AB7F-7C8EEBBBE55A"), "KRRebarSlabPartsV1"),
        [new Guid("36763656-7583-4503-bfbd-29bbd88ae164")] = (new Guid("528db619-6d65-41ae-9240-0b303e40660a"), "KRRebarPierFrameV1"),
        [new Guid("c7140873-dae5-4b2f-9fbe-a17052b4175c")] = (new Guid("90e1a7ad-669b-43e9-9d6f-64e76184a044"), "KRRebarPierFrameChoiceV1"),
    };

    internal static void Configure(SchemaBuilder builder)
    {
        builder.SetVendorId("TRBM");
        builder.SetReadAccessLevel(AccessLevel.Public);
        builder.SetWriteAccessLevel(AccessLevel.Vendor);
    }

    internal static Schema? Resolve(Schema? current, Guid key, string name)
    {
        if (current == null) return Legacy(key);
        if (current.SchemaName != name || current.VendorId != "TRBM" ||
            current.WriteAccessLevel != AccessLevel.Vendor ||
            !current.ReadAccessGranted() || !current.WriteAccessGranted())
            throw new InvalidOperationException("Конфликт меток КР. Проверьте версию и регистрацию TrueBIM.");
        return current;
    }

    private static Schema? Legacy(Guid key)
    {
        if (!Previous.TryGetValue(key, out var previous)) return null;
        var schema = Schema.Lookup(previous.Id);
        if (schema != null && (schema.SchemaName != previous.Name || schema.ApplicationGUID != LegacyApplication ||
            schema.WriteAccessLevel != AccessLevel.Application || !schema.ReadAccessGranted()))
            throw new InvalidOperationException("Не удалось подтвердить принадлежность ранее созданной раскладки.");
        return schema;
    }

    internal static IEnumerable<Schema> Sources(Schema? primary)
    {
        if (primary == null) yield break;
        yield return primary;
        var old = Legacy(primary.GUID);
        if (old != null) yield return old;
    }

    // A project may contain both old and newly written hosts. Unchanged bars
    // retain their original tag and pass the same identity and geometry checks.
    internal static Entity Read(Element element, Schema primary)
    {
        var tag = element.GetEntity(primary);
        if (tag.IsValid()) return tag;
        var old = Legacy(primary.GUID);
        if (old == null) return tag;
        tag.Dispose();
        return element.GetEntity(old);
    }
}
