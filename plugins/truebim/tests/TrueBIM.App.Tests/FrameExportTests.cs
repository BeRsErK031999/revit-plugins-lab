using TrueBIM.App.Modules.Iszh;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class FrameExportTests
{
    private static readonly SheetFrame[] Frames = [new(0, 300, 400, 900), new(420, 600, 900, 900), new(0, 0, 900, 280)];

    [Fact]
    public void ExportsOnceAndKeepsEachPageAtItsOwnSize()
    {
        string destination = Path.GetTempFileName();
        var sources = new List<string>();
        try
        {
            FramePdf.Export(destination, 900, 900, Frames, path =>
            {
                sources.Add(path);
                WriteSheet(path);
            }, _ => { });
            Assert.False(File.Exists(Assert.Single(sources)));
            using var pdf = PdfDocument.Open(destination);
            Assert.Equal(Frames.Length, pdf.NumberOfPages);
            for (int i = 0; i < Frames.Length; i++)
            {
                var box = pdf.GetPage(i + 1).MediaBox.Bounds;
                var f = Frames[i];
                Assert.Equal(f.Right - f.Left, box.Width, 3);
                Assert.Equal(f.Top - f.Bottom, box.Height, 3);
                Assert.Equal(f.Left, box.Left, 3);
                Assert.Equal(f.Bottom, box.Bottom, 3);
            }
        }
        finally { File.Delete(destination); }
    }

    [Fact]
    public void RejectsOverlappingFramesBeforeCallingRevit()
    {
        var overlapping = new SheetFrame(300, 500, 450, 700);
        Assert.Throws<InvalidDataException>(() => FramePdf.Export("unused.pdf", 900, 900,
            [Frames[0], overlapping], _ => Assert.Fail("Unexpected export"), _ => { }));
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("error")]
    [InlineData("scale")]
    public void UnfinishedExportRemovesWholeSheetAndKeepsPreviousFile(string scenario)
    {
        string destination = Path.GetTempFileName();
        string? temporary = null;
        try
        {
            File.WriteAllText(destination, "previous");
            void Run() => FramePdf.Export(destination, 900, 900, Frames, path =>
            {
                temporary = path;
                WriteSheet(path, scenario == "scale" ? 850 : 900);
                if (scenario == "error") throw new IOException("Export failed");
            }, _ =>
            {
                if (temporary != null && scenario == "cancel") throw new OperationCanceledException();
            });
            if (scenario == "cancel") Assert.Throws<OperationCanceledException>(Run);
            else if (scenario == "error") Assert.Throws<IOException>(Run);
            else Assert.Throws<InvalidDataException>(Run);
            Assert.NotNull(temporary);
            Assert.False(File.Exists(temporary));
            Assert.Equal("previous", File.ReadAllText(destination));
        }
        finally { File.Delete(destination); }
    }

    private static void WriteSheet(string path, double width = 900)
    {
        using var builder = new PdfDocumentBuilder();
        builder.AddPage(width, 900).DrawRectangle(new(20, 320), 350, 560, 1);
        File.WriteAllBytes(path, builder.Build());
    }
}
