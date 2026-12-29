using TrueBIM.App.Modules.BimTools.ClashReport.Models;
using Xunit;

namespace TrueBIM.App.Tests.Modules.BimTools.ClashReport;

public sealed class ClashStatusesTests
{
    [Fact]
    public void OptionsUseFiveNavisworksLabelsInOrder()
    {
        Assert.Equal(new[] { "Новая", "Активн.", "Проанализировано", "Утверждено", "Исправлено" },
            ClashStatuses.Options.Select(ClashStatuses.RussianName));
        foreach (var status in ClashStatuses.Options)
        {
            Assert.Equal(status, ClashStatuses.Parse(ClashStatuses.RussianName(status)));
            Assert.Equal(status, ClashStatuses.Parse(ClashStatuses.ToDisplayName(status)));
        }
    }

    [Theory]
    [InlineData("new", ClashStatus.Open)]
    [InlineData("active", ClashStatus.InProgress)]
    [InlineData("approved", ClashStatus.Approved)]
    [InlineData("resolved", ClashStatus.Resolved)]
    [InlineData("ignored", ClashStatus.Approved)]
    [InlineData("В работе", ClashStatus.InProgress)]
    [InlineData("Создать", ClashStatus.Open)]
    [InlineData("Проверена", ClashStatus.Reviewed)]
    [InlineData("Согласована", ClashStatus.Approved)]
    [InlineData("Не коллизия", ClashStatus.Approved)]
    [InlineData("Исправленная", ClashStatus.Resolved)]
    public void Parse_SupportsClashManagerWorkflowNames(string value, ClashStatus expected)
    {
        Assert.Equal(expected, ClashStatuses.Parse(value));
    }

    [Fact]
    public void ToDisplayName_UsesClashManagerWorkflowNames()
    {
        Assert.Equal("New", ClashStatuses.ToDisplayName(ClashStatus.Open));
        Assert.Equal("Active", ClashStatuses.ToDisplayName(ClashStatus.InProgress));
        Assert.Equal("Approved", ClashStatuses.ToDisplayName(ClashStatus.Approved));
    }
}
