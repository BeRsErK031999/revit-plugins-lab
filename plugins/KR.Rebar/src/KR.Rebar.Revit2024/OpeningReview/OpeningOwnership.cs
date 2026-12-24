#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using KR.Rebar.Core;
using NativeBar = Autodesk.Revit.DB.Structure.Rebar;

namespace KR.Rebar.Revit2024;

// Keep both tools independent on the same host. The original slab digest and
// bar identities stay unchanged when the user adds or updates an opening.
internal static partial class RebarWriter
{
    private static readonly Guid OutlinesId = new("53BEF0AF-390B-4A41-B571-5CEBF378A21F");
    private static readonly Guid RoleId = new("728C6A46-B5DF-413D-AB7F-7C8EEBBBE55A");
    private static readonly Guid TrueBimOutlines = new("49771B6E-4964-466F-B119-D45CE4195C07");
    private const string OutlineName = "KRRebarOpeningBarsV1", RoleName = "KRRebarSlabPartsV1";

    private static Schema? OpeningSchema(Guid id, string name, bool create)
    {
        var schema = Schema.Lookup(id);
        if (schema == null && create)
        {
            using var b = new SchemaBuilder(id);
            b.SetSchemaName(name);
            b.SetVendorId("KRBR");
            b.SetApplicationGUID(ApplicationId);
            b.SetReadAccessLevel(AccessLevel.Public);
            b.SetWriteAccessLevel(AccessLevel.Application);
            foreach (var field in new[] { "Owner", "Uid", "Key", "State" })
                b.AddSimpleField(field, typeof(string));
            schema = b.Finish();
        }
        if (schema != null && (schema.SchemaName != name || schema.ApplicationGUID != ApplicationId ||
            schema.WriteAccessLevel != AccessLevel.Application || !schema.ReadAccessGranted() || !schema.WriteAccessGranted()))
            throw new InvalidOperationException("Конфликт меток обрамления KR.Rebar. Запись заблокирована.");
        return schema;
    }

    private static void SetOutline(Element element, Floor floor, Schema schema, string key, string state)
    {
        using var e = new Entity(schema);
        e.Set("Owner", floor.UniqueId);
        e.Set("Uid", element.UniqueId);
        e.Set("Key", key);
        e.Set("State", state);
        element.SetEntity(e);
    }

    internal static void MarkOpening(Floor floor, NativeBar bar, string key) =>
        SetOutline(bar, floor, OpeningSchema(OutlinesId, OutlineName, true)!, key, "");

    internal static string OpeningKey(string layout) => Hash(layout);

    internal static bool IsOpening(NativeBar bar)
    {
        var schema = Schema.Lookup(OutlinesId);
        if (schema == null) return false;
        using var stamp = bar.GetEntity(schema);
        return stamp.IsValid();
    }

    internal static void RequireOpeningHost(Floor floor)
    {
        string conflict = AccessConflict(floor);
        if (conflict.Length != 0 || !floor.IsValidObject || floor.Document.IsReadOnly ||
            floor.Document.IsLinked || AtomicUpdate.IsPending)
            throw new InvalidOperationException("Запись в плиту недоступна. " + conflict);
    }

    internal static string OpeningBase(Floor floor, out bool legacy)
    {
        legacy = false;
        var main = GetSchema(false);
        if (main == null) return "";
        using var host = floor.GetEntity(main);
        if (!host.IsValid()) return "";
        var layout = Inspect(floor);
        if (layout.BlockReason.Length != 0) throw new InvalidOperationException(layout.BlockReason);
        var roles = OpeningSchema(RoleId, RoleName, false);
        using var data = roles == null ? null : floor.GetEntity(roles);
        if (data == null || !data.IsValid() || data.Get<string>("State") != layout.Fingerprint)
            legacy = true;
        else if (data.Get<string>("Key") != "background")
            throw new InvalidOperationException("Проёмы уже обрамлены в команде «Плиты». Выберите там «Нет» для всех проёмов и обновите фон перед отдельным обрамлением.");
        return layout.Fingerprint;
    }

    private static bool IncludesOpening(Changes delta) =>
        delta.Paths.Values.Any(p => p.Group == "Frame" && !p.Key.StartsWith("Edge:", StringComparison.Ordinal));

    private static void RememberParts(Floor floor, Changes delta, string fingerprint) =>
        SetOutline(floor, floor, OpeningSchema(RoleId, RoleName, true)!,
            IncludesOpening(delta) ? "framed" : "background", fingerprint);

    // Every saved detail must still exist on the original floor with the same
    // identity, geometry, editable parameters and constraints. Never adopt a copy.
    internal static Dictionary<string, NativeBar> ReadOpeningBars(Floor floor, IEnumerable<NativeBar> bars, bool independent)
    {
        var result = new Dictionary<string, NativeBar>(StringComparer.Ordinal);
        var schema = OpeningSchema(OutlinesId, OutlineName, false);
        var foreign = independent ? Schema.Lookup(TrueBimOutlines) : null;
        if (schema == null && foreign == null) return result;
        var types = new Dictionary<long, BarTypeSpec>();
        var shapes = new Dictionary<long, string>();
        var records = new List<string>();
        foreach (var bar in bars)
        {
            if (foreign != null)
            {
                using var other = bar.GetEntity(foreign);
                if (other.IsValid()) throw new InvalidOperationException("На плите есть обрамление TrueBIM, ID " +
                    bar.Id.NumericValue() + ". Для обновления используйте исходную команду. Создание второго комплекта заблокировано.");
            }
            if (schema == null) continue;
            using var e = bar.GetEntity(schema);
            if (!e.IsValid()) continue;
            string key = e.Get<string>("Key"), state = e.Get<string>("State");
            if (e.Get<string>("Owner") != floor.UniqueId || e.Get<string>("Uid") != bar.UniqueId ||
                string.IsNullOrEmpty(key) || result.ContainsKey(key) || !IsManagedLayout(bar, floor, 1) ||
                bar.Pinned || AccessConflict(bar).Length != 0 || BarState(bar, types, shapes) != state)
                throw new InvalidOperationException("Проверьте стержень обрамления ID " + bar.Id.NumericValue() +
                    ". Состав или геометрия изменены, стержень закреплён либо недоступен для записи.");
            result.Add(key, bar);
            records.Add(Entry(key, bar.UniqueId, state));
        }
        if (schema != null)
        {
            using var master = floor.GetEntity(schema);
            if (master.IsValid() ? master.Get<string>("Owner") != floor.UniqueId ||
                master.Get<string>("State") != Digest(records) : result.Count > 0)
                throw new InvalidOperationException("Состав обрамления плиты изменился. Проверьте копии и удалённые стержни.");
        }
        return result;
    }

    internal static void StampOpenings(Floor floor, IDictionary<string, NativeBar> placed)
    {
        var schema = OpeningSchema(OutlinesId, OutlineName, true)!;
        var types = new Dictionary<long, BarTypeSpec>();
        var shapes = new Dictionary<long, string>();
        var records = new List<string>();
        foreach (var pair in placed)
        {
            var bar = pair.Value;
            string fingerprint = BarState(bar, types, shapes);
            using var previous = bar.GetEntity(schema);
            if (!previous.IsValid() || previous.Get<string>("Key") != pair.Key ||
                previous.Get<string>("Uid") != bar.UniqueId || previous.Get<string>("Owner") != floor.UniqueId)
                throw new InvalidOperationException("Не подтверждена принадлежность стержня " + bar.Id.NumericValue() + ".");
            var state = previous.Get<string>("State");
            if (string.IsNullOrEmpty(state)) SetOutline(bar, floor, schema, pair.Key, fingerprint);
            else if (state != fingerprint) throw new InvalidOperationException("Сместился сохраняемый стержень обрамления.");
            records.Add(Entry(pair.Key, bar.UniqueId, fingerprint));
        }
        if (records.Count == 0) floor.DeleteEntity(schema);
        else SetOutline(floor, floor, schema, "", Digest(records));
    }
}
