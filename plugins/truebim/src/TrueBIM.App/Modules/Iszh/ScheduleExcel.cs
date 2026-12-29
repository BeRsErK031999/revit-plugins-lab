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
        IszhAction.Log($"{Title} · чтение спецификации {schedule.Id}");
        int count = 0;
        if (!WorkProgress.Run(owner, Title, report =>
        {
            var grid = Read(schedule, report);
            count = grid.Rows.Count;
            IszhAction.Log($"{Title} · запись XLSX, строк {count}, объединений {grid.Spans.Count}");
            OutputFile.Save(save.FileName, stream => ScheduleBook.Write(stream, grid, report));
        })) return Result.Cancelled;
        TaskDialog.Show(Title, $"Сохранено строк с заголовками: {count}. Значения записаны текстом.\n{save.FileName}");
        return Result.Succeeded;
    }

    internal static ScheduleGrid Read(ViewSchedule schedule, Action<string> report)
    {
        var sections = new List<ScheduleSection>();
        using var table = schedule.GetTableData();
        foreach (var section in new[] { SectionType.Header, SectionType.Body })
        {
            using var data = table.GetSectionData(section);
            if (data.HideSection || data.NumberOfColumns == 0 || data.NumberOfRows == 0) continue;
            int x = data.FirstColumnNumber, y = data.FirstRowNumber;
            var part = new ScheduleSection(Enumerable.Range(x, data.NumberOfColumns).Select(data.GetColumnWidth).ToArray());
            sections.Add(part);
            for (int i = 0; i < data.NumberOfRows; i++)
            {
                report($"Чтение спецификации · {i + 1} из {data.NumberOfRows}");
                var cells = new List<ScheduleSection.Cell>();
                for (int j = 0; j < data.NumberOfColumns; j++)
                {
                    using var area = data.GetMergedCell(y + i, x + j);
                    // Revit may repeat the text of a vertical merge in a covered cell.
                    string value = schedule.GetCellText(section, y + i, x + j);
                    if (area.Top != y + i || area.Left != x + j)
                    {
                        if (!string.IsNullOrEmpty(value) && value != schedule.GetCellText(section, area.Top, area.Left))
                            throw new InvalidDataException("В объединённых ячейках спецификации обнаружены разные значения.");
                        continue;
                    }
                    cells.Add(new(j, area.Right - x, area.Bottom - y, value));
                }
                part.AddRow(cells);
            }
        }
        return ScheduleSection.Combine(sections);
    }
}
