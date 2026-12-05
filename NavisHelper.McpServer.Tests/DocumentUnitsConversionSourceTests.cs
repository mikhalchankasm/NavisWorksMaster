using Xunit;

namespace NavisHelper.McpServer.Tests;

// Plugin services L0 cannot run, so these pin their source. Leftovers of #629: section planes
// converted with Application.ActiveDocument instead of the edited document, and the min-distance
// measurement fell back to a silent x1000 (metres) scale for an unknown unit.
public sealed class DocumentUnitsConversionSourceTests
{
    private static string ReadService(string fileName) =>
        File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", fileName));

    [Fact]
    public void SectionPlanesConvertWithTheEditedDocument()
    {
        var service = ReadService("SectionPlanesService.cs");
        Assert.DoesNotContain("SectionBoxHelper.MmToDocUnits(1.0)", service, StringComparison.Ordinal);
        Assert.Contains("ClashToleranceUnitConverter.FromMillimeters(1.0, units)", service, StringComparison.Ordinal);
        Assert.Contains("docUnitsPerMm = docUnitsPerMm ?? DocUnitsPerMillimeter(document);", service, StringComparison.Ordinal);
    }

    [Fact]
    public void MinDistanceRefusesUnknownUnitsInsteadOfAssumingMetres()
    {
        var service = ReadService("MeasureMinDistanceService.cs");
        Assert.DoesNotContain("UnitConversion.ScaleFactor", service, StringComparison.Ordinal);
        Assert.DoesNotContain("docUnitsToMm = 1000.0", service, StringComparison.Ordinal);
        Assert.Contains("ClashToleranceUnitConverter.ToMillimeters(1.0, units)", service, StringComparison.Ordinal);
        Assert.Contains("catch (ArgumentOutOfRangeException)", service, StringComparison.Ordinal);
    }
}
