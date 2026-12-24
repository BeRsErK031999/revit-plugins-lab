using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.DB.Structure;
using TrueBIM.Structures.Core;
using NativeBar = Autodesk.Revit.DB.Structure.Rebar;

namespace TrueBIM.Structures.Revit
{
    internal static partial class RebarWriter
    {
        // Consumed synchronously by the command on Revit's main thread.
        public static double LastCommitMilliseconds { get; private set; }

#if KR_REBAR_INTEGRATION_PROBE
        internal static bool ProbeFail;
        internal sealed class SimulatedFailure : Exception { }
#endif

        internal static string Apply(Floor floor, SlabSnapshot snapshot, LayoutPlan plan, WriteState original)
        {
            return Apply(floor, new Changes(snapshot, plan, original));
        }

        internal static string Apply(Floor floor, Changes delta)
        {
            LastCommitMilliseconds = 0;
            SlabSnapshot snapshot = delta.Snapshot;
            WriteState original = delta.Original;
            WriteState current = Inspect(floor);
            if (!string.IsNullOrEmpty(current.BlockReason)) throw new InvalidOperationException(current.BlockReason);
#if !REVIT2022
            if (IncludesOpening(delta))
            {
                using (var data = RebarHostData.GetRebarHostData(floor))
                    if (ReadOpeningBars(floor, data.GetRebarsInHost(), true).Count != 0 ||
                        OpeningReview.OpeningPierFrames.HasFrames(floor))
                        throw new InvalidOperationException("На плите есть отдельное обрамление. В «Плитах» оставьте режим «Нет» для всех проёмов.");
            }
#endif
            if (current.HostKey != original.HostKey || current.Fingerprint != original.Fingerprint ||
                current.ShapeCatalog != original.ShapeCatalog || current.OwnedCount != original.OwnedCount)
                throw new InvalidOperationException("Состав арматуры или формы изменились. Откройте настройки заново.");
            // Reuse the confirmed changes only if every path still belongs to the same bar.
            foreach (var old in original.IdByPath)
            {
                string uid;
                if (!current.IdByPath.TryGetValue(old.Key, out uid) || uid != old.Value)
                    throw new InvalidOperationException("Привязка стержней изменилась. Откройте настройки заново.");
            }

            Document doc = floor.Document;
            var types = ValidatePlanTypes(doc, delta.Paths.Values);
            if (delta.AddCount == 0 && delta.Remove.Count == 0)
                return "Изменений нет. Сохранены все стержни (" + delta.Kept.Count + ").";

            ValidateShapes(doc, types, delta);

            var created = new Dictionary<string, string>(StringComparer.Ordinal);
            string expected = null;
            var transaction = new AtomicUpdate();
            transaction.Run(doc,
                delegate
                {
                    if (!CanModify(floor))
                        throw new InvalidOperationException("Редактирование плиты недоступно. Проверьте права и режим Revit.");
                    DeleteReplaced(floor, delta.Remove);
                    foreach (var item in delta.Paths)
                    {
                        if (delta.Kept.ContainsKey(item.Key)) continue;
                        NativeBar bar = CreateBar(floor, snapshot, item.Value, types[item.Value.Type.Key]);
                        created.Add(item.Key, bar.UniqueId);
#if KR_REBAR_TEST_FAULT
                        if (created.Count == (delta.AddCount + 1) / 2)
                            throw new InvalidOperationException("Тест отката после частичного создания стержней.");
#elif KR_REBAR_INTEGRATION_PROBE
                        if (ProbeFail && created.Count == (delta.AddCount + 1) / 2)
                            throw new SimulatedFailure();
#endif
                    }
                },
                delegate
                {
                    bool adjusted = false;
                    foreach (var item in created)
                    {
                        var bar = doc.GetElement(item.Value) as NativeBar;
                        var path = delta.Paths[item.Key];
                        adjusted |= RestoreCoverOffsets(floor, bar, path.Points.Select(p => World(snapshot, p)).ToArray());
                    }
                    if (adjusted) doc.Regenerate();
                    Schema schema = GetSchema(true);
                    var records = new List<string>(delta.Paths.Count);
                    // This is a new transaction. Re-read all observed types after the build commit.
                    var observed = new Dictionary<long, BarTypeSpec>();
                    foreach (var item in delta.Paths)
                    {
                        string id;
                        bool added = created.TryGetValue(item.Key, out id);
                        if (!added) id = delta.Kept[item.Key];
                        var bar = doc.GetElement(id) as NativeBar;
                        string actual = VerifyAndReadState(floor, bar, snapshot, item.Value, observed);
                        if (added) Stamp(schema, bar, snapshot.Key, item.Key, actual, item.Value.Positions);
                        // Kept bars must retain their original tag. The final Inspect
                        // rejects any unplanned changes resulting from Revit constraints.
                        records.Add(Entry(item.Key, id, actual));
                    }
                    expected = Digest(records);
                    Stamp(schema, floor, snapshot.Key, Digest(delta.Paths.Keys), expected, records.Count);
#if !REVIT2022
                    RememberParts(floor, delta, expected);
#endif
                },
                delegate
                {
                    WriteState result = Inspect(floor);
                    if (!string.IsNullOrEmpty(result.BlockReason)) throw new InvalidOperationException(result.BlockReason);
                    if (result.Fingerprint != expected || result.OwnedCount != delta.Paths.Count)
                        throw new InvalidOperationException("Состав или геометрия после записи изменились. Проверьте модель и привязки.");
                });
            LastCommitMilliseconds = transaction.CommitMilliseconds;

            return string.Format(Inv, "Создано {0}, удалено {1}, оставлено без изменения {2}, пропущено 0. " +
                "Проверено стержней — {3}. Для отмены используйте одну команду Undo.",
                created.Count, delta.Remove.Count, delta.Kept.Count, delta.Paths.Values.Sum(p=>p.Positions));
        }

        private static Dictionary<string, RebarBarType> ValidatePlanTypes(Document doc, IEnumerable<BarPath> paths)
        {
            var types = new Dictionary<string, RebarBarType>(StringComparer.Ordinal);
            var observed = new Dictionary<string, BarTypeSpec>(StringComparer.Ordinal);
            foreach (BarPath bar in paths)
            {
                BarTypeSpec actual;
                if (!observed.TryGetValue(bar.Type.Key, out actual))
                {
                    var type = doc.GetElement(bar.Type.Key) as RebarBarType;
                    types.Add(bar.Type.Key, type);
                    actual = ReadType(type);
                    observed.Add(bar.Type.Key, actual);
                }
                // Different specs may share a key. Check each against the actual Revit values.
                ValidateType(actual, bar.Type);
            }
            return types;
        }

        private static void ValidateShapes(Document doc, IDictionary<string, RebarBarType> types, Changes delta)
        {
            // This preflight only rules out absent shapes. Revit decides the
            // exact match, which is independently checked after creation.
            var missing = delta.Paths.Where(x => !delta.Kept.ContainsKey(x.Key))
                .Select(x => new { Type = x.Value.Type.Key, Segments = x.Value.Points.Count - 1 })
                .Distinct().ToList();
            if (missing.Count == 0) return;
            using (var collector = new FilteredElementCollector(doc))
            {
                foreach (RebarShape shape in collector.OfClass(typeof(RebarShape)))
                {
                    if (shape.RebarStyle != RebarStyle.Standard) continue;
                    using (var definition = shape.GetRebarShapeDefinition())
                    {
                        var segments = definition as RebarShapeDefinitionBySegments;
                        if (segments == null) continue;
                        missing.RemoveAll(x => segments.NumberOfSegments == x.Segments && shape.GetAllowed(types[x.Type]));
                    }
                    if (missing.Count == 0) return;
                }
            }
            throw new InvalidOperationException("Для типа «" + ((Element)types[missing[0].Type]).Name +
                "» загрузите в проект " + (missing[0].Segments == 1 ? "прямую" : "П-образную") +
                " стандартную форму арматуры без крюков и откройте команду заново.");
        }

        private static void DeleteReplaced(Floor floor, IReadOnlyList<string> uids)
        {
            if (uids.Count == 0) return;
            Document doc = floor.Document;
            var removed = new HashSet<ElementId>();
            foreach (string uid in uids)
            {
                NativeBar bar = doc.GetElement(uid) as NativeBar;
                if (bar == null || !CanModify(bar) || bar.Pinned || !IsManagedLayout(bar, floor,bar.Quantity))
                    throw new InvalidOperationException("Не удалось подтвердить возможность замены стержня. Проверьте права и привязки.");
                removed.Add(bar.Id);
            }
            // Never allow cascading removal of annotations or any object outside
            // the exact set whose ownership and state have just been validated.
            if (removed.Count != uids.Count || !removed.SetEquals(doc.Delete(removed.ToList())))
                throw new InvalidOperationException("Замена затрагивает зависимые элементы. Проверьте марки, размеры и связи.");
        }
    }
}
