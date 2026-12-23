using Autodesk.Revit.UI;
using TrueBIM.App.Modules.VoltageDrop.UI;
using TrueBIM.App.Services.Logging;
using TrueBIM.App.UI;

namespace TrueBIM.App.Commands;

internal static partial class TrueBimCommandActions
{
    public static void OpenVoltageDropCalculation(IntPtr ownerHandle, ITrueBimLogger logger)
    {
        try
        {
            const string windowKey = "truebim.voltage-drop";
            if (ModelessWindowService.Activate(windowKey, logger))
            {
                return;
            }

            logger.Info("Opening Voltage Drop Calculation window.");
            VoltageDropWindow window = new(logger)
            {
                ShowInTaskbar = true
            };
            ModelessWindowService.Show(windowKey, window, ownerHandle, logger);
        }
        catch (Exception exception)
        {
            logger.Error("Failed to open Voltage Drop Calculation window.", exception);
            TaskDialog.Show("Расчет потери напряжения", "Не удалось открыть расчет потери напряжения. Используйте логи для диагностики.");
        }
    }
}
