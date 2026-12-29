using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Box = TrueBIM.Structures.Revit.Sheets.SheetRules.Box;

namespace TrueBIM.Structures.Revit.Sheets
{
    // One provenance key on objects created by us. User objects carry no added parameters.
    internal static class PlacementGuard
    {
        private static readonly Guid Storage = new Guid("7c791fa0-e72a-46ec-82c6-53f75335cae2");
        private const string Name = "KRRebarSheetSourceV1";

        private static Schema GetSchema(bool create)
        {
            var schema = Schema.Lookup(Storage);
            if (schema == null && create)
            {
                using (var b = new SchemaBuilder(Storage))
                {
                    b.SetSchemaName(Name);
                    ModelStorage.Configure(b);
                    b.AddSimpleField("SourceKey",typeof(string));
                    schema = b.Finish();
                }
            }
            return ModelStorage.Resolve(schema, Storage, Name);
        }

        internal static HashSet<string> Known(IEnumerable<Element> previous)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var schema = GetSchema(false);
            if (schema == null) return keys;
            foreach (var e in previous.Where(x => x is Viewport || x is ScheduleSheetInstance))
                using (var trace = ModelStorage.Read(e, schema))
                    if (trace != null && trace.IsValid()) keys.Add(trace.Get<string>("SourceKey"));
            return keys;
        }

        internal static void Record(Element created, string key, HashSet<string> keys)
        {
            if (!keys.Add(key))
                throw new InvalidOperationException("На этом листе уже есть размещение TrueBIM · КР для выбранного источника. Проверьте лист.");
            using (var trace = new Entity(GetSchema(true)))
            {
                trace.Set<string>("SourceKey",key);
                created.SetEntity(trace);
            }
        }

        internal static IList<Element> Existing(Document doc, ViewSheet sheet)
        {
            if (!new FilteredElementCollector(doc,sheet.Id).OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsNotElementType().Any())
                throw new InvalidOperationException("Для проверки габаритов нужен лист с основной надписью.");
            return new FilteredElementCollector(doc,sheet.Id).WhereElementIsNotElementType()
                .Where(e => e is Viewport ||
                    (e is ScheduleSheetInstance && !((ScheduleSheetInstance)e).IsTitleblockRevisionSchedule) ||
                    (e.OwnerViewId == sheet.Id && (e is TextNote || e is ImageInstance ||
                    (e is FamilyInstance && e.Category != null &&
                     e.Category.Id.NumericValue() == (long)BuiltInCategory.OST_GenericAnnotation)))).ToList();
        }

        internal static Box Measure(Element e, ViewSheet sheet)
        {
            var bounds = e == null ? null : e.get_BoundingBox(sheet);
            if (bounds == null) throw new InvalidOperationException("Не удалось проверить габариты объекта листа.");
            var a = bounds.Min;
            var b = bounds.Max;
            var vp = e as Viewport;
            if (vp != null)
            {
                using (var label = vp.GetLabelOutline())
                {
                    if (label != null && !label.IsEmpty)
                    {
                        var l = label.MinimumPoint; var r = label.MaximumPoint;
                        return new Box(Math.Min(a.X,l.X),Math.Min(a.Y,l.Y),Math.Max(b.X,r.X),Math.Max(b.Y,r.Y));
                    }
                }
            }
            return new Box(a.X,a.Y,b.X,b.Y);
        }
    }
}
