using TrueBIM.App.Modules.EngineeringParameters;
using Xunit;

namespace TrueBIM.App.Tests.Modules.EngineeringParameters;

public sealed class EngineeringRulesTests
{
    [Theory]
    [InlineData(0, 1.1, 0)]
    [InlineData(0.015, 1, 0.1)]
    [InlineData(0.015, 1.1, 0.1)]
    [InlineData(0.1, 1, 0.1)]
    [InlineData(0.11, 1.1, 0.1)]
    [InlineData(0.14, 1.1, 0.2)]
    public void LengthMetres_KeepsPositiveLengthsAtLeastOneDecimetre(double metres, double reserve, double expected)
    {
        Assert.Equal(expected, EngineeringRules.LengthMetres(metres, reserve));
    }

    [Fact]
    public void NominalSizeAndMassUseDifferentDiameters()
    {
        Assert.True(EngineeringRules.UseNominalDiameter("3262"));
        Assert.Equal("⌀32х2.8", EngineeringRules.RoundSize(32, 2.8));
        Assert.Equal(2.73, EngineeringRules.PipeMass(42.3, 2.8, EngineeringRules.Density("3262")));
        Assert.Equal(11, EngineeringRules.LengthMetres(10, 1.1));
        Assert.Equal(10, EngineeringRules.LengthMetres(10, 1));
        Assert.Equal(0.8, EngineeringRules.InsulationMass(0.03, 3));
    }

    [Theory]
    [InlineData("9941.2", false, 8120)]
    [InlineData("9941.21", false, 0)]
    [InlineData("32415.3", true, 1400)]
    [InlineData("58832.2", true, 1026)]
    [InlineData("10704.1", false, 7850)]
    [InlineData("617.5", false, 8900)]
    [InlineData("000", null, 0)]
    public void CodesUseSpecifiedMatch(string code, bool? nominal, int density)
    {
        Assert.Equal(nominal, EngineeringRules.UseNominalDiameter(code));
        Assert.Equal(density, EngineeringRules.Density(code));
    }

    [Theory]
    [InlineData(true, 249.9, false, "", 0.5)]
    [InlineData(true, 250, false, "", 0.6)]
    [InlineData(true, 500, false, "", 0.7)]
    [InlineData(true, 250, true, "", 0.8)]
    [InlineData(true, 900, true, "", 1.0)]
    [InlineData(true, 1400, false, "ДВ", 1.2)]
    [InlineData(true, 1800, true, "", 1.4)]
    [InlineData(false, 299.9, false, "", 0.5)]
    [InlineData(false, 300, false, "", 0.7)]
    [InlineData(false, 1000, false, "", 0.9)]
    [InlineData(false, 1249.99, true, "", 0.8)]
    [InlineData(false, 1250, true, "", 0.9)]
    [InlineData(false, 249, false, "ДВ1", 0.8)]
    [InlineData(true, 250, false, "ДП2", 0.8)]
    public void DuctThicknessUsesSizeInsulationAndSystem(bool round, double mm, bool insulated, string system, double wall)
    {
        Assert.Equal(wall, EngineeringRules.DuctWall(round, mm, insulated, system));
    }

    [Fact]
    public void SizeFormattingKeepsWallPrecisionAndUnequalPorts()
    {
        Assert.Equal("400х300х1.0", EngineeringRules.RectangleSize(300, 400, 1));
        Assert.Equal("⌀32 45°", EngineeringRules.FittingSize("⌀32-⌀32", 45));
        Assert.Equal("400х300", EngineeringRules.FittingSize("400х300-400х300", 0));
        Assert.Equal("⌀32-⌀25", EngineeringRules.FittingSize("⌀32-⌀25", 0));
        Assert.Equal("⌀32-⌀32-⌀32", EngineeringRules.FittingSize("⌀32-⌀32-⌀32", 0));
    }
}
