using TrueBIM.App.Modules.BatchLinks;
using Xunit;

namespace TrueBIM.App.Tests.Modules.BatchLinks;

public sealed class BatchLinksTests
{
    [Theory]
    [InlineData("АР.rvt", true)]
    [InlineData("ОВ.0001.RVT", false)]
    [InlineData("Корпус.01.rvt", true)]
    [InlineData("АР.rfa", false)]
    public void FolderFilter(string file, bool include)
    {
        Assert.Equal(include, LinkFiles.Include(file));
    }

    [Fact]
    public void SkipsHostAndExistingLinkEvenInAnotherFolder()
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ОВ.rvt" };
        const string host = @"C:\Проект\АР.rvt";
        Assert.NotNull(LinkFiles.Skip(@"C:\Проект\ар.RVT", host, known));
        Assert.NotNull(LinkFiles.Skip(@"C:\Другой\ов.rvt", host, known));
        Assert.Null(LinkFiles.Skip(@"C:\Проект\КР.rvt", host, known));
    }

    [Theory]
    [InlineData(LinkPlacement.Shared)]
    [InlineData(LinkPlacement.BasePoint)]
    [InlineData(LinkPlacement.Origin)]
    public void KeepsPreferencesOnly(LinkPlacement placement)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "<broken");
            Assert.Equal(LinkPlacement.Origin, LinkSettings.Load(path).Mode);
            new LinkSettings { Mode = placement, Pin = false, Relative = true, Attach = true }.Save(path);
            LinkSettings restored = LinkSettings.Load(path);
            Assert.Equal(placement, restored.Mode);
            Assert.False(restored.Pin);
            Assert.True(restored.Relative);
            Assert.True(restored.Attach);
            Assert.DoesNotContain("Workset", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
