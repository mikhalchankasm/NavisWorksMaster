using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashToleranceUnitConverterTests
{
    [Theory]
    [InlineData("Centimeters", 10.0)]
    [InlineData("Meters", 1000.0)]
    [InlineData("Kilometers", 1000000.0)]
    [InlineData("Inches", 25.4)]
    [InlineData("Feet", 304.8)]
    [InlineData("Yards", 914.4)]
    [InlineData("Miles", 1609344.0)]
    [InlineData("Millimeters", 1.0)]
    public void ToMillimeters_PreservesExistingNavisworksUnitConversions(string unitName, double expected)
    {
        Assert.Equal(expected, ClashToleranceUnitConverter.ToMillimeters(1.0, unitName), 12);
    }

    [Theory]
    [InlineData("Micrometers", 0.001)]
    [InlineData("Mils", 0.0254)]
    [InlineData("Microinches", 0.0000254)]
    public void ToMillimeters_ConvertsSmallNavisworksUnitsWithoutMeterFallback(string unitName, double expected)
    {
        var actual = ClashToleranceUnitConverter.ToMillimeters(1.0, unitName);

        Assert.Equal(expected, actual, 12);
        Assert.True(actual < 1.0);
        Assert.NotEqual(1000.0, actual);
    }

    [Theory]
    [InlineData("Centimeters", 10.0)]
    [InlineData("Meters", 1000.0)]
    [InlineData("Kilometers", 1000000.0)]
    [InlineData("Inches", 25.4)]
    [InlineData("Feet", 304.8)]
    [InlineData("Yards", 914.4)]
    [InlineData("Miles", 1609344.0)]
    [InlineData("Millimeters", 1.0)]
    [InlineData("Micrometers", 0.001)]
    [InlineData("Mils", 0.0254)]
    [InlineData("Microinches", 0.0000254)]
    public void FromMillimeters_RoundTripsAllElevenNavisworksUnits(string unitName, double millimetersPerUnit)
    {
        Assert.Equal(1.0, ClashToleranceUnitConverter.FromMillimeters(millimetersPerUnit, unitName), 12);
    }

    [Theory]
    [InlineData("cm", 10.0)]
    [InlineData("m", 1000.0)]
    [InlineData("km", 1000000.0)]
    [InlineData("in", 25.4)]
    [InlineData("ft", 304.8)]
    [InlineData("yrd", 914.4)]
    [InlineData("mi", 1609344.0)]
    [InlineData("mm", 1.0)]
    [InlineData("um", 0.001)]
    [InlineData("mils", 0.0254)]
    [InlineData("uin", 0.0000254)]
    [InlineData(" UM ", 0.001)]
    public void TryGetUnitScaleToMillimeters_SupportsAllElevenBatchtestTokens(string token, double expectedFactor)
    {
        Assert.True(ClashToleranceUnitConverter.TryGetUnitScaleToMillimeters(token, out var factor));
        Assert.Equal(expectedFactor, factor, 12);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("Meters")]
    public void TryGetUnitScaleToMillimeters_RejectsUnknownTokens(string token)
    {
        Assert.False(ClashToleranceUnitConverter.TryGetUnitScaleToMillimeters(token, out var factor));
        Assert.Equal(0.0, factor);
    }

    [Fact]
    public void ToMillimeters_RejectsUnknownUnitsInsteadOfAssumingMeters()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ClashToleranceUnitConverter.ToMillimeters(1.0, "Unknown"));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClashToleranceUnitConverter.FromMillimeters(1.0, "Unknown"));
    }
}
