using TrueBIM.App.Modules.BimTools.ClashReport.Services;
using Xunit;

namespace TrueBIM.App.Tests.Modules.BimTools.ClashReport;

public sealed class ClashModelIndexTests
{
    [Theory]
    [InlineData("_отсоединено")]
    [InlineData("_Detached")]
    [InlineData("_Тестовый Пользователь")]
    [InlineData("_Test_User")]
    [InlineData("_отсоединено_отсоединено_Тестовый Пользователь")]
    public void FindsOriginalSourceForCopies(string suffix)
    {
        var index = new ClashModelIndex("Тестовый Пользователь", "Test_User");
        index.Add(ClashModelIndex.Host, "Demo_Р_КР_ALL_rvt24" + suffix + ".rvt");
        Assert.Equal(ClashModelIndex.Host, index.Resolve("Demo_Р_КР_ALL_rvt24.nwc"));
        Assert.Null(index.Resolve("Demo_Р_КР_ALL.nwc"));
        Assert.Null(index.Resolve("Demo_Р_КР_ALL_rvt24_К1.nwc"));
    }

    [Fact]
    public void SeparatesUnloadedMissingAndRepeatedLinks()
    {
        var index = new ClashModelIndex("User", "Login");
        index.Add(ClashModelIndex.Host, "КР_отсоединено.rvt");
        index.Add(ClashModelIndex.Unloaded, "ОВ.rvt");
        Assert.Equal(ClashModelIndex.Unloaded, index.Resolve("ОВ.nwc"));
        Assert.Null(index.Resolve("ВК.nwc", out bool missingIsAmbiguous));
        Assert.False(missingIsAmbiguous);
        index.Add(1, "ОВ.rvt");
        Assert.Equal(1, index.Resolve("ОВ.nwc"));
        index.Add(2, "ОВ.rvt");
        Assert.Null(index.Resolve("ОВ.nwc", out bool repeatedIsAmbiguous));
        Assert.True(repeatedIsAmbiguous);
    }

    [Fact]
    public void ExactLinkWinsOverCopyAndAmbiguousNamesAreSkipped()
    {
        var index = new ClashModelIndex("User", "Login");
        index.Add(ClashModelIndex.Host, "КР_отсоединено.rvt");
        index.Add(1, "КР_User.rvt");
        Assert.Null(index.Resolve("КР.nwc"));
        index.Add(2, "КР.rvt");
        Assert.Equal(2, index.Resolve("КР.nwc"));
        index.Add(3, "КР.rvt");
        Assert.Null(index.Resolve("КР.nwc"));
        Assert.Equal(ClashModelIndex.Host, index.Resolve("КР_отсоединено.nwc"));
    }
}
