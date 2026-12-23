#nullable disable
#if REVIT2022_OR_GREATER && NET48
using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

using TrueBIM.App.Modules.ScheduleLists;

namespace TrueBIM.App.Commands
{
    public sealed class ScheduleListsAvailability : IExternalCommandAvailability
    {
        public bool IsCommandAvailable(UIApplication app, CategorySet selectedCategories)
        {
            var ui = app?.ActiveUIDocument;
            return ui != null && ui.ActiveView is ViewSchedule;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class ScheduleListsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                var view = data.Application.ActiveUIDocument?.ActiveView as ViewSchedule;
                if (view == null) return Result.Cancelled;
                var table = new ScheduleTable(view);
                var dialog = new ListWindow(table, Preferences.Load(Preferences.FileName));
                new System.Windows.Interop.WindowInteropHelper(dialog) { Owner = data.Application.MainWindowHandle };
                if (dialog.ShowDialog() != true) return Result.Cancelled;
                table.Apply(dialog.Target, dialog.Rows, dialog.Current);
                try { dialog.Options.Save(Preferences.FileName); }
                catch (Exception ex)
                {
                    TaskDialog.Show("Перечень значений", "Перечень записан. Не удалось сохранить настройки на компьютере.\n" + ex.Message);
                }
                return Result.Succeeded;
            }
            catch (System.InvalidOperationException ex)
            {
                TaskDialog.Show("Перечень значений", ex.Message);
                return Result.Cancelled;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }
    }
}
#endif
