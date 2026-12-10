using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.Print.Models;
using TrueBIM.App.Modules.Print.Services;
using TrueBIM.App.Modules.Print.UI;
using TrueBIM.App.Services.Logging;
using TrueBIM.App.UI;

namespace TrueBIM.App.Commands;

internal static partial class TrueBimCommandActions
{
    public static void OpenPrint(ExternalCommandData commandData, System.Windows.Window? owner, ITrueBimLogger logger)
    {
        OpenPrintWindow(commandData, owner, logger);
    }

    public static void OpenPrintPdf(ExternalCommandData commandData, System.Windows.Window? owner, ITrueBimLogger logger)
    {
        OpenPrintWindow(commandData, owner, logger);
    }

    public static void OpenPrintDwg(ExternalCommandData commandData, System.Windows.Window? owner, ITrueBimLogger logger)
    {
        OpenPrintWindow(commandData, owner, logger);
    }

    private static void OpenPrintWindow(
        ExternalCommandData commandData,
        System.Windows.Window? owner,
        ITrueBimLogger logger)
    {
        try
        {
            const string windowKey = "truebim.print";
            const string windowTitle = "Печать";
            if (ModelessWindowService.Activate(windowKey, logger))
            {
                return;
            }

            logger.Info($"Opening Print module: {windowTitle}.");

            Document? activeDocument = commandData.Application.ActiveUIDocument?.Document;
            if (activeDocument is null)
            {
                logger.Warning($"{windowTitle} requested without an active document.");
                TaskDialog.Show(windowTitle, "Откройте документ Revit перед запуском модуля печати.");
                return;
            }

            PrintSettingsService settingsService = new(
                PrintSettingsService.CreateSettingsPath(commandData.Application.Application.VersionNumber),
                logger);
            PrintSettings initialSettings = settingsService.Load();
            PrintPresetStorage presetStorage = new(
                PrintPresetStorage.CreateStoragePath(commandData.Application.Application.VersionNumber),
                logger);
            PrintPresetStoreState presetState = presetStorage.Load();
            PrintPreset? selectedPreset = presetState.FindPreset(presetState.LastSelectedPresetName);
            PrintSettings collectionSettings = selectedPreset is null
                ? PrintSettingsService.Normalize(initialSettings)
                : PrintPresetStorage.NormalizePreset(selectedPreset).Settings!;
            PrintFileNameTemplateService fileNameTemplateService = new();
            IReadOnlyCollection<string> sheetParameterNames = fileNameTemplateService.GetSheetParameterNames(
                collectionSettings.FileNameMask,
                collectionSettings.CombinedPdfFileName);
            IReadOnlyCollection<string> titleBlockParameterNames = fileNameTemplateService.GetTitleBlockParameterNames(
                collectionSettings.FileNameMask,
                collectionSettings.CombinedPdfFileName);
            Stopwatch collectionTimer = Stopwatch.StartNew();
            IReadOnlyList<PrintSheetSource> sheetSources = CollectPrintSheetSources(
                commandData.Application.Application.Documents.Cast<Document>().ToList(),
                activeDocument,
                sheetParameterNames,
                titleBlockParameterNames);
            collectionTimer.Stop();
            int sheetCount = sheetSources.Sum(source => source.Sheets.Count);
            logger.Info($"{windowTitle} collected {sheetCount} sheets from {sheetSources.Count} open documents in {collectionTimer.ElapsedMilliseconds} ms. Loaded custom sheet parameters: {sheetParameterNames.Count}; title block parameters: {titleBlockParameterNames.Count}.");
            Stopwatch windowTimer = Stopwatch.StartNew();
            PrintWindow printWindow = new(
                activeDocument,
                sheetSources,
                settingsService,
                logger,
                collectionSettings.FileNameMask,
                collectionSettings.CombinedPdfFileName)
            {
                ShowInTaskbar = true
            };
            windowTimer.Stop();
            logger.Info($"{windowTitle} UI prepared in {windowTimer.ElapsedMilliseconds} ms.");
            ModelessWindowService.Show(windowKey, printWindow, commandData.Application.MainWindowHandle, logger);
        }
        catch (Exception exception)
        {
            logger.Error("Failed to open Print module.", exception);
            TaskDialog.Show(
                "Печать",
                "Не удалось открыть модуль печати. Используйте логи для диагностики.");
        }
    }

    private static IReadOnlyList<PrintSheetSource> CollectPrintSheetSources(
        IReadOnlyList<Document> openDocuments,
        Document activeDocument,
        IReadOnlyCollection<string> sheetParameterNames,
        IReadOnlyCollection<string> titleBlockParameterNames)
    {
        PrintSheetCollectorService collector = new();
        List<Document> orderedDocuments = openDocuments
            .OrderBy(document => ReferenceEquals(document, activeDocument) ? 0 : 1)
            .ThenBy(document => ResolvePrintSourceBaseName(document), StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        Dictionary<string, int> sourceNameCounts = orderedDocuments
            .GroupBy(ResolvePrintSourceBaseName, StringComparer.CurrentCultureIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.CurrentCultureIgnoreCase);
        Dictionary<string, int> sourceNameIndexes = new(StringComparer.CurrentCultureIgnoreCase);
        List<PrintSheetSource> sources = new();

        for (int index = 0; index < orderedDocuments.Count; index++)
        {
            Document document = orderedDocuments[index];
            string sourceId = CreatePrintSourceId(document, index);
            string sourceName = CreatePrintSourceName(document, sourceNameCounts, sourceNameIndexes);
            PrintSheetSourceKind sourceKind = IsLinkedDocument(document)
                ? PrintSheetSourceKind.LinkedDocument
                : PrintSheetSourceKind.OpenDocument;
            PrintSheetCollection? collection = ReferenceEquals(document, activeDocument)
                ? collector.CollectWithCatalog(
                    document,
                    sourceId,
                    sourceName,
                    sourceKind,
                    sheetParameterNames,
                    titleBlockParameterNames)
                : null;
            IReadOnlyList<PrintSheetInfo> sheets = collection?.Sheets ?? Array.Empty<PrintSheetInfo>();
            if (sheets.Count == 0 && ReferenceEquals(document, activeDocument))
            {
                continue;
            }

            sources.Add(new PrintSheetSource(
                sourceId,
                sourceName,
                sourceKind,
                document,
                sheets,
                collection?.ParameterCatalog));
        }

        return sources;
    }

    private static bool IsLinkedDocument(Document document)
    {
        try
        {
            return document.IsLinked;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string CreatePrintSourceId(Document document, int index)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(document.PathName))
            {
                return document.PathName;
            }
        }
        catch (Exception)
        {
        }

        return $"{ResolvePrintSourceBaseName(document)}:{index}";
    }

    private static string CreatePrintSourceName(
        Document document,
        IReadOnlyDictionary<string, int> sourceNameCounts,
        Dictionary<string, int> sourceNameIndexes)
    {
        string baseName = ResolvePrintSourceBaseName(document);
        if (!sourceNameCounts.TryGetValue(baseName, out int count) || count <= 1)
        {
            return baseName;
        }

        sourceNameIndexes.TryGetValue(baseName, out int index);
        index++;
        sourceNameIndexes[baseName] = index;
        return $"{baseName} ({index})";
    }

    private static string ResolvePrintSourceBaseName(Document document)
    {
        return string.IsNullOrWhiteSpace(document.Title)
            ? "Документ Revit"
            : document.Title;
    }
}
