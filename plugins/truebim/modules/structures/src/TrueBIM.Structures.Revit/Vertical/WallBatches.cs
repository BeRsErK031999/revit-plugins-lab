using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.Structures.UI.Vertical;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.Revit.Vertical
{
    internal static partial class VerticalCommands
    {
        sealed class WallEntry
        {
            public ElementId Id;
            public VerticalHost Host;
            public WriteState State;
            public double? Layer;
            public WallSelection Row;
        }

        static WallEntry ReadWall(Document doc, ElementId id)
        {
            var row = new WallSelection { Id = id.NumericValue(), Dimensions = "—" };
            var entry = new WallEntry { Id = id, Row = row };
            var element = doc.GetElement(id);
            if (!(element is Wall)) { row.Block = "В выбранных есть другой тип элемента."; return entry; }
            try { entry.Host = new VerticalHost(element, false); }
            catch (InvalidOperationException ex) { row.Block = ex.Message; return entry; }
            catch (ArgumentException ex) { row.Block = ex.Message; return entry; }
            entry.Layer = Cover(element);
            var shape = entry.Host.Shape;
            row.Dimensions = string.Format("{0:0.###} × {1:0.###} × {2:0.###} · {3} · {4}", shape.Length,
                shape.Depth, shape.Height, entry.Layer.HasValue ? entry.Layer.Value.ToString("0.###") : "—", shape.Openings.Count);
            entry.State = RebarWriter.InspectVertical(element);
            row.Block = doc.IsReadOnly ? "Проект доступен только для чтения." : entry.State.BlockReason;
            return entry;
        }

        static Result RunWalls(UIApplication app, IList<ElementId> ids, string operation)
        {
            var ui = app.ActiveUIDocument;
            var doc = ui.Document;
            var all = ids.OrderBy(id => id.NumericValue()).Select(id => ReadWall(doc, id)).ToArray();
            var valid = all.Where(e => e.Host != null).ToArray();
            int[] partitions = WallRows.Partition(valid.Select(e => e.Host.Shape).ToArray(), valid.Select(e => e.Layer).ToArray());
            for (int n = 0; n < valid.Length; n++)
            {
                var item = valid[n];
                item.Row.Group = partitions[n] + 1;
                item.Row.Difference = n == 0 ? "Первая подходящая стена" : partitions[n] == 0 ? "Совпадает" :
                    WallRows.Difference(valid[0].Host.Shape, item.Host.Shape, valid[0].Layer, item.Layer);
            }
            var selection = new WallSelectionWindow(all.Select(e => e.Row));
            new WindowInteropHelper(selection).Owner = app.MainWindowHandle;
            if (selection.ShowDialog() != true)
            {
                if (selection.Locate) ui.Selection.SetElementIds(all.Where(w => !string.IsNullOrEmpty(w.Row.Block)).Select(w => w.Id).ToList());
                return Result.Cancelled;
            }
            var included = all.Where(w => w.Row.Included).ToArray();
            if (included.Length == 0 || included.Any(w => !string.IsNullOrEmpty(w.Row.Block))) return Result.Cancelled;
            var types = SlabReader.Types(doc);
            if (types.Count == 0) return Explain("Загрузите в проект типоразмеры арматуры.");
            var changes = new List<RebarWriter.VerticalChange>();
            var summaries = new List<string>();
            int positions = 0;
            foreach (var group in included.GroupBy(e => e.Row.Group).OrderBy(g => g.Key))
            {
                var first = group.First();
                string names = string.Join(", ", group.Select(w => w.Row.Id));
                // No projecting joints across a batch. All hosts remain independent.
                var window = new VerticalWindow(first.Host.Shape, false, group.Count(),
                    "Группа " + group.Key + " · ID " + names, types, new Dictionary<string, double>(),
                    first.Layer, group.Sum(w => w.State.OwnedCount), "");
                new WindowInteropHelper(window).Owner = app.MainWindowHandle;
                if (window.ShowDialog() != true || window.Current == null) return Result.Cancelled;
                positions += window.Current.Count * group.Count();
                if (positions > VerticalLayout.Limit)
                    return Explain("Во всех группах более 3 000 позиций. Сократите выбор. Ни одна стена не изменена.");
                foreach (var wall in group)
                {
                    try { wall.Host.CheckReturns(window.Current); }
                    catch (ArgumentException ex) { return Explain("Стена " + wall.Row.Id + ". " + ex.Message); }
                    changes.Add(new RebarWriter.VerticalChange(wall.Host, wall.State, window.Current, window.GroupWallRows));
                }
                summaries.Add("Группа " + group.Key + " · ID " + names + " · позиций на стену " + window.Current.Count);
            }

            int added = changes.Sum(c => c.Added), removed = changes.Sum(c => c.Remove.Count), kept = changes.Sum(c => c.Kept.Count);
            if (added + removed == 0)
            {
                TaskDialog.Show("TrueBIM · КР", "Изменений нет. Сохранено элементов арматуры — " + kept + ".");
                return Result.Succeeded;
            }
            var skipped = all.Where(w => !w.Row.Included).Select(w => w.Row.Id).ToArray();
            string shapeCheck = RebarWriter.CheckVerticalShapes(doc, changes.ToArray());
            using (var ask = new TaskDialog("TrueBIM · КР · Стены"))
            {
                ask.MainInstruction = "Записать все группы одной операцией?";
                ask.MainContent = string.Format("Стен {0}, групп {1}, позиций {2}.\nЭлементов Revit создать {3}, удалить {4}, сохранить {5}.\n\n",
                    changes.Count, summaries.Count, positions, added, removed, kept) +
                    string.Join("\n", summaries) + (skipped.Length > 0 ? "\nИсключены ID " + string.Join(", ", skipped) : "") +
                    shapeCheck + "\n\nПроверьте анкеровку, выпуски и проектные параметры. При ошибке откатятся все группы.";
                ask.CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.Cancel;
                ask.DefaultButton = TaskDialogResult.Cancel;
                if (ask.Show() != TaskDialogResult.Yes) return Result.Cancelled;
            }
            RebarWriter.ApplyVertical(doc, changes.ToArray());
            Log.Write(operation, string.Format("wall groups={0} hosts={1} positions={2} created={3} removed={4} kept={5}",
                summaries.Count, changes.Count, positions, added, removed, kept));
            TaskDialog.Show("TrueBIM · КР", string.Format("Стен {0}, позиций {1}, элементов Revit {2}. Для отмены используйте один шаг Undo.",
                changes.Count, positions, kept + added));
            return Result.Succeeded;
        }
    }
}
