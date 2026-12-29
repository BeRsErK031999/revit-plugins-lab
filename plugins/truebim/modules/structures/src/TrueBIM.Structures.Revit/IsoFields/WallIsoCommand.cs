using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Revit.Vertical;
using TrueBIM.Structures.Slabs.IsoFields;
using TrueBIM.Structures.UI.IsoFields;

namespace TrueBIM.Structures.Revit.IsoFields
{
    internal static class WallIsoCommand
    {
        sealed class OnlyWalls : ISelectionFilter
        {
            public bool AllowElement(Element e) { return e is Wall; }
            public bool AllowReference(Reference r, XYZ point) { return false; }
        }

        internal static Result Pick(UIApplication app)
        {
            var selection = app.ActiveUIDocument.Selection.PickObjects(ObjectType.Element, new OnlyWalls(),
                "Выберите до 100 прямых несущих стен. После выбора нажмите «Готово».");
            return Show(app, selection.Select(r => r.ElementId).Distinct().ToList());
        }

        internal static IsoWallTarget Snapshot(Wall wall)
        {
            var host = new VerticalHost(wall, false);
            var start = host.World(new PointMm(0, host.Shape.Depth / 2, 0));
            var delta = host.World(new PointMm(host.Shape.Length, host.Shape.Depth / 2, 0)) - start;
            double scale = UnitUtils.ConvertFromInternalUnits(1, UnitTypeId.Millimeters);
            return new IsoWallTarget(wall.Id.NumericValue().ToString(), host.Shape,
                new PointMm(start.X * scale, start.Y * scale, start.Z * scale),
                Math.Atan2(delta.Y, delta.X) * 180 / Math.PI);
        }

        internal static Result Show(UIApplication app, ICollection<ElementId> ids)
        {
            if (ids.Count < 1 || ids.Count > 100)
                throw new InvalidOperationException("Выберите от 1 до 100 стен одного этажа.");
            var doc = app.ActiveUIDocument.Document;
            var snapshots = new List<IsoWallTarget>();
            var revisions = new Dictionary<ElementId, Guid>();
            var objects = new Dictionary<string, ElementId>();
            foreach (var id in ids.OrderBy(v => v.NumericValue()))
            {
                var wall = doc.GetElement(id) as Wall;
                if (wall == null) throw new InvalidOperationException("В выборке есть другой элемент ID " + id.NumericValue() + ". Оставьте только стены.");
                try
                {
                    var snapshot = Snapshot(wall);
                    snapshots.Add(snapshot);
                    revisions.Add(id,wall.VersionGuid);
                    objects.Add(snapshot.Id,id);
                }
                catch (InvalidOperationException ex)
                {
                    throw new InvalidOperationException("Стена ID " + id.NumericValue() + ". " + ex.Message, ex);
                }
            }

            using (var view = new IsoWallBindingView(snapshots.ToArray()))
            {
                new WindowInteropHelper(view).Owner = app.MainWindowHandle;
                if (view.ShowDialog() != true || view.SelectedField == null) return Result.Cancelled;
                var field = view.SelectedField;
                ElementId id = objects[field.Match.Target.Id];
                var chosen = doc.GetElement(id) as Wall;
                if (chosen == null || !chosen.IsValidObject || chosen.VersionGuid != revisions[id] ||
                    !app.ActiveUIDocument.Document.Equals(doc))
                    throw new InvalidOperationException("Стена изменилась. Повторите привязку расчётных полей.");
                return VerticalCommands.RunWithField(app, id, field);
            }
        }
    }
}
