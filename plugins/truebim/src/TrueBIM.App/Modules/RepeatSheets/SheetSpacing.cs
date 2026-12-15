using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.RepeatSheets;

internal static class SheetSpacing
{
    private const double Mm = 1.0 / 304.8;
    // The Revit schedule bounding box includes 1/12 inch outside the grid.
    private const double Border = 1.0 / 144;

    public static void Arrange(ViewSheet sheet)
    {
        Document doc = sheet.Document;
        doc.Regenerate();
        var items = SheetLayout.Items(sheet);
        var schedules = items.OfType<ScheduleSheetInstance>().Where(s => !s.IsTitleblockRevisionSchedule).ToList();
        if (schedules.Count == 0) return;
#if REVIT2022_OR_GREATER
        foreach (var group in schedules.GroupBy(s => s.ScheduleId))
        {
            var pair = group.OrderBy(s => s.SegmentIndex).ToList();
            if (pair.Count != 2 || pair[0].SegmentIndex != 0 || pair[1].SegmentIndex != 1) continue;
            if (Math.Abs(pair[0].Point.Y - pair[1].Point.Y) > 2 * Mm) continue;
            var schedule = (ViewSchedule)doc.GetElement(group.Key);
            double Height(ScheduleSheetInstance s)
            {
                var bounds = s.get_BoundingBox(sheet);
                return bounds.Max.Y - bounds.Min.Y;
            }
            // A longer list may leave almost all rows in the last segment.
            double excess = Height(pair[1]) - Height(pair[0]);
            if (excess > 12 * Mm && schedule.GetSegmentCount() == 2)
                schedule.SetSegmentHeight(0, schedule.GetSegmentHeight(0) + excess / 2);
        }
        doc.Regenerate();
#endif
        var blocks = items.Where(e => e is TextNote || e is ScheduleSheetInstance { IsTitleblockRevisionSchedule: false } ||
            e is Viewport vp && doc.GetElement(vp.ViewId) is View { ViewType: ViewType.Legend })
            .Select(e => new Block(sheet, e)).OrderByDescending(b => b.Top).ToList();
        var placed = new List<Block>();
        var frame = SheetLayout.TitleBlocks(items).FirstOrDefault();
        foreach (var block in blocks)
        {
            double top = block.Top;
            foreach (var above in placed)
            {
                if (!above.Spans(block)) continue;
                if (block.Element is not ScheduleSheetInstance && above.Element is not ScheduleSheetInstance && !above.Moved) continue;
                double gap = above.Element is ScheduleSheetInstance && block.Element is ScheduleSheetInstance ? 0 : Mm;
                top = Math.Min(top, above.Bottom - gap);
            }
            if (block.Top - top > 0.1 * Mm) block.Move(top - block.Top);
            if (frame != null && block.Moved)
            {
                var origin = frame.GetTransform().Origin;
                if (block.Bottom < sheet.Outline.Min.V ||
                    block.Bottom < origin.Y + 55 * Mm && block.Right > origin.X - 185 * Mm)
                    throw new InvalidOperationException("После пересчёта таблиц не хватает места над штампом. Выберите более крупный образец или измените состав листа.");
            }
            placed.Add(block);
        }
    }

    private sealed class Block
    {
        public Element Element { get; }
        public double Left { get; }
        public double Right { get; }
        public double Top { get; }
        public double Bottom { get; private set; }
        public bool Moved { get; private set; }

        public Block(ViewSheet sheet, Element element)
        {
            Element = element;
            var box = element.get_BoundingBox(sheet);
            var border = element is ScheduleSheetInstance ? Border : 0;
            var outline = (element as Viewport)?.GetBoxOutline();
            Left = outline?.MinimumPoint.X ?? box.Min.X + border;
            Right = outline?.MaximumPoint.X ?? box.Max.X - border;
            Top = box.Max.Y - border;
            Bottom = box.Min.Y + border;
        }

        public bool Spans(Block other) => Math.Min(Right, other.Right) - Math.Max(Left, other.Left) > Mm;

        public void Move(double amount)
        {
            ElementTransformUtils.MoveElement(Element.Document, Element.Id, new XYZ(0, amount, 0));
            Bottom += amount;
            Moved = true;
        }
    }
}
