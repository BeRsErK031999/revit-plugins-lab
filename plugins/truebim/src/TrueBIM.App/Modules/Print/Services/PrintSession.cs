using TrueBIM.App.Modules.Print.Models;

namespace TrueBIM.App.Modules.Print.Services;

// Shared by the print commands in this Revit process. Never retain a document or a window here.
public sealed class PrintSession
{
    internal static PrintSession Current { get; } = new();

    private DwgExportProfile? dwgProfile;
    private string? printerName;
    private PrintSetupOption printSetup = PrintSetupOption.Automatic;

    public PrintSettings Settings { get; private set; } = PrintSettingsService.DefaultSettings;
    public PrintOperationMode Mode { get; private set; } = PrintOperationMode.Printer;
    public bool DriverPdf { get; private set; } = true;
    public DwgExportProfile? DwgProfile => dwgProfile?.Clone();

    public void Remember(
        PrintSettings settings,
        PrintOperationMode mode,
        string? printerName,
        PrintSetupOption printSetup,
        bool driverPdf,
        DwgExportProfile dwgProfile)
    {
        Settings = PrintSettingsService.Normalize(settings);
        Mode = mode;
        this.printerName = printerName;
        this.printSetup = printSetup;
        DriverPdf = driverPdf;
        this.dwgProfile = dwgProfile.Clone();
    }

    public PrintPrinterOption? ResolvePrinter(IReadOnlyList<PrintPrinterOption> printers, string? revitPrinter)
    {
        PrintPrinterOption? Find(string? name) => printers.FirstOrDefault(printer =>
            string.Equals(printer.Name, name, StringComparison.OrdinalIgnoreCase));

        return Find(printerName) ?? Find(revitPrinter) ?? printers.FirstOrDefault();
    }

    public PrintSetupOption ResolveSetup(IEnumerable<PrintSetupOption> setups)
    {
        // Both automatic paper and the document's current setup have a null SetupName.
        return setups.FirstOrDefault(option => option == printSetup) ?? PrintSetupOption.Automatic;
    }
}
