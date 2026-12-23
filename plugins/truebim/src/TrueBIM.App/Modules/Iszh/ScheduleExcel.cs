using System.IO;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Win32;

namespace TrueBIM.App.Modules.Iszh;

internal static class ScheduleExcel
{
    private const string Title = "Экспорт в Excel";

    public static Result Run(UIDocument ui, IntPtr owner)
    {
        if (ui.ActiveView is not ViewSchedule schedule || schedule.IsTemplate || schedule.IsTitleblockRevisionSchedule)
            return IszhAction.Explain(Title, "Откройте нужную спецификацию в отдельной вкладке и повторите команду.");
        var save = new SaveFileDialog
        {
            Title = "Сохранить отображаемые значения спецификации",
            FileName = string.Join("_", schedule.Name.Split(Path.GetInvalidFileNameChars())),
            Filter = "Книга Excel (*.xlsx)|*.xlsx", DefaultExt = ".xlsx", OverwritePrompt = true
        };
        if (save.ShowDialog() != true) return Result.Cancelled;
        int count = 0;
        if (!WorkProgress.Run(owner, Title, report =>
        {
            var rows = Read(schedule, report);
            count = rows.Count;
            OutputFile.Save(save.FileName, stream => ScheduleBook.Write(stream, rows, report));
        })) return Result.Cancelled;
        TaskDialog.Show(Title, $"Сохранено строк с заголовками: {count}. Значения записаны текстом.\n{save.FileName}");
        return Result.Succeeded;
    }

    internal static List<string[]> Read(ViewSchedule schedule, Action<string> report)
    {
        var rows = new List<string[]>();
        using var table = schedule.GetTableData();
        foreach (var section in new[] { SectionType.Header, SectionType.Body })
        {
            using var data = table.GetSectionData(section);
            if (data.HideSection || data.NumberOfColumns == 0) continue;
            for (int i = 0; i < data.NumberOfRows; i++)
            {
                report($"Чтение спецификации · {i + 1} из {data.NumberOfRows}");
                var cells = new string[data.NumberOfColumns];
                for (int j = 0; j < cells.Length; j++)
                    cells[j] = schedule.GetCellText(section, i + data.FirstRowNumber, j + data.FirstColumnNumber);
                rows.Add(cells);
            }
        }
        return rows;
    }
}
