using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.DB.Structure;
using KR.Rebar.Core;
using KR.Rebar.Revit2024.Vertical;
using NativeBar = Autodesk.Revit.DB.Structure.Rebar;

namespace KR.Rebar.Revit2024
{
    // Use the same state and parameter fingerprints as slab bars. The vertical
    // master is stored on the host only, under a separate application schema.
    internal static partial class RebarWriter
    {
        static readonly Guid VerticalId = new Guid("e2297a87-f4d7-4558-8951-0221aeedd679");

        static Schema VerticalSchema(bool create)
        {
            Schema s = Schema.Lookup(VerticalId);
            if (s == null && create)
            using (var builder = new SchemaBuilder(VerticalId))
            {
                builder.SetSchemaName("KRRebarVerticalV1");
                builder.SetApplicationGUID(ApplicationId);
                builder.SetVendorId("KRBR");
                builder.SetReadAccessLevel(AccessLevel.Public);
                builder.SetWriteAccessLevel(AccessLevel.Application);
                builder.AddSimpleField("Host", typeof(string));
                builder.AddSimpleField("State", typeof(string));
                builder.AddMapField("Bars", typeof(string), typeof(string));
                s = builder.Finish();
            }
            if (s != null && (s.SchemaName != "KRRebarVerticalV1" || s.ApplicationGUID != ApplicationId ||
                s.WriteAccessLevel != AccessLevel.Application || !s.ReadAccessGranted() || !s.WriteAccessGranted()))
                throw new InvalidOperationException("Конфликт меток вертикального армирования KR.Rebar.");
            return s;
        }

        static bool SingleVertical(NativeBar bar, Element host)
        {
            return bar != null && bar.GetHostId() == host.Id && bar.IsRebarShapeDriven() &&
                   bar.LayoutRule == RebarLayoutRule.Single && bar.Quantity == 1 &&
                   bar.NumberOfBarPositions == 1 && bar.DoesBarExistAtPosition(0) &&
                   bar.GetCouplerId(0) == ElementId.InvalidElementId && bar.GetCouplerId(1) == ElementId.InvalidElementId &&
                   bar.GetHookTypeId(0) == ElementId.InvalidElementId && bar.GetHookTypeId(1) == ElementId.InvalidElementId;
        }

        internal static WriteState InspectVertical(Element host)
        {
            string conflict = AccessConflict(host);
            if (conflict.Length != 0) return Blocked(host, conflict);
            var ids = new Dictionary<string, string>(StringComparer.Ordinal);
            var schema = VerticalSchema(false);
            using (var data = RebarHostData.GetRebarHostData(host))
            using (var master = schema == null ? null : host.GetEntity(schema))
            {
                if (data == null || data.GetAreaReinforcementsInHost().Count > 0 ||
                    data.GetPathReinforcementsInHost().Count > 0 || data.GetRebarContainersInHost().Count > 0 ||
                    data.GetFabricAreasInHost().Count > 0 || data.GetFabricSheetsInHost().Count > 0)
                    return Blocked(host, "В конструкции есть другая система армирования.");
                var actual = data.GetRebarsInHost();
                if (master == null || !master.IsValid())
                {
                    if (actual.Count != 0) return Blocked(host, "На основании уже есть арматура без метки KR.Rebar.");
                    return new WriteState(host.UniqueId, Hash(host.UniqueId), ids, "");
                }
                var byPath = master.Get<IDictionary<string, string>>("Bars");
                if (master.Get<string>("Host") != host.UniqueId || byPath.Count == 0 || byPath.Count != actual.Count)
                    return Blocked(host, "Изменился состав стержней либо скопировано основание.");
                var byId = byPath.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);
                var records = new List<string>();
                var observedTypes = new Dictionary<long, BarTypeSpec>();
                var observedShapes = new Dictionary<long, string>();
                foreach (NativeBar bar in actual)
                {
                    string path;
                    if (!SingleVertical(bar, host) || !byId.TryGetValue(bar.UniqueId, out path))
                        return Blocked(host, "Проверьте принадлежность и состав арматуры.");
                    conflict = AccessConflict(bar);
                    if (conflict.Length != 0) return Blocked(bar, conflict);
                    ids.Add(path, bar.UniqueId);
                    records.Add(Entry(path, bar.UniqueId, BarState(bar, observedTypes, observedShapes)));
                }
                string fingerprint = Digest(records);
                if (fingerprint != master.Get<string>("State"))
                    return Blocked(host, "Есть ручные правки стержней. Автозамена заблокирована.");
                return new WriteState(host.UniqueId, fingerprint, ids, "");
            }
        }

        internal sealed class VerticalChange
        {
            internal readonly VerticalHost Host;
            internal readonly WriteState Original;
            internal readonly Dictionary<string, BarPath> Paths = new Dictionary<string, BarPath>();
            internal readonly Dictionary<string, string> Kept = new Dictionary<string, string>();
            internal readonly List<string> Remove = new List<string>();
            internal int Added { get { return Paths.Count - Kept.Count; } }

            internal VerticalChange(VerticalHost host, WriteState original, IReadOnlyList<BarPath> bars)
            {
                Host = host;
                Original = original;
                if (bars.Count == 0 || original.HostKey != host.Element.UniqueId || original.BlockReason.Length != 0)
                    throw new InvalidOperationException("Не удалось подтвердить исходную раскладку.");
                foreach (var bar in bars)
                {
                    var value = new StringBuilder("v1:").Append(bar.Type.Key).Append('|').Append(bar.Group);
                    foreach (var point in bar.Points) AppendPoint(value, host.World(point));
                    var key = Hash(value.ToString());
                    if (Paths.ContainsKey(key)) throw new InvalidOperationException("В раскладке есть дубликаты.");
                    Paths.Add(key, bar);
                }
                foreach (var pair in original.IdByPath)
                {
                    if (Paths.ContainsKey(pair.Key)) Kept.Add(pair.Key, pair.Value);
                    else Remove.Add(pair.Value);
                }
            }
        }

        static NativeBar MakeVertical(VerticalHost h, BarPath path, RebarBarType type, RebarShape prepared)
        {
            var host = h.Element;
            var doc = host.Document;
            XYZ[] points = path.Points.Select(h.World).ToArray();
            XYZ normal = points.Length > 2 ? XYZ.BasisZ :
                (Math.Abs(points[0].Z - points[1].Z) > 1e-8 ? XYZ.BasisX : XYZ.BasisZ);
            if (points.Length == 3) normal = JointNormal(points);
            var curves = new List<Curve>();
            try
            {
                VerticalLines(doc, points, curves);
                var bar = prepared != null
                    ? NativeBar.CreateFromCurvesAndShape(doc, prepared, type, null, null, host, normal, curves,
                        RebarHookOrientation.Left, RebarHookOrientation.Right)
                    : NativeBar.CreateFromCurves(doc, RebarStyle.Standard, type, null, null, host, normal, curves,
                        RebarHookOrientation.Left, RebarHookOrientation.Right, true, false);
                if (bar == null)
                    throw new InvalidOperationException("Загрузите в проект подходящую форму без крюков для " +
                        (points.Length == 5 ? "прямоугольного хомута." : points.Length == 4 ? "П-скобы." :
                        points.Length == 3 ? "Г-стержня с загибом 90°." : "прямого стержня."));
                return bar;
            }
            finally { foreach (Curve c in curves) c.Dispose(); }
        }

        static bool VerifyVertical(NativeBar bar, VerticalHost host, BarPath path)
        {
            if (!SingleVertical(bar, host.Element) || bar.Document.GetElement(bar.GetTypeId()).UniqueId != path.Type.Key)
                return false;
            var points = path.Points.Select(host.World).ToArray();
            var shape = bar.Document.GetElement(bar.GetShapeId()) as RebarShape;
            if (shape == null || shape.RebarStyle != (points.Length == 5 ? RebarStyle.StirrupTie : RebarStyle.Standard))
                return false;
            if (points.Length > 2)
            {
                var physical = Centreline(bar, false);
                try
                {
                    if ((points.Length == 3 || points.Length == 4) &&
                        (!MatchesBent(physical, (XYZ[])points.Clone(), path.Type) ||
                         Math.Abs(Mm(physical.Sum(c => c.Length)) - path.Length) > CheckMm)) return false;
                    if (points.Length == 5)
                    {
                        var type = (RebarBarType)bar.Document.GetElement(bar.GetTypeId());
                        double radius = (Mm(type.StirrupTieBendDiameter) + path.Type.Diameter) / 2;
                        var arcs = physical.OfType<Arc>().ToArray();
                        // The open seam itself may not be filleted. Every actual
                        // corner must keep the requested bend radius and plane.
                        if (arcs.Length < 3 || arcs.Length > 4 || physical.OfType<Line>().Count() != 4 ||
                            arcs.Any(a => Math.Abs(Mm(a.Radius) - radius) > CheckMm ||
                                Math.Abs(Mm(a.Center.Z - points[0].Z)) > CheckMm ||
                                Math.Abs(Mm(a.Length) - radius * Math.PI / 2) > CheckMm))
                            return false;
                    }
                }
                finally { foreach (var c in physical) c.Dispose(); }
            }
            var curves = Centreline(bar, true);
            try
            {
                if (Matches(curves, points, false) || Matches(curves, points, true)) return true;
                // The first corner of a closed shape may be rotated by Revit.
                if (points.Length != 5) return false;
                for (int offset = 1; offset <= 3; offset++)
                {
                    var rotated = Enumerable.Range(0, 5).Select(i => points[(i + offset) % 4]).ToArray();
                    if (Matches(curves, rotated, false) || Matches(curves, rotated, true)) return true;
                }
                return false;
            }
            finally { foreach (var c in curves) c.Dispose(); }
        }

        internal static void ApplyVertical(Document doc, VerticalChange[] changes)
        {
            var pending = changes.Where(c => c.Added + c.Remove.Count != 0).ToArray();
            if (pending.Length == 0) return;
            var types = ValidatePlanTypes(doc, pending.SelectMany(c => c.Paths.Values));
            var final = new Dictionary<VerticalChange, Dictionary<string, string>>();
            var preserved = new Dictionary<string, string>();
            var beforeTypes = new Dictionary<long, BarTypeSpec>();
            var beforeShapes = new Dictionary<long, string>();
            foreach (var c in pending)
            {
                var e = c.Host.Element;
                c.Host.CheckReturns(c.Paths.Values);
                var state = InspectVertical(e);
                if (e.VersionGuid != c.Host.Version || state.BlockReason.Length > 0 ||
                    state.Fingerprint != c.Original.Fingerprint || state.HostKey != c.Original.HostKey)
                    throw new InvalidOperationException("Конструкция изменилась. Откройте настройки снова.");
                final.Add(c, new Dictionary<string, string>(c.Kept));
                foreach (string id in c.Kept.Values)
                    preserved.Add(id, BarState((NativeBar)doc.GetElement(id), beforeTypes, beforeShapes));
            }
            var prepared = PrepareVerticalShapes(doc, pending, types);
            new AtomicUpdate().Run(doc, delegate
            {
                foreach (var c in pending)
                {
                    var host = c.Host.Element;
                    if (!CanModify(host)) throw new InvalidOperationException("У элемента нет доступа к записи.");
                    if (c.Remove.Count > 0)
                    {
                        var ids = c.Remove.Select(uid => doc.GetElement(uid).Id).ToList();
                        if (!new HashSet<ElementId>(ids).SetEquals(doc.Delete(ids)))
                            throw new InvalidOperationException("Замена затрагивает зависимые элементы. Проверьте размеры и марки.");
                    }
                    foreach (var pair in c.Paths)
                        if (!c.Kept.ContainsKey(pair.Key))
                            final[c].Add(pair.Key, MakeVertical(c.Host, pair.Value, types[pair.Value.Type.Key],
                                pair.Value.Points.Count == 5 || pair.Value.Points.Count == 3 ? prepared[c][pair.Key] : null).UniqueId);
                }
            }, delegate
            {
                bool adjusted = false;
                foreach (var c in pending)
                {
                    // A wall used as a pylon can snap new corner bars to bends of
                    // the closed ties in this cage. Never take over another cage.
                    HashSet<string> ties = null;
                    if (c.Host.Cage && c.Host.Element is Wall)
                        foreach (var pair in c.Paths)
                            if (pair.Value.Points.Count == 5)
                            {
                                if (ties == null) ties = new HashSet<string>();
                                ties.Add(final[c][pair.Key]);
                            }
                    foreach (var pair in c.Paths)
                    {
                        if (c.Kept.ContainsKey(pair.Key)) continue;
                        var bar = doc.GetElement(final[c][pair.Key]) as NativeBar;
                        adjusted |= RestoreBarOffsets(c.Host.Element, bar, pair.Value.Points.Select(c.Host.World).ToArray(),
                            pair.Value.Group == "Main" ? ties : null);
                    }
                }
                if (adjusted) doc.Regenerate();
                var schema = VerticalSchema(true);
                foreach (var c in pending)
                {
                    var host = c.Host.Element;
                    var records = new List<string>();
                    var observedTypes = new Dictionary<long, BarTypeSpec>();
                    var observedShapes = new Dictionary<long, string>();
                    foreach (var pair in c.Paths)
                    {
                        var bar = doc.GetElement(final[c][pair.Key]) as NativeBar;
                        if (!VerifyVertical(bar, c.Host, pair.Value))
                        {
                            if (bar != null && pair.Value.Points.Count == 2)
                            {
                                var axis = Centreline(bar, false);
                                try
                                {
                                    var target = pair.Value.Points.Select(c.Host.World).ToArray();
                                    if (!Matches(axis, target, false) && !Matches(axis, target, true))
                                        throw AxisMismatch(pair.Value, 0, target, axis);
                                }
                                finally { foreach (var line in axis) line.Dispose(); }
                            }
                            throw new InvalidOperationException("Ось " + pair.Value.Key + " отличается от предпросмотра.");
                        }
                        string previous;
                        string state = BarState(bar, observedTypes, observedShapes);
                        if (preserved.TryGetValue(bar.UniqueId, out previous) && previous != state)
                            throw new InvalidOperationException("Revit изменил сохраняемый стержень. Проверьте связи.");
                        records.Add(Entry(pair.Key, bar.UniqueId, state));
                    }
                    using (var master = new Entity(schema))
                    {
                        master.Set<string>("Host", host.UniqueId);
                        master.Set<string>("State", Digest(records));
                        master.Set<IDictionary<string, string>>("Bars", final[c]);
                        host.SetEntity(master);
                    }
                }
            }, delegate
            {
                foreach (var c in pending)
                {
                    var state = InspectVertical(c.Host.Element);
                    if (state.BlockReason.Length != 0 || state.OwnedCount != c.Paths.Count)
                        throw new InvalidOperationException("Проверка состава арматуры не пройдена. " + state.BlockReason);
                }
            });
        }
    }
}
