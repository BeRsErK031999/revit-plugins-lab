using System.IO;

namespace TrueBIM.App.Modules.Iszh;

// Revit indexes the title and the schedule body independently. Their physical
// column boundaries, unlike their column numbers, share one coordinate system.
internal sealed class ScheduleSection(double[] widths)
{
    internal readonly record struct Cell(int Column, int Right, int Bottom, string Text);
    private readonly List<List<Cell>> rows = [];
    private readonly double[] edges = Boundaries(widths);

    private static double[] Boundaries(double[] widths)
    {
        var ends = new double[widths.Length + 1];
        for (int i = 0; i < widths.Length; i++)
        {
            if (!(widths[i] > 0)) throw new InvalidDataException("Проверьте ширину столбцов спецификации.");
            ends[i + 1] = ends[i] + widths[i];
        }
        // Ignore roundoff in the two independent sums of widths.
        for (int i = 1; i < ends.Length; i++)
            ends[i] = Math.Round(ends[i] / ends[widths.Length], 8);
        return ends;
    }

    public void AddRow(List<Cell> row) => rows.Add(row);

    internal static ScheduleGrid Combine(List<ScheduleSection> parts)
    {
        var lines = new SortedSet<double> { 0, 1 };
        foreach (var part in parts)
            foreach (var row in part.rows)
                foreach (var cell in row)
                {
                    lines.Add(part.edges[cell.Column]);
                    lines.Add(part.edges[cell.Right + 1]);
                }

        var columns = lines.Select((x, i) => (x, i)).ToDictionary(pair => pair.x, pair => pair.i);
        if (columns.Count > 16385) throw new InvalidDataException("Таблица превышает размер листа Excel.");
        var result = new List<string[]>();
        var spans = new List<ScheduleSpan>();
        foreach (var part in parts)
        {
            int offset = result.Count;
            foreach (var cells in part.rows)
            {
                var values = new string[columns.Count - 1];
                foreach (var cell in cells)
                {
                    int left = columns[part.edges[cell.Column]];
                    int right = columns[part.edges[cell.Right + 1]] - 1;
                    int bottom = offset + cell.Bottom;
                    if (left > right || bottom < result.Count || cell.Bottom >= part.rows.Count)
                        throw new InvalidDataException("Не удалось сопоставить границы ячеек спецификации.");
                    values[left] = cell.Text;
                    if (left != right || bottom != result.Count)
                        spans.Add(new(left, result.Count, right, bottom));
                }
                result.Add(values);
            }
        }
        return new ScheduleGrid(result, spans);
    }
}

internal readonly record struct ScheduleSpan(int Left, int Top, int Right, int Bottom);
internal sealed record ScheduleGrid(IReadOnlyList<string[]> Rows, IReadOnlyList<ScheduleSpan> Spans);
