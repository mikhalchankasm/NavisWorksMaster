using System.Text.Json;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class MarkupLabelTextTests
{
    [Theory]
    [InlineData("rectangle")]
    [InlineData("target")]
    [InlineData("arrow")]
    [InlineData("hatch")]
    public void Labels_PreserveShapesAndColorAndRoundTripUnicodeAtEachRectangle(string style)
    {
        const string text = " Нет трубы \"Ду50\" \\ секция Б 😀 ";
        var rectangles = new[]
        {
            new MarkupRedlineRect { Left = -4, Top = 3, Right = -2, Bottom = 1 },
            new MarkupRedlineRect { Left = 1, Top = 2, Right = 5, Bottom = -1 },
        };
        var options = new MarkupRedlineBuildOptions { ArrowCallout = false };
        using var baseline = JsonDocument.Parse(MarkupRedlineJsonBuilder.Build(style, rectangles, 0.25, 0.5, 0.75, 3, 1, 1, options));
        options.LabelText = text;
        using var result = JsonDocument.Parse(MarkupRedlineJsonBuilder.Build(style, rectangles, 0.25, 0.5, 0.75, 3, 1, 1, options, out var arrows));
        var values = result.RootElement.GetProperty("Values").EnumerateArray().ToArray();
        var labels = values.Where(value => value.GetProperty("Type").GetString() == "RedlineText").ToArray();
        Assert.Equal(2, labels.Length);
        Assert.Equal(baseline.RootElement.GetProperty("Values").EnumerateArray().Select(value => value.GetRawText()),
            values.Where(value => value.GetProperty("Type").GetString() != "RedlineText").Select(value => value.GetRawText()));
        for (var index = 0; index < labels.Length; index++)
        {
            Assert.Equal(text, labels[index].GetProperty("Text").GetString());
            Assert.Equal(3, labels[index].GetProperty("Thickness").GetInt32());
            Assert.Equal(new[] { 0.25, 0.5, 0.75 }, labels[index].GetProperty("Color").EnumerateArray().Select(value => value.GetDouble()));
            Assert.Equal(rectangles[index].Left, labels[index].GetProperty("Origin")[0].GetDouble());
            Assert.True(labels[index].GetProperty("Origin")[1].GetDouble() > rectangles[index].Top);
        }
        if (style == "target") Assert.Equal(0, arrows);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void DisabledLabels_KeepDefaultJsonUnchanged(string text)
    {
        var rect = new[] { new MarkupRedlineRect { Left = -1, Top = 1, Right = 1, Bottom = -1 } };
        var baseline = MarkupRedlineJsonBuilder.Build("target", rect, 1, 0, 0, 3, 1, 1);
        Assert.Equal(baseline, MarkupRedlineJsonBuilder.Build("target", rect, 1, 0, 0, 3, 1, 1,
            new MarkupRedlineBuildOptions { LabelText = text }));
        Assert.Null(MarkupLabelTextHelper.Validate(text));
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("труба\nнет")]
    [InlineData("труба\rнет")]
    [InlineData("труба\tнет")]
    [InlineData("труба\0нет")]
    [InlineData("труба\u007fнет")]
    [InlineData("труба\u0085нет")]
    [InlineData("труба\u2028нет")]
    [InlineData("труба\u2029нет")]
    public void InvalidText_IsRejectedEvenWithoutAnyRectangles(string text)
    {
        Assert.Throws<ArgumentException>(() => MarkupLabelTextHelper.Validate(text));
        Assert.Throws<ArgumentException>(() => MarkupRedlineJsonBuilder.Build("target", Array.Empty<MarkupRedlineRect>(),
            1, 0, 0, 3, 1, 1, new MarkupRedlineBuildOptions { LabelText = text }));
    }

    [Fact]
    public void Text_IsBoundedAndRequiresValidUnicode()
    {
        var limit = new string('Ж', MarkupLabelTextHelper.MaxLength);
        Assert.Equal(limit, MarkupLabelTextHelper.Validate(limit));
        Assert.Throws<ArgumentException>(() => MarkupLabelTextHelper.Validate(limit + "Ж"));
        foreach (var invalid in new[] { "\ud800", "\udc00", "\ud800Ж", "Ж\udc00", "\ud800\ud800" })
            Assert.Throws<ArgumentException>(() => MarkupLabelTextHelper.Validate(invalid));
    }

    [Theory]
    [InlineData(new string[] { "Нет трубы", "Нет трубы" }, 2, false)]
    [InlineData(new string[] { }, 0, true)]
    [InlineData(new string[] { "Нет трубы" }, 1, true)]
    [InlineData(new string[] { "Нет трубы", "Другая проблема" }, 1, true)]
    [InlineData(new string[] { "Нет трубы", null }, 1, true)]
    [InlineData(new string[] { "Нет трубы", "Нет трубы", "Другая проблема" }, 2, true)]
    [InlineData(new string[] { "Нет трубы", "Нет трубы", "Нет трубы" }, 3, true)]
    [InlineData(new string[] { "нет трубы", "Нет трубы " }, 0, true)]
    public void Readback_CountsOnlyExactNativeTextAndWarnsOnMissingExtraOrMismatchedLabels(string[] nativeTexts, int matches, bool warn)
    {
        Assert.Equal(matches, MarkupLabelTextHelper.CountReadbackMatches("Нет трубы", nativeTexts, 2, out var warning));
        Assert.Equal(warn, warning != null);
        if (warn)
        {
            Assert.Contains("expected 2", warning);
            Assert.Contains($"found {nativeTexts.Length}", warning);
            Assert.Contains($"matching labelText {matches}", warning);
        }
    }

    [Fact]
    public void Contract_ExposesDisabledDefaultAndPreservesTextAndMeasuredCount()
    {
        var parameter = typeof(NavisworksMarkupTools).GetMethod(nameof(NavisworksMarkupTools.MarkupSelection))!
            .GetParameters().Single(value => value.Name == "labelText");
        Assert.True(parameter.IsOptional);
        Assert.Equal("", parameter.DefaultValue);
        Assert.Null(new MarkupSelectionRequest().LabelText);
        Assert.Null(new MarkupSelectionResponse().LabelCount);
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        const string text = "Нет трубы \"Б\" \\ участок";
        var request = new MarkupSelectionRequest { LabelText = text, Apply = false };
        Assert.Equal(text, JsonSerializer.Deserialize<MarkupSelectionRequest>(JsonSerializer.Serialize(request, options), options)!.LabelText);
        var response = new MarkupSelectionResponse { LabelText = text, LabelCount = 1 };
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(response, options));
        Assert.Equal(text, json.RootElement.GetProperty("label_text").GetString());
        Assert.Equal(1, json.RootElement.GetProperty("label_count").GetInt32());
    }

    [Fact]
    public void Host_ValidatesBeforePreviewAndEffectsAndReadsActualActiveViewAfterSaving()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root,
            "NavisHelper", "Agent", "Services", "DocumentCommandService.Markup.cs"));
        var method = source[..source.IndexOf("public LiveMarkersResponse", StringComparison.Ordinal)];
        var validate = method.IndexOf("MarkupLabelTextHelper.Validate(request.LabelText)", StringComparison.Ordinal);
        var preview = method.IndexOf("if (!apply)", StringComparison.Ordinal);
        var createFolder = method.IndexOf("folderPath, true,", StringComparison.Ordinal);
        var camera = method.IndexOf("ApplyMarkupSelectionCamera(document", StringComparison.Ordinal);
        var save = method.IndexOf("var saved = SaveCurrentViewpoint", StringComparison.Ordinal);
        var readback = method.IndexOf("RedlineJsonSanitizer.ParseCollection(document.ActiveView.GetRedlines())", StringComparison.Ordinal);
        Assert.True(validate >= 0 && validate < preview && preview < createFolder && preview < camera);
        Assert.True(save > camera && readback > save);
        Assert.Contains("values.Any(value => !(value is JObject)", method[readback..]);
        var sanitizer = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Core", "RedlineJsonSanitizer.cs"));
        Assert.Contains("DateParseHandling = DateParseHandling.None", sanitizer);
        Assert.Contains("var root = ParseCollection(json);", sanitizer);
        Assert.Contains("ErrorCodes.SchemaViolation, ex.Message", method[validate..preview]);
        Assert.Contains("(string)value[\"Type\"] == \"RedlineText\"", method[readback..]);
        Assert.Contains("value[\"Text\"]?.Type == JTokenType.String", method[readback..]);
        Assert.Contains("response.LabelCount = null;", method[readback..]);
        Assert.Contains("saved text after reactivation has not been verified", method);
    }
}
