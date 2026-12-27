using System;
using System.Globalization;
using System.IO;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #1186: "2,5" was read as 25 because the invariant comma groups thousands.
public sealed class FindItemsPropertyNumberParserTests
{
    [Theory]
    [InlineData("2,5", 2.5)]
    [InlineData("2.5", 2.5)]
    [InlineData("0,25", 0.25)]
    [InlineData("-1,5", -1.5)]
    [InlineData("\u22121,5", -1.5)]
    [InlineData(" 12 ", 12)]
    [InlineData(",5", 0.5)]
    [InlineData("5.", 5)]
    [InlineData("0,250", 0.25)]
    [InlineData("12,3456", 12.3456)]
    [InlineData("1 234,5", 1234.5)]
    [InlineData("1\u00A0234\u00A0567", 1234567)]
    [InlineData("1,234.5", 1234.5)]
    [InlineData("1.234,5", 1234.5)]
    [InlineData("1,234,567", 1234567)]
    [InlineData("1,5e3", 1500)]
    [InlineData("2.e3", 2000)]
    public void ANumberMeansTheSameInEveryCulture(string text, double expected)
    {
        foreach (var culture in new[] { "ru-RU", "en-US", "de-DE", "" })
        {
            Assert.True(PropertyNumberParser.TryParse(text, CultureInfo.GetCultureInfo(culture), out var value), culture);
            Assert.Equal(expected, value, 9);
        }
    }

    // The one ambiguous form follows the machine's own way of writing numbers.
    [Theory]
    [InlineData("ru-RU", 1.234)]
    [InlineData("de-DE", 1.234)]
    [InlineData("en-US", 1234)]
    public void ASingleCommaBeforeThreeDigitsFollowsTheCulture(string culture, double expected)
    {
        Assert.True(PropertyNumberParser.TryParse("1,234", CultureInfo.GetCultureInfo(culture), out var typed));
        Assert.True(PropertyNumberParser.TryParseDisplayed("1,234 mm", CultureInfo.GetCultureInfo(culture), out var shown));
        Assert.Equal(expected, typed, 9);
        Assert.Equal(expected, shown, 9);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    [InlineData("2,5 mm")]
    [InlineData("DN50")]
    [InlineData("1,2,3")]
    [InlineData("2.5.")]
    [InlineData("1,23,456.7")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1e999")]
    public void TextThatIsNotOneNumberIsRefused(string? text) =>
        Assert.False(PropertyNumberParser.TryParse(text, CultureInfo.InvariantCulture, out _));

    [Theory]
    [InlineData("2,5", 2.5)]
    [InlineData("2,5 мм", 2.5)]
    [InlineData("1 234,5 м²", 1234.5)]
    [InlineData("12 345 m2", 12345)]
    [InlineData("DN 50", 50)]
    [InlineData("57x3,5", 57)]
    [InlineData("-0,25 m", -0.25)]
    [InlineData("50 100x200", 50)]
    [InlineData("50 100x2", 50)]
    [InlineData("50 100 х 2", 50)]
    [InlineData("Length: 1 234,5 mm", 1234.5)]
    [InlineData("Value: 1.5e3", 1500)]
    [InlineData("Value: \u22122,5", -2.5)]
    [InlineData("5E3A", 5)]
    [InlineData("0.0001 mm", 0.0001)]
    [InlineData("12,3456 mm", 12.3456)]
    [InlineData("50 100,5x2", 50)]
    [InlineData("50 100 200x3", 50)]
    [InlineData("1 234 5678", 1234)]
    [InlineData("Length: 1.234, width: 5", 1.234)]
    [InlineData("1.5e\u22123 mm", 0.0015)]
    [InlineData("1.5e-3mm", 0.0015)]
    [InlineData("1.5e+3mm", 1500)]
    [InlineData("1.5e3 mm", 1500)]
    [InlineData("1.5e3mm", 1500)]
    [InlineData("1,5E3мм", 1500)]
    [InlineData("Length: 2e3m, width: 5", 2000)]
    [InlineData("1.5e3mm2", 1500)]
    [InlineData("1.5e3м³", 1500)]
    [InlineData("1.5e3kPa", 1500)]
    [InlineData("1.5e3kNm", 1500)]
    [InlineData("1.5e3psi", 1500)]
    [InlineData("1.5e3mmX", 1.5)]
    [InlineData("5E3M", 5)]
    [InlineData("5E3mark", 5)]
    [InlineData("2.e3 mm", 2000)]
    [InlineData("DN-50", 50)]
    [InlineData("No.5", 5)]
    [InlineData("10-20", 10)]
    [InlineData("5.", 5)]
    public void ADisplayedValueMayCarryAUnit(string text, double expected)
    {
        Assert.True(PropertyNumberParser.TryParseDisplayed(text, CultureInfo.GetCultureInfo("ru-RU"), out var value));
        Assert.Equal(expected, value, 9);
    }

    [Theory]
    [InlineData("1e999")]
    [InlineData("Value: 1e999")]
    [InlineData("no digits")]
    [InlineData("1,23,456.7")]
    [InlineData("12.05.2024 10")]
    [InlineData("1..25 mm")]
    public void AnUnreadableDisplayedNumberIsNotReplacedByAPartOfIt(string text) =>
        Assert.False(PropertyNumberParser.TryParseDisplayed(text, CultureInfo.InvariantCulture, out _));

    [Fact]
    public void TheHostHasNoOtherDecimalParser()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        foreach (var name in new[] { "SearchService.Execution.cs", "SearchService.Rules.cs", "SelectionSetSearchBuilder.cs" })
        {
            var source = File.ReadAllText(Path.Combine(root!.FullName, "NavisHelper", "Agent", "Services", name));
            Assert.DoesNotContain("AllowThousands", source, StringComparison.Ordinal);
            Assert.DoesNotContain("double.TryParse(", source, StringComparison.Ordinal);
        }
    }
}
