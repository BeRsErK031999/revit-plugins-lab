using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.UI;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace TrueBIM.Structures.Revit.Vertical
{
    internal static partial class VerticalCommands
    {
        static TaskDialogResult ReviewConflict(UIDocument ui, IList<VerticalHost> group, string[] reasons, bool mayPick)
        {
            var ids = new HashSet<ElementId>();
            var lines = new List<string>();
            for (int i = 0; i < group.Count; i++)
            {
                if (string.IsNullOrEmpty(reasons[i])) continue;
                var host = group[i].Element;
                using (var data = RebarHostData.GetRebarHostData(host))
                {
                    var items = data == null ? new List<ElementId>() : data.GetRebarsInHost().Select(b => b.Id).ToList();
                    if (items.Count == 0) items.Add(host.Id);
                    foreach (var id in items) ids.Add(id);
                    lines.Add("Основание " + host.Id.NumericValue() + " · " + reasons[i] + "\nID на основании — " +
                        string.Join(", ", items.Take(30).Select(e => e.NumericValue())) +
                        (items.Count > 30 ? " … Всего " + items.Count : ""));
                }
            }
            using (var dialog = new TaskDialog("TrueBIM · КР · Защита модели"))
            {
                dialog.MainInstruction = "Запись заблокирована. Проверьте существующую арматуру.";
                dialog.MainContent = string.Join("\n", lines.Take(3)) +
                    "\n\nСписок включает арматуру затронутых оснований. Ручные изменения сохраняются. " +
                    "Просмотр схемы не меняет модель.";
                if (lines.Count > 3) dialog.ExpandedContent = string.Join("\n", lines.Skip(3));
                dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Открыть только для просмотра");
                dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Выделить в Revit (" + ids.Count + ")");
                if (mayPick) dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink3, "Выбрать другое основание");
                dialog.CommonButtons = TaskDialogCommonButtons.Cancel;
                var result = dialog.Show();
                if (result == TaskDialogResult.CommandLink2) ui.Selection.SetElementIds(ids.ToList());
                return result;
            }
        }
    }
}
