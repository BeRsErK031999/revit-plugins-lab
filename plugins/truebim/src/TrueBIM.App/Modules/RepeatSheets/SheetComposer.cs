using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.RepeatSheets;

internal sealed class SheetComposer
{
    private readonly SheetCatalog catalog;
    private readonly SheetLayout layout;
    private readonly Document doc;
    private readonly List<string> messages = new();

    public SheetComposer(SheetCatalog catalog, SheetLayout layout)
    {
        this.catalog = catalog;
        this.layout = layout;
        doc = layout.Source.Document;
    }

    public int Completed { get; private set; }
    public string Report => string.Join(Environment.NewLine, messages);

    public void Apply(IEnumerable<SheetTarget> targets, Action<string>? progress = null)
    {
        using var group = new TransactionGroup(doc, "Листы по образцу");
        group.Start();
        foreach (var target in targets.Where(t => t.Selected))
        {
            progress?.Invoke(target.Mark);
            using var transaction = new Transaction(doc, "Лист " + target.Mark);
            var failures = new SheetFailures();
            var warnings = new List<string>();
            try
            {
                if (!target.CanSelect || target.Existing?.Id == layout.Source.Id)
                    throw new InvalidOperationException(target.CanSelect ? "Это образец." : target.Problem);
                transaction.Start();
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetClearAfterRollback(true).SetFailuresPreprocessor(failures));
                Compose(target, warnings);
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit отменил изменение листа. " + failures.Message);
                Completed++;
                if (failures.Message.Length > 0) warnings.Add(failures.Message);
                messages.Add($"{target.Mark} · лист {target.Number} · {(target.Existing == null ? "создан" : "обновлён")}  " +
                             string.Join(" ", warnings));
            }
            catch (Exception ex)
            {
                if (transaction.GetStatus() == TransactionStatus.Started) transaction.RollBack();
                messages.Add($"{target.Mark} · пропущен. {ex.Message}");
            }
        }
        progress?.Invoke("");
        if (Completed == 0) group.RollBack();
        else if (group.Assimilate() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit отменил создание листов.");
    }

    private void Compose(SheetTarget target, List<string> warnings)
    {
        if (layout.PlaceViews)
        {
            if (layout.Problem.Length > 0) throw new InvalidOperationException(layout.Problem);
            if (!layout.CreateMissing && target.Views.Any(v => v == null))
                throw new InvalidOperationException(target.ViewStatus);
        }
        var sheet = target.Existing ?? ViewSheet.Create(doc, ElementId.InvalidElementId);
        if (target.Existing == null)
        {
            sheet.SheetNumber = target.Number;
            sheet.Name = SheetRules.SheetName(layout.Source.Name, layout.Sample.Mark, target.Mark);
        }
        foreach (var field in layout.Fields.Where(f => f.Selected)) field.Apply(sheet, target.Mark);

        var items = SheetLayout.Items(sheet);
        var frames = SheetLayout.TitleBlocks(items);
        var delta = XYZ.Zero;
        if (frames.Count == 0)
        {
            if (layout.Frames.Count == 0) throw new InvalidOperationException("На образце нет основной надписи.");
            Copy(sheet, layout.Frames.Select(f => f.Id).ToList(), delta);
        }
        else if (frames.Count == 1 && layout.Frames.Count == 1)
            delta = frames[0].GetTransform().Origin - layout.Frames[0].GetTransform().Origin;
        else throw new InvalidOperationException("Проверьте количество основных надписей на листах.");

        if (layout.CopyNotes && layout.Notes.Count > 0)
        {
            if (SheetLayout.Annotations(items).Count == 0) Copy(sheet, layout.Notes, delta);
            else warnings.Add("Сохранены имеющиеся примечания и графика листа.");
        }
        var ports = items.OfType<Viewport>().ToList();
        if (layout.PlaceViews)
        {
            var sections = new List<ViewSection>();
            for (int i = 0; i < 3; i++)
            {
                var samplePort = layout.Sections[i];
                var reference = (ViewSection)doc.GetElement(samplePort.ViewId);
                var view = target.Views[i] ?? CreateSection(target, reference, i, ports);
                if (layout.StyleViews || target.Views[i] == null) ApplyStyle(reference, view, target.Mark);
                sections.Add(view);
            }
            for (int i = 0; i < sections.Count; i++)
            {
                if (target.Views[i] == null) SheetSections.CheckVisibility(target.Host, sections, i, warnings);
                PlaceView(sheet, ports, layout.Sections[i], sections[i], delta, layout.StyleViews);
            }
        }
        foreach (var part in layout.Parts.Where(p => p.Selected))
        {
            if (part.Element is Viewport legend)
                PlaceView(sheet, ports, legend, (View)doc.GetElement(legend.ViewId), delta, false);
            if (part.Element is ViewSchedule table)
                PlaceSchedule(sheet, table, target.Mark, delta, warnings);
        }
        if (target.Existing == null) SheetSpacing.Arrange(sheet);
    }

    private void Copy(ViewSheet sheet, List<ElementId> ids, XYZ offset)
    {
        using var options = new CopyPasteOptions();
        ElementTransformUtils.CopyElements(layout.Source, ids, sheet, Transform.CreateTranslation(offset), options);
    }

    private ViewSection CreateSection(SheetTarget target, ViewSection reference, int index, List<Viewport> ports)
    {
        var name = SheetRules.ViewName(target.Mark, index);
        if (catalog.Views[name].Any()) throw new InvalidOperationException($"Вид «{name}» занят или имеет другой тип.");
        if (ports.Any(p => doc.GetElement(p.ViewId) is ViewSection v && !target.Views.Any(t => t?.Id == v.Id)))
            throw new InvalidOperationException($"На листе есть разрез с другим именем. Уточните «{name}».");
        return SheetSections.Create(target.Host, name, reference, index);
    }

    private void ApplyStyle(ViewSection source, ViewSection view, string mark)
    {
        if (view.ViewTemplateId != source.ViewTemplateId) view.ViewTemplateId = source.ViewTemplateId;
        if (view.Scale != source.Scale) view.Scale = source.Scale;
        var title = source.get_Parameter(BuiltInParameter.VIEW_DESCRIPTION)?.AsString();
        var field = view.get_Parameter(BuiltInParameter.VIEW_DESCRIPTION);
        if (!string.IsNullOrEmpty(title) && field is { IsReadOnly: false } && string.IsNullOrWhiteSpace(field.AsString()))
            field.Set(SheetRules.Rename(title!, layout.Sample.Mark, mark));
    }

    private void PlaceView(ViewSheet sheet, List<Viewport> ports, Viewport sample, View view, XYZ delta, bool style)
    {
        var port = ports.FirstOrDefault(p => p.ViewId == view.Id);
        if (port != null)
        {
            if (style && port.GetTypeId() != sample.GetTypeId()) port.ChangeTypeId(sample.GetTypeId());
            return;
        }
        if (!Viewport.CanAddViewToSheet(doc, sheet.Id, view.Id))
            throw new InvalidOperationException($"Нельзя разместить «{view.Name}». Проверьте другой лист.");
        var point = sample.GetBoxCenter() + delta;
        port = Viewport.Create(doc, sheet.Id, view.Id, point);
        if (port.GetTypeId() != sample.GetTypeId()) port.ChangeTypeId(sample.GetTypeId());
        port.Rotation = sample.Rotation;
        if (view is ViewSection)
        {
            string? number = sample.get_Parameter(BuiltInParameter.VIEWPORT_DETAIL_NUMBER)?.AsString();
            if (!string.IsNullOrEmpty(number))
                port.get_Parameter(BuiltInParameter.VIEWPORT_DETAIL_NUMBER).Set(number);
        }
#if REVIT2022_OR_GREATER
        port.LabelLineLength = sample.LabelLineLength;
#endif
        port.SetBoxCenter(point);
#if REVIT2022_OR_GREATER
        var sourceCorner = sample.GetBoxOutline().MinimumPoint;
        var targetCorner = port.GetBoxOutline().MinimumPoint;
        var offset = sourceCorner + delta - targetCorner;
        port.LabelOffset = sample.LabelOffset + new XYZ(offset.X, offset.Y, 0);
#endif
    }

    private void PlaceSchedule(ViewSheet sheet, ViewSchedule source, string mark, XYZ delta, List<string> warnings)
    {
        string name = SheetRules.Rename(source.Name, layout.Sample.Mark, mark);
        if (name == source.Name) name += " " + mark;
        var found = catalog.Views[name].ToList();
        if (found.Count > 1 || found.Any(v => v is not ViewSchedule))
            throw new InvalidOperationException($"Имя таблицы «{name}» занято.");
        var schedule = found.OfType<ViewSchedule>().SingleOrDefault();
        if (schedule == null)
        {
            schedule = (ViewSchedule)doc.GetElement(source.Duplicate(ViewDuplicateOption.Duplicate));
            schedule.Name = name;
        }
        var placed = catalog.Tables[schedule.Id].ToList();
        if (placed.Any(p => p.OwnerViewId != sheet.Id))
            throw new InvalidOperationException($"«{name}» уже размещена на другом листе.");
        var definition = schedule.Definition;
        var filters = definition.GetFilters();
        bool matched = false;
        for (int i = 0; i < filters.Count; i++)
        {
            var filter = filters[i];
            var field = definition.GetField(filter.FieldId);
            if (!SheetRules.Field(field.GetName()).Equals(SheetRules.MarkField, StringComparison.OrdinalIgnoreCase)) continue;
            matched = true;
            if (filter.FilterType != ScheduleFilterType.Equal || !filter.IsStringValue || filter.GetStringValue() != mark)
                definition.SetFilter(i, new ScheduleFilter(filter.FieldId, ScheduleFilterType.Equal, mark));
            var check = definition.GetFilter(i);
            if (check.FilterType != ScheduleFilterType.Equal || !check.IsStringValue || check.GetStringValue() != mark)
                throw new InvalidOperationException($"Проверьте шаблон и фильтр «{name}».");
        }
        if (!matched) throw new InvalidOperationException($"Нет фильтра «{SheetRules.MarkField}» в «{name}».");
        UpdateHeader(schedule, mark);
        doc.Regenerate();
        if (schedule.GetTableData().GetSectionData(SectionType.Body).NumberOfRows == 0)
            warnings.Add($"Проверьте пустую таблицу «{name}».");
        foreach (var instance in catalog.Tables[source.Id].Where(t => t.OwnerViewId == layout.Source.Id))
        {
#if REVIT2022_OR_GREATER
            int segment = instance.SegmentIndex;
            if (placed.Any(t => t.SegmentIndex == segment)) continue;
            if (segment >= 0)
            {
                if (segment >= schedule.GetSegmentCount())
                    throw new InvalidOperationException($"Проверьте деление таблицы «{name}» на части.");
                ScheduleSheetInstance.Create(doc, sheet.Id, schedule.Id, instance.Point + delta, segment);
                continue;
            }
#else
            if (placed.Count != 0) continue;
#endif
            ScheduleSheetInstance.Create(doc, sheet.Id, schedule.Id, instance.Point + delta);
        }
    }

    private void UpdateHeader(ViewSchedule schedule, string mark)
    {
        var header = schedule.GetTableData().GetSectionData(SectionType.Header);
        for (int row = header.FirstRowNumber; row <= header.LastRowNumber; row++)
        for (int column = header.FirstColumnNumber; column <= header.LastColumnNumber; column++)
        {
            if (header.GetCellType(row, column) != CellType.Text) continue;
            using var merged = header.GetMergedCell(row, column);
            if (merged.Top != row || merged.Left != column) continue;
            string text = schedule.GetCellText(SectionType.Header, row, column);
            string replacement = SheetRules.Rename(text, layout.Sample.Mark, mark);
            if (text != replacement) header.SetCellText(row, column, replacement);
        }
    }

    private sealed class SheetFailures : IFailuresPreprocessor
    {
        public string Message { get; private set; } = "";

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            var failures = accessor.GetFailureMessages();
            Message = string.Join(" ", failures.Select(f => f.GetDescriptionText()).Distinct());
            if (failures.Any(f => f.GetSeverity() != FailureSeverity.Warning))
                return FailureProcessingResult.ProceedWithRollBack;
            accessor.DeleteAllWarnings();
            return FailureProcessingResult.Continue;
        }
    }
}
