using System;
using System.Collections.Generic;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NativeBar = Autodesk.Revit.DB.Structure.Rebar;
using SystemBar = Autodesk.Revit.DB.Structure.RebarInSystem;

namespace TrueBIM.Structures.Revit.Team
{
    [Transaction(TransactionMode.Manual)]
    public sealed class Rebar3DCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                var ui = data.Application.ActiveUIDocument;
                var view = ui == null ? null : ui.ActiveView as View3D;
                if (view == null || view.IsTemplate || view.Document.IsFamilyDocument)
                    return Explain("Откройте 3D-вид проекта, на котором видна арматура.");
                var doc = view.Document;
                if (doc.IsReadOnly || doc.IsModifiable || AtomicUpdate.IsPending)
                    return Explain("Проект недоступен для записи. Завершите текущую команду.");

                var selected = ui.Selection.GetElementIds();
                var rods = new List<NativeBar>();
                var systems = new List<SystemBar>();
                Collect(view, selected, rods, systems);
                int count = rods.Count + systems.Count;
                if (count == 0) return Explain(selected.Count > 0
                    ? "Среди выбранных элементов нет стержней активного вида. Снимите выделение или выберите арматуру."
                    : "Стержни на виде не найдены. Проверьте видимость категории и фильтры.");

                TaskDialogResult choice;
                using (var dialog = new TaskDialog("TrueBIM · КР • Арматура 3D"))
                {
                    dialog.MainInstruction = "Отображение арматуры на виде «" + view.Name + "»";
                    dialog.MainContent = (selected.Count == 0 ? "Арматура вида" : "Выбранная арматура") + " · " + count +
                        " элементов.\n\nУровень детализации меняется для всего вида, включая другие категории. " +
                        "Режим видимости сквозь бетон применяется только к указанной арматуре. Шаблон вида сохраняется.";
                    dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Объёмная арматура", "Высокая детализация всего вида");
                    dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Арматура линиями", "Средняя детализация всего вида");
                    dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink3, "Показывать сквозь бетон", "Не менять детализацию");
                    dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink4, "Скрывать за бетоном", "Не менять детализацию");
                    dialog.CommonButtons = TaskDialogCommonButtons.Cancel;
                    dialog.DefaultButton = TaskDialogResult.Cancel;
                    choice = dialog.Show();
                }
                if (choice == TaskDialogResult.Cancel || choice == TaskDialogResult.Close) return Result.Cancelled;
                bool detail = choice == TaskDialogResult.CommandLink1 || choice == TaskDialogResult.CommandLink2;
                var target = choice == TaskDialogResult.CommandLink1 ? ViewDetailLevel.Fine : ViewDetailLevel.Medium;
                bool through = choice == TaskDialogResult.CommandLink3;
                if (!detail && !through && choice != TaskDialogResult.CommandLink4) return Result.Cancelled;
                if (detail)
                {
                    if (!view.HasDetailLevel()) return Explain("Этот вид не поддерживает уровни детализации.");
                    if (view.DetailLevel == target) return Explain("На виде уже задан выбранный уровень детализации.");
                    var parameter = view.get_Parameter(BuiltInParameter.VIEW_DETAIL_LEVEL);
                    if (!view.CanModifyDetailLevel() || parameter == null || parameter.IsReadOnly)
                        return Explain("Детализация вида недоступна для изменения. Проверьте шаблон вида.");
                }
                int changed = 0;
                using (var transaction = new Transaction(doc, "TrueBIM · КР — отображение арматуры в 3D"))
                {
                    if (transaction.Start() != TransactionStatus.Started)
                        throw new InvalidOperationException("Revit не начал изменение вида.");
                    changed = Apply(view, rods, systems, choice);
                    if (changed == 0)
                    {
                        transaction.RollBack();
                        return Explain("Арматура уже отображается выбранным способом.");
                    }
                    if (transaction.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit не подтвердил изменение вида.");
                }
                Log.Write("rebar-3d", "choice=" + choice + " modified=" + changed);
                return Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
            catch (Exception ex)
            {
                Log.Error("rebar-3d", ex);
                message = "Ошибка при изменении вида. Проверьте доступ к элементам и настройки шаблона. " + ex.Message;
                return Result.Failed;
            }
        }

        internal static void Collect(View3D view, ICollection<ElementId> selected,
            List<NativeBar> rods, List<SystemBar> systems)
        {
            // Apply the native quick filter before expanding any unselected rebar.
            using (var collector = new FilteredElementCollector(view.Document, view.Id))
            using (var filter = selected.Count == 0 ? null : new ElementIdSetFilter(selected))
            {
                if (filter != null) collector.WherePasses(filter);
                foreach (var element in collector.OfCategory(BuiltInCategory.OST_Rebar).WhereElementIsNotElementType())
                {
                    var rod = element as NativeBar;
                    var system = element as SystemBar;
                    if (rod != null) rods.Add(rod);
                    if (system != null) systems.Add(system);
                }
            }
        }

        // The caller owns the transaction. Unrecognized or cancelled actions never modify a view.
        internal static int Apply(View3D view, List<NativeBar> rods, List<SystemBar> systems, TaskDialogResult choice)
        {
            if (rods.Count + systems.Count == 0) return 0;
            if (choice == TaskDialogResult.CommandLink1 || choice == TaskDialogResult.CommandLink2)
            {
                var target = choice == TaskDialogResult.CommandLink1 ? ViewDetailLevel.Fine : ViewDetailLevel.Medium;
                if (view.DetailLevel == target) return 0;
                view.DetailLevel = target;
                if (view.DetailLevel != target) throw new InvalidOperationException("Проверьте шаблон вида.");
                return 1;
            }
            bool through = choice == TaskDialogResult.CommandLink3;
            if (!through && choice != TaskDialogResult.CommandLink4) return 0;
            int changed = 0;
            foreach (var rod in rods)
            {
                if (rod.IsUnobscuredInView(view) == through) continue;
                rod.SetUnobscuredInView(view, through);
                changed++;
            }
            foreach (var bar in systems)
            {
                if (bar.IsUnobscuredInView(view) == through) continue;
                bar.SetUnobscuredInView(view, through);
                changed++;
            }
            return changed;
        }

        private static Result Explain(string text)
        {
            TaskDialog.Show("TrueBIM · КР • Арматура 3D", text);
            return Result.Cancelled;
        }
    }
}
