using Autodesk.Revit.UI;
using TrueBIM.App.Modules.BimTools;
using TrueBIM.App.Modules.BimTools.UI;
using TrueBIM.App.Services.Logging;
using TrueBIM.App.UI;

namespace TrueBIM.App.Commands;

internal static partial class TrueBimCommandActions
{
    public static void OpenBimToolPlaceholder(
        ExternalCommandData commandData,
        BimToolPlaceholderDefinition definition,
        System.Windows.Window? owner,
        ITrueBimLogger logger)
    {
        try
        {
            string windowKey = $"truebim.bim-tool-placeholder.{definition.SettingsKey}";
            if (ModelessWindowService.Activate(windowKey, logger))
            {
                return;
            }

            logger.Info($"Opening BIM tool scaffold: {definition.Title}.");
            string? documentTitle = commandData.Application.ActiveUIDocument?.Document?.Title;
            BimToolPlaceholderWindow window = new(definition, documentTitle, logger)
            {
                ShowInTaskbar = true
            };
            ModelessWindowService.Show(windowKey, window, commandData.Application.MainWindowHandle, logger);
        }
        catch (Exception exception)
        {
            logger.Error($"Failed to open BIM tool scaffold: {definition.Title}.", exception);
            TaskDialog.Show(definition.Title, "Не удалось открыть окно инструмента. Используйте логи для диагностики.");
        }
    }
}
