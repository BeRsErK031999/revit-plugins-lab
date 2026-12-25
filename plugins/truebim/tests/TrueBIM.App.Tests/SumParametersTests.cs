using TrueBIM.App.Modules.SumParameters;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class SumParametersTests
{
    private static ParameterValue Length(decimal? value) => new("Длина", "length", "м", value);
    private static ParameterValue Note(string text) => new("Комментарий", "text", "", null, text);

    [Fact]
    public void ParametersMenuIncludesSumCommand()
    {
        var menu = Assert.Single(TrueBimRibbon.Buttons, b => b.Name == "TrueBIM_ParametersMenu");
        var item = Assert.Single(menu.Items, i => i.Name == "TrueBIM_SumParameters");
        Assert.Equal("Сумма параметров", item.Text);
        Assert.Equal("TrueBIM.App.Commands.SumParametersCommand", item.CommandClassName);
    }

    [Fact]
    public void ProjectLengthsAreSummedBeforeApplyingFactor()
    {
        ParameterTotals totals = new();
        totals.AddElement(-2000011, [new("Длина", "length", "мм", 2000)]);
        totals.AddElement(-2000011, [new("Длина", "length", "мм", 3000)]);
        var result = Assert.Single(totals.Calculate(0, 0.001m));
        Assert.Equal("5000", result.Value);
        Assert.Equal("мм", result.Unit);
        Assert.Equal("5", result.Product);
    }

    [Fact]
    public void CommonCategoriesIncludeOnlyMatchingQuantities()
    {
        ParameterTotals totals = new();
        totals.AddElement(1, [Length(10), new("Площадь", "area", "м²", 5)]);
        totals.AddElement(2, [Length(2.345m), new("Площадь", "number", "", 4)]);
        totals.AddElement(2, [Note("только для второй категории")]);
        var result = Assert.Single(totals.Calculate(2, 2));
        Assert.Equal("12,35", result.Value);
        Assert.Equal("24,69", result.Product);
        Assert.Equal("м", result.Unit);
        Assert.Equal(2, result.Count);
        Assert.Equal(2, totals.CategoryCount);
        Assert.Equal(3, totals.ElementCount);
    }

    [Fact]
    public void TextIsUniqueInOrderAndNotMultiplied()
    {
        ParameterTotals totals = new();
        foreach (var note in new[] { "Б", "А", "Б", " ", "001" })
            totals.AddElement(1, [Note(note)]);
        var result = Assert.Single(totals.Calculate(3, 10));
        Assert.Equal("Б, А, 001", result.Value);
        Assert.Empty(result.Product);
    }

    [Fact]
    public void EmptyAndDuplicateParametersDoNotInventQuantities()
    {
        ParameterTotals totals = new();
        Assert.Empty(totals.Calculate(2, 1));
        totals.AddElement(1, [Length(null), Note("")]);
        Assert.Empty(totals.Calculate(2, 1));
        totals.AddElement(1, [Length(4), Length(7)]);
        Assert.Empty(totals.Calculate(2, 1));
        Assert.Equal(1, totals.Skipped);
    }

    [Fact]
    public void RoundingUsesRawSumAndKeepsZero()
    {
        ParameterTotals totals = new();
        totals.AddElement(1, [Length(-0.25m)]);
        totals.AddElement(1, [Length(-0.25m)]);
        var row = Assert.Single(totals.Calculate(0, 0));
        Assert.Equal("-1", row.Value);
        Assert.Equal("0", row.Product);
        row = Assert.Single(totals.Calculate(5, null));
        Assert.Equal("-0,50000", row.Value);
        Assert.Empty(row.Product);
        totals.AddElement(1, [Length(0.5m)]);
        Assert.Equal("0,00", Assert.Single(totals.Calculate(2, 1)).Value);
    }

    [Theory]
    [InlineData(" 1,05 ", true)]
    [InlineData("1.05", true)]
    [InlineData("1,0.5", false)]
    [InlineData("", false)]
    [InlineData("текст", false)]
    public void FactorInput(string input, bool valid)
    {
        Assert.Equal(valid, ParameterTotals.TryParseFactor(input, out decimal result));
        if (valid) Assert.Equal(1.05m, result);
    }
}
