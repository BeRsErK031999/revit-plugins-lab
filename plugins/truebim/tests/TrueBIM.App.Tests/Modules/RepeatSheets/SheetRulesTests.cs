using TrueBIM.App.Modules.RepeatSheets;
using Xunit;

namespace TrueBIM.App.Tests.Modules.RepeatSheets;

public sealed class SheetRulesTests
{
    [Theory]
    [InlineData("Группа элементов. Лист", true)]
    [InlineData("• Группа элементов. Лист", true)]
    [InlineData("• Группа элементов. Доп", false)]
    [InlineData("• Группа элементов", false)]
    public void OnlySheetFieldSelectsMark(string field, bool expected) =>
        Assert.Equal(expected, SheetRules.Field(field) == SheetRules.MarkField);

    [Fact]
    public void RenameKeepsOtherMarksIntact()
    {
        Assert.Equal("Пм-2 разрез 1", SheetRules.Rename("Пм-1 разрез 1", "Пм-1", "Пм-2"));
        Assert.Equal("Ведомость Пм-10 Пм-21", SheetRules.Rename("Ведомость Пм-10 Пм-1", "Пм-1", "Пм-21"));
        Assert.Equal("Стена Стм-2", SheetRules.SheetName("Пилон Пм-1", "Пм-1", "Стм-2"));
        Assert.Equal("Стм-2 разрез 2", SheetRules.ViewName("Стм-2", 2));
    }

    [Fact]
    public void MarksAndFreeSheetNumbersFollowNumericalOrder()
    {
        var marks = new[] { "Стм-1", "Пм-10", "Пм-2" };
        Assert.Equal(new[] { "Пм-2", "Пм-10", "Стм-1" }, marks.OrderBy(SheetRules.IsWall).ThenBy(SheetRules.Order));
        Assert.Equal(new[] { "22", "23", "25" }, SheetRules.NextNumbers("21", new[] { "21", "24" }).Take(3));
        Assert.Equal("50.3", SheetRules.NextNumbers("50.1", new[] { "50.1", "50.2" }).First());
        Assert.Equal("КР-022", SheetRules.NextNumbers("КР-021", new[] { "КР-021" }).First());
    }

    [Theory]
    [InlineData("Пм-1", true)]
    [InlineData("Стм-12", true)]
    [InlineData("П", false)]
    [InlineData("", false)]
    [InlineData("Пм-1а", false)]
    [InlineData("Пм-1 разрез 3", false)]
    public void OnlyIndividualMarksAreAccepted(string value, bool expected) =>
        Assert.Equal(expected, SheetRules.Valid(value));
}
