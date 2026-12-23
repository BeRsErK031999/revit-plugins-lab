using System.Reflection;
using TrueBIM.App.Modules.Print.Models;
using TrueBIM.App.Modules.Print.Services;
using Xunit;

namespace TrueBIM.App.Tests.Modules.Print.Services;

public sealed class PrintSessionTests
{
    private static readonly PrintPrinterOption Office = new("Office", false);
    private static readonly PrintPrinterOption Pdf = new("PDF", true);
    private static readonly PrintSetupOption DocumentSetup = new(null, "Текущая настройка каждого документа");
    private static readonly PrintSetupOption A3 = new("A3", "A3");

    public PrintSessionTests()
    {
        Assembly.LoadFrom(@"C:\Program Files\Autodesk\Revit 2025\RevitAPI.dll");
    }

    [Fact]
    public void AppliedSettingsSurviveReopeningButNotANewSession()
    {
        PrintSession session = new();
        PrintSettings settings = PrintSettingsService.DefaultSettings with
        {
            PdfColorMode = PrintPdfColorMode.BlackLine,
            PdfRasterQuality = PrintPdfRasterQuality.Presentation,
            AlwaysUseRasterPdf = true,
            CombinePdf = true,
            FileNameMask = "{Номер листа}_test",
            ExportFolder = @"D:\Print"
        };
        DwgExportProfile profile = new() { ProfileName = "Original" };
        session.Remember(settings, PrintOperationMode.Export, Pdf.Name, A3, false, profile);
        profile.ProfileName = "Changed after applying";
        session.DwgProfile!.ProfileName = "Unconfirmed edits";

        Assert.Equal(settings, session.Settings);
        Assert.Equal(PrintOperationMode.Export, session.Mode);
        Assert.False(session.DriverPdf);
        Assert.Equal("Original", session.DwgProfile!.ProfileName);
        Assert.Same(Pdf, session.ResolvePrinter([Office, Pdf], Office.Name));
        Assert.Equal(A3, session.ResolveSetup([PrintSetupOption.Automatic, DocumentSetup, new("A3", "A3")]));

        PrintSession restarted = new();
        Assert.Equal(PrintSettingsService.DefaultSettings, restarted.Settings);
        Assert.Equal(PrintOperationMode.Printer, restarted.Mode);
        Assert.True(restarted.DriverPdf);
        Assert.Null(restarted.DwgProfile);
        Assert.Same(Office, restarted.ResolvePrinter([Pdf, Office], Office.Name));
        Assert.Equal(PrintSetupOption.Automatic, restarted.ResolveSetup([DocumentSetup, A3, PrintSetupOption.Automatic]));
    }

    [Fact]
    public void MissingOptionsFallBackWithoutLosingTheOriginalSelection()
    {
        PrintSession session = new();
        session.Remember(PrintSettingsService.DefaultSettings, PrintOperationMode.Printer,
            Pdf.Name, A3, true, new DwgExportProfile());

        Assert.Null(session.ResolvePrinter([], null));
        Assert.Same(Office, session.ResolvePrinter([Office], "unknown"));
        Assert.Equal(PrintSetupOption.Automatic, session.ResolveSetup([PrintSetupOption.Automatic, DocumentSetup]));
        Assert.Same(Pdf, session.ResolvePrinter([Office, Pdf], Office.Name));
        Assert.Same(A3, session.ResolveSetup([PrintSetupOption.Automatic, DocumentSetup, A3]));
    }

    [Fact]
    public void LatestApplicationDistinguishesCurrentDocumentSetupFromAutomaticPaper()
    {
        PrintSession session = new();
        session.Remember(PrintSettingsService.DefaultSettings, PrintOperationMode.Printer,
            Pdf.Name, PrintSetupOption.Automatic, true, new DwgExportProfile());
        session.Remember(PrintSettingsService.DefaultSettings with { PdfColorMode = PrintPdfColorMode.GrayScale },
            PrintOperationMode.Printer, "office", DocumentSetup, false, new DwgExportProfile());

        Assert.Equal(PrintPdfColorMode.GrayScale, session.Settings.PdfColorMode);
        Assert.Same(Office, session.ResolvePrinter([Pdf, Office], Pdf.Name));
        Assert.Same(DocumentSetup, session.ResolveSetup([PrintSetupOption.Automatic, DocumentSetup]));
        Assert.False(session.DriverPdf);
    }
}
