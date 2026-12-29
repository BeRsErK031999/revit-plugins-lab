using TrueBIM.App.Modules.SheetNumbering.Models;

namespace TrueBIM.App.Modules.SheetNumbering.Services;

public sealed class DuplicateSheetNumberDetector : IDuplicateSheetNumberDetector
{
    private static readonly StringComparer SheetNumberComparer = StringComparer.OrdinalIgnoreCase;

    public IReadOnlyList<DuplicateSheetNumberIssue> Detect(
        IReadOnlyList<SheetNumberPreview> previews,
        IReadOnlyList<SheetInfo> existingSheets)
    {
        Guard.NotNull(previews, nameof(previews));
        Guard.NotNull(existingSheets, nameof(existingSheets));

        List<DuplicateSheetNumberIssue> issues = new();
        issues.AddRange(DetectPreviewDuplicates(previews));
        issues.AddRange(DetectExistingDocumentDuplicates(previews, existingSheets));
        return issues;
    }

    private static IEnumerable<DuplicateSheetNumberIssue> DetectPreviewDuplicates(
        IReadOnlyList<SheetNumberPreview> previews)
    {
        return previews
            .GroupBy(preview => preview.PreviewNumber, SheetNumberComparer)
            .Where(group => group.Count() > 1)
            .Select(group => new DuplicateSheetNumberIssue(
                group.First().PreviewNumber,
                DuplicateSheetNumberIssueKind.Preview,
                group.Select(preview => preview.Sheet).ToList()));
    }

    private static IEnumerable<DuplicateSheetNumberIssue> DetectExistingDocumentDuplicates(
        IReadOnlyList<SheetNumberPreview> previews,
        IReadOnlyList<SheetInfo> existingSheets)
    {
        // The preview already checks the final numbers of every participating sheet,
        // including unchanged rows. Only sheets outside it keep a separate reservation.
        HashSet<long> previewSheetIds = new(previews.Select(preview => preview.Sheet.ElementId));
        Dictionary<string, IReadOnlyList<SheetInfo>> existingByNumber = existingSheets
            .Where(sheet => !previewSheetIds.Contains(sheet.ElementId))
            .GroupBy(sheet => sheet.CurrentNumber, SheetNumberComparer)
            .ToDictionary(
                group => group.First().CurrentNumber,
                group => (IReadOnlyList<SheetInfo>)group.ToList(),
                SheetNumberComparer);

        foreach (IGrouping<string, SheetNumberPreview> previewGroup in previews.GroupBy(
            preview => preview.PreviewNumber,
            SheetNumberComparer))
        {
            if (!existingByNumber.TryGetValue(previewGroup.First().PreviewNumber, out IReadOnlyList<SheetInfo>? matches))
            {
                continue;
            }

            List<SheetInfo> conflictingSheets = previewGroup
                .Select(preview => preview.Sheet)
                .Concat(matches)
                .ToList();

            yield return new DuplicateSheetNumberIssue(
                previewGroup.First().PreviewNumber,
                DuplicateSheetNumberIssueKind.ExistingDocument,
                conflictingSheets);
        }
    }
}
