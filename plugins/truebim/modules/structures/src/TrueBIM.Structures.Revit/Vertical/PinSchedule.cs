using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.DB.Structure;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Revit.Vertical;

namespace TrueBIM.Structures.Revit
{
    internal static partial class RebarWriter
    {
        const string PinPrefix = "KR.Pin/";
        static bool IsPinKey(string key) { return key.StartsWith(PinPrefix, StringComparison.Ordinal); }

        static bool AllowedSymbol(FamilySymbol type)
        {
            return type != null && type.Category != null &&
                type.Category.Id.NumericValue() == (long)BuiltInCategory.OST_GenericModel &&
                type.FamilyName == "KR.Pin" && type.Family.FamilyPlacementType == FamilyPlacementType.OneLevelBased;
        }

        internal static Dictionary<string, string> PinSymbols(Document doc)
        {
            using (var collector = new FilteredElementCollector(doc))
                return collector.OfClass(typeof(FamilySymbol)).OfCategory(BuiltInCategory.OST_GenericModel)
                    .Cast<FamilySymbol>().Where(AllowedSymbol).GroupBy(t => t.Name)
                    .Where(g => g.Count() == 1).ToDictionary(g => "Условно · KR.Pin · " + g.Key, g => g.Single().UniqueId);
        }

        static Parameter PinParameter(FamilyInstance item, string name, StorageType storage)
        {
            var options = item.GetParameters(name);
            if (options.Count != 1 || options[0].IsReadOnly || options[0].StorageType != storage ||
                (storage == StorageType.Integer && options[0].Definition.GetDataType() != SpecTypeId.Int.Integer))
                throw new InvalidOperationException("В KR.Pin нужен один редактируемый параметр экземпляра " + name +
                    (storage == StorageType.Integer ? " (целое число)." : " (текст)."));
            return options[0];
        }

        internal static bool AppendPinStamp(Element host, ICollection<string> versions, PinIndex pins)
        {
            var schema = VerticalSchema(false);
            if (schema == null) return true;
            using (var master = ModelStorage.Read(host, schema))
            {
                if (!master.IsValid()) return true;
                foreach (var slot in master.Get<IDictionary<string, string>>("Bars").Where(x => IsPinKey(x.Key)))
                {
                    if (master.Get<string>("Host") != host.UniqueId) return false;
                    var item = host.Document.GetElement(slot.Value) as FamilyInstance;
                    try { versions.Add(slot.Value + ":" + PinState(item, pins)); }
                    catch (InvalidOperationException) { return false; }
                }
            }
            return true;
        }

        // A read phase owns its index. Never reuse it across transactions or after regeneration.
        internal sealed class PinIndex
        {
            readonly Dictionary<string, Dictionary<string, ElementId>> byFamily =
                new Dictionary<string, Dictionary<string, ElementId>>(StringComparer.Ordinal);

            internal void Check(FamilyInstance item)
            {
                string mark = PinParameter(item, "KR_Position", StorageType.String).AsString();
                if (string.IsNullOrEmpty(mark)) throw new InvalidOperationException("Не задана позиция KR.Pin.");
                var family = item.Symbol.Family;
                Dictionary<string, ElementId> owners;
                if (!byFamily.TryGetValue(family.UniqueId, out owners))
                {
                    owners = new Dictionary<string, ElementId>(StringComparer.Ordinal);
                    foreach (var typeId in family.GetFamilySymbolIds())
                    using (var filter = new FamilyInstanceFilter(item.Document, typeId))
                    using (var collector = new FilteredElementCollector(item.Document))
                    {
                        foreach (FamilyInstance other in collector.WherePasses(filter))
                        foreach (var parameter in other.GetParameters("KR_Position"))
                        {
                            if (parameter.StorageType != StorageType.String) continue;
                            string key = parameter.AsString();
                            if (string.IsNullOrEmpty(key)) continue;
                            ElementId previous;
                            if (!owners.TryGetValue(key, out previous)) owners.Add(key, other.Id);
                            else if (previous != other.Id) owners[key] = ElementId.InvalidElementId;
                        }
                    }
                    byFamily.Add(family.UniqueId, owners);
                }
                ElementId owner;
                if (!owners.TryGetValue(mark, out owner) || owner != item.Id)
                    throw new InvalidOperationException("Нельзя однозначно определить позицию " + mark +
                        ". Проверьте дубликаты KR.Pin и ID " + item.Id.NumericValue() + ".");
            }
        }

        static string PinState(FamilyInstance item, PinIndex pins)
        {
            if (item == null || !AllowedSymbol(item.Symbol) || item.GroupId != ElementId.InvalidElementId ||
                item.Pinned || !(item.Location is LocationPoint) || !string.IsNullOrEmpty(AccessConflict(item)))
                throw new InvalidOperationException("Проверьте принадлежность и доступ к условной позиции KR.Pin.");
            pins.Check(item);
            var value = new StringBuilder(item.Symbol.UniqueId).Append('|').Append(item.LevelId.NumericValue());
            var tr = item.GetTransform();
            AppendPoint(value, tr.Origin); AppendPoint(value, tr.BasisX); AppendPoint(value, tr.BasisY); AppendPoint(value, tr.BasisZ);
            foreach (Parameter p in item.Parameters.Cast<Parameter>().OrderBy(x => x.Id.NumericValue()))
                if (!p.IsReadOnly) value.Append('|').Append(p.Id.NumericValue()).Append('=').Append(ValueOf(p));
            return Hash(value.ToString());
        }

        internal sealed class PinSchedule
        {
            internal readonly string Key, Position;
            internal readonly int Count;
            readonly FamilySymbol symbol;
            readonly Level level;
            readonly XYZ location;

            internal PinSchedule(VerticalHost host, string symbolId, IReadOnlyList<BarPath> all)
            {
                var pins = all.Where(p => p.Group == "Pin").ToArray();
                var doc = host.Element.Document;
                symbol = doc.GetElement(symbolId) as FamilySymbol;
                level = doc.GetElement(host.Element.LevelId) as Level;
                if (level == null)
                {
                    var p = host.Element.get_Parameter(BuiltInParameter.FAMILY_BASE_LEVEL_PARAM);
                    if (p != null && p.StorageType == StorageType.ElementId) level = doc.GetElement(p.AsElementId()) as Level;
                }
                if (!host.Cage || pins.Length == 0 || !AllowedSymbol(symbol) || level == null)
                    throw new InvalidOperationException("Проверьте KR.Pin, базовый уровень и назначение связей каркаса.");
                Count = pins.Length;
                location = host.World(pins[0].Points[1]);
                var shape = new StringBuilder(symbol.UniqueId).Append('|').Append(level.UniqueId);
                foreach (var pin in pins)
                {
                    shape.Append('|').Append(pin.Type.Key);
                    foreach (var pt in pin.Points) AppendPoint(shape, host.World(pt));
                }
                Key = PinPrefix + Hash(shape.ToString());
                Position = "ПС-" + host.Element.Id.NumericValue() + "-" + Key.Substring(PinPrefix.Length, 8);
            }

            internal string Create(Document doc)
            {
                if (!symbol.IsActive) { symbol.Activate(); doc.Regenerate(); }
                // This overload uses the level as Z origin for one-level families.
                // World() is in project coordinates, independent of the displayed elevation base.
                var localPoint = new XYZ(location.X, location.Y, location.Z - level.ProjectElevation);
                var item = doc.Create.NewFamilyInstance(localPoint, symbol, level, StructuralType.NonStructural);
                if (item == null || !PinParameter(item, "KR_Count", StorageType.Integer).Set(Count) ||
                    !PinParameter(item, "KR_Position", StorageType.String).Set(Position))
                    throw new InvalidOperationException("Не удалось задать количество или марку условных связей.");
                return item.UniqueId;
            }

            // Some templates apply an instance elevation after placement. Only the new
            // symbol may be aligned, and only along its own level's vertical axis.
            internal bool AlignNew(FamilyInstance item)
            {
                if (item == null || item.Symbol.Id != symbol.Id || item.LevelId != level.Id ||
                    item.Pinned || !(item.Location is LocationPoint)) return false;
                var delta = location - item.GetTransform().Origin;
                if (Math.Abs(Mm(delta.Z)) <= CheckMm ||
                    Mm(new XYZ(delta.X, delta.Y, 0).GetLength()) > CheckMm) return false;
                ElementTransformUtils.MoveElement(item.Document, item.Id, new XYZ(0, 0, delta.Z));
                return true;
            }

            internal string Verify(FamilyInstance item, PinIndex pins)
            {
                string state = PinState(item, pins);
                if (item.Symbol.Id != symbol.Id || item.LevelId != level.Id)
                    throw new InvalidOperationException("Тип или базовый уровень KR.Pin отличается от предпросмотра.");
                var delta = item.GetTransform().Origin - location;
                if (Mm(delta.GetLength()) > CheckMm)
                    throw new InvalidOperationException(string.Format(
                        "Положение KR.Pin отличается от предпросмотра. Смещение по X, Y, Z в мм — {0:F3}, {1:F3}, {2:F3}.",
                        Mm(delta.X), Mm(delta.Y), Mm(delta.Z)));
                if (PinParameter(item, "KR_Count", StorageType.Integer).AsInteger() != Count ||
                    PinParameter(item, "KR_Position", StorageType.String).AsString() != Position)
                    throw new InvalidOperationException("Количество или позиция KR.Pin отличается от предпросмотра.");
                return state;
            }
        }
    }
}
