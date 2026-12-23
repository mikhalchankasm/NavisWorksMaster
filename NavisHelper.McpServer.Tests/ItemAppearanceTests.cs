using System.Reflection;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #360, from real modelling work: no tool showed whether an item's colour or
// transparency was an override or its original material, so copying colours between an
// .nwd and an .nwf was done from screenshots; and nothing reset the appearance of given
// items (model_color_scheme reset only undoes its own scheme), so the user pressed Reset
// Appearance in the ribbon. item_appearance reads; reset_appearance resets in one step.
public sealed class ItemAppearanceTests
{
    [Theory]
    [InlineData(0.0, 0)]
    [InlineData(0.16, 16)]
    [InlineData(0.162, 16)]
    [InlineData(1.0, 100)]
    [InlineData(-0.2, 0)]
    [InlineData(1.7, 100)]
    public void TransparencyIsAWholePercent(double transparency, int expected)
    {
        Assert.Equal(expected, ItemAppearanceRules.ToPercent(transparency));
    }

    [Theory]
    [InlineData(1.0, 0.0, 0.0, "#FF0000")]
    [InlineData(0.0, 0.5, 1.0, "#0080FF")]
    [InlineData(0.6667, 0.7059, 0.7451, "#AAB4BE")]
    [InlineData(1.2, -0.1, 0.0, "#FF0000")]
    public void ColoursAreSrgbHex(double r, double g, double b, string expected)
    {
        Assert.Equal(expected, ItemAppearanceRules.ToHex(r, g, b));
    }

    [Theory]
    [InlineData("#AAB4BE", "#aab4be", false)]
    [InlineData("#AAB4BE", "#AAB4BF", true)]
    [InlineData(null, null, false)]
    [InlineData("#AAB4BE", null, true)]
    public void ColourDifferenceIgnoresCase(string a, string b, bool expected)
    {
        Assert.Equal(expected, ItemAppearanceRules.ColorDiffers(a, b));
    }

    [Fact]
    public void ExactlyOneTargetIsRequired()
    {
        Assert.Contains("useSelection", ItemAppearanceRules.DescribeTargetError(null, null), StringComparison.Ordinal);
        Assert.Contains("not both", ItemAppearanceRules.DescribeTargetError(new List<string> { "h1" }, true), StringComparison.Ordinal);
        Assert.Null(ItemAppearanceRules.DescribeTargetError(new List<string> { "h1" }, null));
        Assert.Null(ItemAppearanceRules.DescribeTargetError(new List<string>(), true));
        Assert.Contains("useSelection", ItemAppearanceRules.DescribeTargetError(new List<string> { " " }, false), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, 50)]
    [InlineData(0, 1)]
    [InlineData(10, 10)]
    [InlineData(5000, 500)]
    public void MaxItemsIsBounded(int? value, int expected)
    {
        Assert.Equal(expected, ItemAppearanceRules.ClampMaxItems(value));
    }

    [Fact]
    public void ContractsCarryOriginalAndCurrent()
    {
        var info = new ItemAppearanceInfo
        {
            OriginalColorHex = "#AAB4BE", OriginalTransparency = 16,
            CurrentColorHex = "#FF0000", CurrentTransparency = 16,
            ColorOverridden = true, TransparencyOverridden = false,
        };
        var response = new ItemAppearanceResponse { ItemCount = 1, OverriddenItemCount = 1, Truncated = false };
        response.Items.Add(info);
        Assert.Single(response.Items);
        Assert.Empty(response.Warnings);

        var reset = new ResetAppearanceResponse { Apply = true, ItemCount = 3, OverriddenItemCount = 2, ResetItemCount = 2 };
        Assert.Equal(2, reset.ResetItemCount);
        Assert.Empty(reset.Warnings);
        Assert.True(new ResetAppearanceRequest { UseSelection = true, Apply = true }.Apply);
        Assert.Equal(20, new ItemAppearanceRequest { MaxItems = 20 }.MaxItems);
    }

    [Fact]
    public void HostCommandsAreNamedAndTagged()
    {
        Assert.Equal("item_appearance", HostCommandNames.ItemAppearance);
        Assert.Equal("reset_appearance", HostCommandNames.ResetAppearance);
    }

    [Fact]
    public void ReadIsReadOnlyAndResetIsADryRunFirstWrite()
    {
        var read = Tool("ItemAppearance", out var readMethod);
        Assert.Equal("item_appearance", read.ProtocolTool.Name);
        Assert.Equal(ToolEffects.None, readMethod.GetCustomAttribute<ToolCapabilitiesAttribute>()!.Effects);
        Assert.Contains("override", read.ProtocolTool.Description ?? "", StringComparison.OrdinalIgnoreCase);

        var reset = Tool("ResetAppearance", out var resetMethod);
        Assert.Equal("reset_appearance", reset.ProtocolTool.Name);
        Assert.Equal(ToolEffects.Document, resetMethod.GetCustomAttribute<ToolCapabilitiesAttribute>()!.Effects);
        var schema = JsonNode.Parse(reset.ProtocolTool.InputSchema.GetRawText())!;
        Assert.False(schema["properties"]!["apply"]!["default"]!.GetValue<bool>());
        Assert.False(schema["properties"]!["resetAllTemporary"]!["default"]!.GetValue<bool>());
        Assert.False(schema["properties"]!["resetAllPermanent"]!["default"]!.GetValue<bool>());
        Assert.Contains("resetAllTemporary", reset.ProtocolTool.Description ?? "", StringComparison.Ordinal);
        Assert.Contains("model_color_scheme", reset.ProtocolTool.Description ?? "", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public void TemporaryResetRequiresExplicitApplyAndNeverCountsGeometry(bool? apply)
    {
        var calls = new List<string>();
        var request = new ResetAppearanceRequest { ResetAllTemporary = true, Apply = apply };
        var result = ItemAppearanceRules.ResetTemporary(request, false,
            () => calls.Add("checkpoint"), () => calls.Add("reset"));
        Assert.True(result.ResetAllTemporary);
        Assert.Equal(apply == true, result.TemporaryResetApplied);
        Assert.Null(result.ItemCount);
        Assert.Null(result.OverriddenItemCount);
        Assert.Equal(0, result.TargetItemCount);
        Assert.Equal(0, result.ResetItemCount);
        Assert.Contains(result.Warnings, w => w.Contains("entire document", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, w => w.Contains("saved viewpoints", StringComparison.Ordinal));
        Assert.Equal(apply == true ? new[] { "checkpoint", "reset" } : Array.Empty<string>(), calls);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "handle")]
    [InlineData(false, " ")]
    public void MixedTargetsCannotTriggerAGlobalWrite(bool selection, string? handle)
    {
        var request = new ResetAppearanceRequest
        {
            ResetAllTemporary = true, Apply = true, UseSelection = selection,
            MatchHandles = handle == null ? null : new List<string> { handle },
        };
        Assert.NotNull(ItemAppearanceRules.TemporaryTargetError(request.MatchHandles, selection));
        Assert.Throws<ArgumentException>(() => ItemAppearanceRules.ResetTemporary(request, false, () => { }, FailWrite));
    }

    [Fact]
    public void PermanentDocumentResetPreviewsAndRequiresExplicitUnmixedApply()
    {
        var request = new ResetAppearanceRequest { ResetAllPermanent = true };
        var preview = ItemAppearanceRules.ResetPermanent(request, true, FailWrite, FailWrite);
        Assert.True(preview.ResetAllPermanent);
        Assert.False(preview.PermanentResetApplied);
        Assert.Null(preview.ItemCount);
        Assert.Contains(preview.Warnings, warning => warning.Contains("clash_reset_isolation"));
        request.Apply = true;
        Assert.Throws<InvalidOperationException>(() => ItemAppearanceRules.ResetPermanent(request, true, FailWrite, FailWrite));
        Assert.Throws<OperationCanceledException>(() => ItemAppearanceRules.ResetPermanent(request, false,
            () => throw new OperationCanceledException(), FailWrite));
        var calls = 0;
        var result = ItemAppearanceRules.ResetPermanent(request, false, () => { }, () => calls++);
        Assert.True(result.PermanentResetApplied);
        Assert.False(result.TemporaryResetApplied);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void PermanentDocumentResetRejectsMixedTargets(bool temporary, bool selection, bool handles)
    {
        var request = new ResetAppearanceRequest
        {
            Apply = true, ResetAllPermanent = true, UseSelection = selection, ResetAllTemporary = temporary
        };
        if (handles) request.MatchHandles.Add("one");
        Assert.Throws<ArgumentException>(() => ItemAppearanceRules.ResetPermanent(request, false, FailWrite, FailWrite));
        Assert.Throws<ArgumentException>(() => ItemAppearanceRules.ResetTemporary(request, false, FailWrite, FailWrite));
    }

    [Fact]
    public void TemporaryResetRefusesImplicitScopeAndActiveIsolation()
    {
        var request = new ResetAppearanceRequest { Apply = true };
        Assert.Throws<ArgumentException>(() => ItemAppearanceRules.ResetTemporary(request, false, () => { }, FailWrite));
        request.ResetAllTemporary = true;
        var blocked = Assert.Throws<InvalidOperationException>(() => ItemAppearanceRules.ResetTemporary(request, true, () => { }, FailWrite));
        Assert.Contains("clash_reset_isolation", blocked.Message, StringComparison.Ordinal);
        request.Apply = false;
        var preview = ItemAppearanceRules.ResetTemporary(request, true, () => { }, FailWrite);
        Assert.Contains(preview.Warnings, w => w.Contains("clash_reset_isolation", StringComparison.Ordinal));
    }

    [Fact]
    public void CancellationAndNativeErrorsNeverReportTemporaryResetSuccess()
    {
        var request = new ResetAppearanceRequest { ResetAllTemporary = true, Apply = true };
        Assert.Throws<OperationCanceledException>(() => ItemAppearanceRules.ResetTemporary(
            request, false, () => throw new OperationCanceledException(), FailWrite));
        Assert.Throws<IOException>(() => ItemAppearanceRules.ResetTemporary(
            request, false, () => { }, () => throw new IOException()));
    }

    private static void FailWrite() => throw new Exception("unexpected native reset");

    [Fact]
    public void ResetPreviewResolvesExplicitTargetsWithoutGeometryOrMaterials()
    {
        var result = ItemAppearanceRules.PrepareReset(new[] { "root", "root", "other" }, false,
            _ => throw new Exception("geometry visited"), _ => throw new Exception("material read"),
            () => { }, out var geometry);
        Assert.Equal(2, result.TargetItemCount);
        Assert.Null(result.ItemCount);
        Assert.Null(result.OverriddenItemCount);
        Assert.Equal(0, result.ResetItemCount);
        Assert.Empty(geometry);
    }

    [Fact]
    public void ResetApplyExpandsOnlyExplicitTargetsAndDeduplicatesGeometry()
    {
        var result = ItemAppearanceRules.PrepareReset(new[] { "root", "leaf" }, true,
            node => node == "root" ? new[] { "leaf", "second" } : new[] { node },
            node => node == "leaf", () => { }, out var geometry);
        Assert.Equal(2, result.TargetItemCount);
        Assert.Equal(2, result.ItemCount);
        Assert.Equal(1, result.OverriddenItemCount);
        Assert.Equal(new[] { "leaf", "second" }, geometry);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResetPreparationHonoursCancellationAndDeadlineAfterMaterialRead(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        long elapsed = 0;
        using var deadline = HostRequestDeadline.Begin(10, () => elapsed, cancellation.Token);
        Assert.Throws<OperationCanceledException>(() => ItemAppearanceRules.PrepareReset(new[] { "root" }, true,
            _ => new[] { "leaf" }, _ => { if (cancel) cancellation.Cancel(); else elapsed = 10; return true; },
            () => { if (HostRequestDeadline.Current.ShouldStop) throw new OperationCanceledException(); }, out _));
    }

    [Fact]
    public void ResetPreparationChecksDuringExpansionBeforeReadingMaterials()
    {
        var stop = false;
        IEnumerable<string> Expand(string _)
        {
            stop = true;
            yield return "leaf";
        }
        Assert.Throws<OperationCanceledException>(() => ItemAppearanceRules.PrepareReset(new[] { "root" }, true,
            Expand, _ => throw new Exception("material read after cancellation"),
            () => { if (stop) throw new OperationCanceledException(); }, out _));
    }

    [Fact]
    public void ThePluginResetsPermanentMaterialsInOneTransaction()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "ItemAppearanceService.cs"));
        Assert.Contains("ResetPermanentMaterials(", service, StringComparison.Ordinal);
        Assert.Contains("BeginTransaction(", service, StringComparison.Ordinal);
        Assert.Contains("ItemAppearanceRules.", service, StringComparison.Ordinal);
    }

    private static McpServerTool Tool(string methodName, out MethodInfo method)
    {
        method = McpReadOnlyMode.RegisteredToolMethods().Single(candidate => candidate.Name == methodName);
        return McpServerTool.Create(method, _ => throw new InvalidOperationException("not invoked"));
    }
}
