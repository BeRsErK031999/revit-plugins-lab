using System;
using System.Collections.Generic;
using System.Linq;
using KR.Rebar.Core;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.DB.Structure;
using NativeBar = Autodesk.Revit.DB.Structure.Rebar;

namespace KR.Rebar.Revit2024
{
    internal static partial class RebarWriter
    {
#if KR_REBAR_INTEGRATION_PROBE
        private static readonly Guid StorageId = new Guid("5a22064e-657e-4800-9d53-834562784fdc");
        private static readonly Guid ApplicationId = new Guid("67b22c86-b1c6-44bd-8348-a946704f2d59");
        private const string SchemaName = "KRRebarSlabProbeV1";
#else
        private static readonly Guid StorageId = new Guid("347018bf-9b99-43ae-8c11-274da9580ddf");
        private static readonly Guid ApplicationId = new Guid("33a29403-6fbc-4a92-a616-bd7c48db46ab");
        private const string SchemaName = "KRRebarSlabV1";
#endif

        private static Schema GetSchema(bool create)
        {
            Schema schema = Schema.Lookup(StorageId);
            if (schema == null && create)
            {
                using (SchemaBuilder b = new SchemaBuilder(StorageId))
                {
                    b.SetSchemaName(SchemaName);
                    b.SetDocumentation("KR.Rebar v1. Host records bind the complete set of bar keys, IDs and state hashes. A bar record binds one path to its host and its post-commit state.");
                    b.SetVendorId("KRBR");
                    b.SetApplicationGUID(ApplicationId);
                    b.SetReadAccessLevel(AccessLevel.Public);
                    b.SetWriteAccessLevel(AccessLevel.Application);
                    foreach (string field in new[] { "Algorithm", "Host", "Identity", "Plan", "State" })
                        b.AddSimpleField(field, typeof(string));
                    b.AddSimpleField("Count", typeof(int));
                    schema = b.Finish();
                }
            }
            if (schema != null && (schema.SchemaName != SchemaName || schema.ApplicationGUID != ApplicationId ||
                schema.WriteAccessLevel != AccessLevel.Application || !schema.ReadAccessGranted() ||
                !schema.WriteAccessGranted()))
                throw new InvalidOperationException("Конфликт схемы KR.Rebar или идентификатора надстройки. Проверьте манифест и сборку.");
            return schema;
        }

        private static void Stamp(Schema schema, Element element, string host, string plan, string state, int count)
        {
            using (Entity tag = new Entity(schema))
            {
                tag.Set<string>("Algorithm", Algorithm);
                tag.Set<string>("Host", host);
                tag.Set<string>("Identity", element.UniqueId);
                tag.Set<string>("Plan", plan);
                tag.Set<string>("State", state);
                tag.Set<int>("Count", count);
                element.SetEntity(tag);
            }
        }

        private static bool Valid(Entity tag, Element element, string host)
        {
            return tag != null && tag.IsValid() && tag.Get<string>("Algorithm") == Algorithm &&
                tag.Get<string>("Host") == host && tag.Get<string>("Identity") == element.UniqueId;
        }

        private static string Entry(string path, string uid, string state)
        {
            return path + "|" + uid + "|" + state;
        }

        private static bool CanModify(Element element)
        {
#if REVIT2022
            // Element.IsModifiable is unavailable. Recheck access inside the
            // guarded transaction. Any native rejection still rolls it back.
            if (!element.IsValidObject) return false;
            var doc = element.Document;
            return doc.IsModifiable && !doc.IsReadOnly && !doc.IsLinked && AccessConflict(element) == "";
#else
            return element.IsModifiable;
#endif
        }

        private static string AccessConflict(Element element)
        {
            if (element.Pinned) return "Элемент закреплён.";
            if (element.GroupId != ElementId.InvalidElementId ||
                element.AssemblyInstanceId != ElementId.InvalidElementId)
                return "Элемент входит в группу или сборку.";
            Document doc = element.Document;
            if (doc.IsWorkshared)
            {
                if (WorksharingUtils.GetCheckoutStatus(doc, element.Id) == CheckoutStatus.OwnedByOtherUser)
                    return "Элемент занят другим участником. Запросите доступ.";
                ModelUpdatesStatus status = WorksharingUtils.GetModelUpdatesStatus(doc, element.Id);
                if (status == ModelUpdatesStatus.DeletedInCentral || status == ModelUpdatesStatus.UpdatedInCentral)
                    return "Элемент изменён в хранилище. Обновите локальные данные.";
            }
            return "";
        }

        private static WriteState Blocked(Element element, string message)
        {
            return new WriteState("", "", new Dictionary<string, string>(), "Элемент " + element.Id.NumericValue() + ". " + message);
        }

        private static string ReadShapeCatalog(Document doc)
        {
            var shapes = new List<string>();
            using (var collector = new FilteredElementCollector(doc))
            {
                foreach (RebarShape shape in collector.OfClass(typeof(RebarShape)))
                {
                    if (shape.RebarStyle != RebarStyle.Standard) continue;
                    shapes.Add(shape.UniqueId + "|" + shape.VersionGuid.ToString("D") + "|" + ((Element)shape).Name);
                }
            }
            return Digest(shapes);
        }

        internal static WriteState Inspect(Floor floor)
        {
            if (AtomicUpdate.IsPending)
                throw new InvalidOperationException("Сначала завершите обработку ошибок Revit.");
            if (floor == null || !floor.IsValidObject)
                throw new InvalidOperationException("Плита удалена или недоступна. Выберите плиту заново.");
            Document doc = floor.Document;
            if (doc.IsReadOnly || doc.IsLinked || doc.IsFamilyDocument || !RebarHostData.IsValidHost(floor))
                return Blocked(floor, "Плита не допускает размещение арматуры в этом документе.");
            string conflict = AccessConflict(floor);
            if (conflict.Length != 0) return Blocked(floor, conflict);

            string host = floor.UniqueId;
            var ids = new Dictionary<string, string>(StringComparer.Ordinal);
            var records = new List<string>();
            Schema schema = GetSchema(false);
            using (RebarHostData data = RebarHostData.GetRebarHostData(floor))
            using (Entity master = schema == null ? null : floor.GetEntity(schema))
            {
                if (data == null || data.GetAreaReinforcementsInHost().Count > 0 ||
                    data.GetPathReinforcementsInHost().Count > 0 || data.GetRebarContainersInHost().Count > 0 ||
                    data.GetFabricAreasInHost().Count > 0 || data.GetFabricSheetsInHost().Count > 0)
                    return Blocked(floor, "Проверьте основание. Совмещение с системами армирования, сетками и контейнерами не поддерживается.");

                IList<NativeBar> bars = data.GetRebarsInHost();
#if !REVIT2022
                try
                {
                    var independent = ReadOpeningBars(floor, bars, false);
                    if (independent.Count != 0)
                    {
                        var exclude = new HashSet<ElementId>(independent.Values.Select(b => b.Id));
                        bars = bars.Where(b => !exclude.Contains(b.Id)).ToList();
                    }
                }
                catch (InvalidOperationException failure) { return Blocked(floor, failure.Message); }
#endif
                if (master == null || !master.IsValid())
                {
                    if (bars.Count > 0)
                        return Blocked(floor, "Уже есть арматура без проверяемой раскладки KR.Rebar. Используйте копию опалубки без стержней.");
                    return new WriteState(host, Hash("Empty|" + host), ids, "", ReadShapeCatalog(doc));
                }
                if (!Valid(master, floor, host) || master.Get<int>("Count") != bars.Count || bars.Count == 0)
                    return Blocked(floor, "Состав раскладки изменён, метка повреждена или плита скопирована. Проверьте стержни вручную.");

                // Cache within this read only. The next Inspect (including the post-commit
                // verification) must observe updated types and shapes again.
                var types = new Dictionary<long, BarTypeSpec>();
                var shapes = new Dictionary<long, string>();
                foreach (NativeBar bar in bars)
                {
                    conflict = AccessConflict(bar);
                    if (conflict.Length != 0) return Blocked(bar, conflict);
                    using (Entity tag = bar.GetEntity(schema))
                    {
                        if (!Valid(tag, bar, host) || !IsManagedLayout(bar, floor,tag.Get<int>("Count")))
                            return Blocked(bar, "Обнаружена чужая, скопированная или изменённая арматура. Автозамена заблокирована.");
                        string path = tag.Get<string>("Plan");
                        string state = tag.Get<string>("State");
                        if (string.IsNullOrEmpty(path) || ids.ContainsKey(path) || state != BarState(bar, types, shapes))
                            return Blocked(bar, "Стержень изменён или продублирован. Проверьте ручные правки до обновления.");
                        string uid = bar.UniqueId;
                        ids.Add(path, uid);
                        records.Add(Entry(path, uid, state));
                    }
                }
                string fingerprint = Digest(records);
                if (master.Get<string>("State") != fingerprint || master.Get<string>("Plan") != Digest(ids.Keys))
                    return Blocked(floor, "Нарушена целостность раскладки. Проверьте состав арматуры.");
                return new WriteState(host, fingerprint, ids, "", ReadShapeCatalog(doc));
            }
        }
    }
}
