using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

[Collection("MCP stdio")]
public sealed class ViewDisplaySettingsTests
{
    [Theory]
    [InlineData("plain", 1)]
    [InlineData("graduated", 2)]
    [InlineData("horizon", 4)]
    public void BackgroundRequiresExactOpaqueRgbColorsAndCopiesInput(string mode, int count)
    {
        var colors = Enumerable.Repeat("#aBc123", count).ToArray();
        var request = new ViewDisplaySettingsRequest { Background = new() { Mode = mode, Colors = colors } };
        var plan = ViewDisplaySettingsValidation.Validate(request, true);
        Assert.False(plan.Apply);
        Assert.All(plan.Background.Colors, color => Assert.Equal("#ABC123", color));
        Assert.All(colors, color => Assert.Equal("#aBc123", color));
        plan.Background.Colors[0] = "#FFFFFF";
        Assert.Equal("#aBc123", colors[0]);
        Assert.Null(plan.Lighting);
        Assert.Null(plan.RenderStyle);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("white")]
    [InlineData("#fff")]
    [InlineData("#FFFFFFFF")]
    [InlineData("#12345G")]
    [InlineData("# 12345")]
    [InlineData("#123456 ")]
    public void InvalidColorsAreRejected(string color) => Assert.Throws<ArgumentException>(() =>
        ViewDisplaySettingsValidation.Validate(new() { Background = new() { Mode = "plain", Colors = new[] { color } } }, true));

    [Theory]
    [InlineData("plain", 0)]
    [InlineData("plain", 2)]
    [InlineData("graduated", 1)]
    [InlineData("horizon", 3)]
    [InlineData("image", 1)]
    [InlineData(null, 1)]
    public void InvalidBackgroundShapeIsRejected(string mode, int count) => Assert.Throws<ArgumentException>(() =>
        ViewDisplaySettingsValidation.Validate(new() { Background = new() { Mode = mode, Colors = Enumerable.Repeat("#000000", count).ToArray() } }, true));

    [Fact]
    public void HorizonRejectedWhenContextDoesNotSupportIt() => Assert.Throws<ArgumentException>(() =>
        ViewDisplaySettingsValidation.Validate(new() { Background = new() { Mode = "horizon", Colors = Enumerable.Repeat("#000000", 4).ToArray() } }, false));

    [Theory]
    [InlineData("none")]
    [InlineData("scene_lights")]
    [InlineData("HEADLIGHT")]
    [InlineData("full_lights")]
    public void LightingCanBeChangedIndependently(string lighting)
    {
        var plan = ViewDisplaySettingsValidation.Validate(new() { Lighting = lighting, Apply = true }, false);
        Assert.True(plan.Apply);
        Assert.Equal(lighting.ToLowerInvariant(), plan.Lighting);
        Assert.Null(plan.RenderStyle);
        Assert.Null(plan.Background);
    }

    [Theory]
    [InlineData("full_render")]
    [InlineData("preview")]
    [InlineData("shaded")]
    [InlineData("wireframe")]
    [InlineData("hidden_line")]
    public void RenderStyleCanBeChangedIndependently(string style)
    {
        var plan = ViewDisplaySettingsValidation.Validate(new() { RenderStyle = style }, false);
        Assert.Equal(style, plan.RenderStyle);
        Assert.Null(plan.Lighting);
        Assert.Null(plan.Background);
    }

    [Fact]
    public void EmptyAndUnknownModesAreNotSilentNoOps()
    {
        Assert.Throws<ArgumentException>(() => ViewDisplaySettingsValidation.Validate(new(), true));
        Assert.Throws<ArgumentException>(() => ViewDisplaySettingsValidation.Validate(new() { Lighting = "" }, true));
        Assert.Throws<ArgumentException>(() => ViewDisplaySettingsValidation.Validate(new() { RenderStyle = "realistic" }, true));
        Assert.Throws<ArgumentException>(() => ViewDisplaySettingsValidation.Validate(new() { Lighting = "2" }, true));
    }

    [Fact]
    public void PrimitiveVisibilityValidatesAllTargetsBeforeAnyWrite()
    {
        var changes = new PrimitiveVisibility { Triangles = false, Text = true };
        var request = new ViewDisplaySettingsRequest { Primitives = changes };
        var plan = ViewDisplaySettingsValidation.Validate(request, false);
        changes.Text = null;
        Assert.True(plan.Primitives.Text);
        Assert.Throws<InvalidOperationException>(() => plan.Primitives.Execute(true, i => i < 4 ? true : null,
            _ => throw new Exception("write"), () => false));
        request.Lighting = "none";
        Assert.Throws<ArgumentException>(() => ViewDisplaySettingsValidation.Validate(request, false));
        Assert.Throws<ArgumentException>(() => ViewDisplaySettingsValidation.Validate(new() { Primitives = new() }, false));
    }

    [Fact]
    public void PrimitiveVisibilityDoesNotRetoggleSatisfiedFlags()
    {
        var state = new[] { true, true, false, true, false };
        var desired = new PrimitiveVisibility { Lines = false, Points = true, Text = false };
        var writes = new List<int>();
        void Run(bool apply) => desired.Execute(apply, i => state[i], i => { state[i] = !state[i]; writes.Add(i); }, () => false);
        Run(false);
        Assert.Empty(writes);
        Run(true);
        Run(true);
        Assert.Equal(new[] { 1, 2 }, writes);
        Assert.True(desired.Matches(PrimitiveVisibility.Read(i => state[i])));
        Assert.Equal(new[] { true, false, true, true, false }, state);
    }

    [Fact]
    public void PrimitiveVisibilityStopsOnMismatchOrDeadline()
    {
        var desired = new PrimitiveVisibility { Triangles = false, SnapPoints = false };
        var calls = 0;
        Assert.Throws<OperationCanceledException>(() => desired.Execute(true, _ => true, _ => ++calls, () => true));
        Assert.Throws<InvalidOperationException>(() => desired.Execute(true, _ => true, _ => ++calls, () => false));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void CombinedPlanValidatesAllFields()
    {
        var request = new ViewDisplaySettingsRequest { Lighting = "headlight", RenderStyle = "wireframe",
            Background = new() { Mode = "graduated", Colors = new[] { "#FFFFFF", "#000000" } } };
        var plan = ViewDisplaySettingsValidation.Validate(request, true);
        Assert.Equal("headlight", plan.Lighting);
        Assert.Equal("wireframe", plan.RenderStyle);
        request.Background.Colors[1] = "invalid";
        Assert.Throws<ArgumentException>(() => ViewDisplaySettingsValidation.Validate(request, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GridValidationRejectsInvalidTargetsBeforeAnyWrite(bool apply)
    {
        var state = GridState();
        var writes = 0;
        foreach (var request in new GridDisplaySettings[]
        {
            new(), new() { SystemId = "duplicate" }, new() { SystemId = "system/2" },
            new() { Mode = "0" }, new() { Mode = "invisible" }, new() { Mode = " " },
            new() { SystemId = "system/1", Mode = "Locked", LockedLevelId = "system/0/level/0" },
            new() { LockedLevelId = "system/0/level/9" }
        })
            Assert.Throws<ArgumentException>(() => request.Execute(apply, state, _ => writes++));
        Assert.Throws<ArgumentException>(() => new GridDisplaySettings { Mode = "All" }.Execute(apply, new(), _ => writes++));
        state.Systems[1].LockedLevelId = null;
        Assert.Throws<ArgumentException>(() => new GridDisplaySettings { SystemId = "system/1", Mode = "Locked" }
            .Execute(apply, state, _ => writes++));
        state.ActiveSystemId = null;
        Assert.Throws<ArgumentException>(() => new GridDisplaySettings { Mode = "All" }.Execute(apply, state, _ => writes++));
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData("AboveAndBelow")]
    [InlineData("Above")]
    [InlineData("Below")]
    [InlineData("All")]
    [InlineData("Locked")]
    public void GridPreviewResolvesDuplicateNamesAndApplyUsesTheSamePlan(string mode)
    {
        var state = GridState();
        var request = new ViewDisplaySettingsRequest
        { Grids = new() { SystemId = "system/1", Mode = mode.ToLowerInvariant(), LockedLevelId = "system/1/level/1" } };
        var validated = ViewDisplaySettingsValidation.Validate(request, false);
        request.Grids.SystemId = "invalid";
        var preview = validated.Grids.Execute(false, state, _ => throw new Exception("Preview wrote"));
        GridDisplaySettings written = null;
        var applied = validated.Grids.Execute(true, state, plan => written = plan);
        Assert.Same(applied, written);
        Assert.Equal("system/1", preview.SystemId);
        Assert.Equal(mode, preview.Mode);
        Assert.Equal("system/1/level/1", preview.LockedLevelId);
        Assert.Equal(preview.SystemId, written.SystemId);
        Assert.Equal(preview.Mode, written.Mode);
        Assert.Equal(preview.LockedLevelId, written.LockedLevelId);
        Assert.Equal("system/0", state.ActiveSystemId);
        Assert.Equal("Above", state.Mode);
        var systemOnly = new GridDisplaySettings { SystemId = "system/1" }.Execute(false, state, _ => { });
        Assert.Equal("Above", systemOnly.Mode);
        Assert.Equal("system/1/level/0", systemOnly.LockedLevelId);
        Assert.Equal("system/0", new GridDisplaySettings { Mode = "All" }.Execute(false, state, _ => { }).SystemId);
        foreach (var mixed in new ViewDisplaySettingsRequest[]
        {
            new() { Grids = new(), Navigation = "walk" }, new() { Grids = new(), Background = new() }, new() { Grids = new(), Primitives = new() { Lines = true } },
            new() { Grids = new(), Lighting = "none" }, new() { Grids = new(), RenderStyle = "shaded" }
        })
            Assert.Throws<ArgumentException>(() => ViewDisplaySettingsValidation.Validate(mixed, false));
    }

    private static GridDisplayState GridState() => new()
    {
        ActiveSystemId = "system/0", Mode = "Above", LockedLevelId = "system/0/level/0", ElevationUnits = "Meters",
        Systems = Enumerable.Range(0, 2).Select(s => new GridSystemState
        {
            Id = $"system/{s}", DisplayName = "duplicate", LockedLevelId = $"system/{s}/level/0",
            Levels = Enumerable.Range(0, 2).Select(l => new GridLevelState
            { Id = $"system/{s}/level/{l}", DisplayName = "duplicate", Elevation = 12.5 + l }).ToList()
        }).ToList()
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ViewProfileAndReadOnlyModeExposeTheCorrectTools(bool readOnly)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var client = await McpCatalogResourceTests.ConnectAsync("view", readOnly, timeout.Token);
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        Assert.Contains(tools, tool => tool.Name == "get_view_display_settings");
        Assert.Equal(!readOnly, tools.Any(tool => tool.Name == "set_view_display_settings"));
        if (!readOnly)
        {
            var schema = tools.Single(tool => tool.Name == "set_view_display_settings").ProtocolTool.InputSchema;
            Assert.False(schema.GetProperty("properties").GetProperty("apply").GetProperty("default").GetBoolean());
            Assert.True(schema.GetProperty("properties").TryGetProperty("navigation", out _));
            Assert.True(schema.GetProperty("properties").TryGetProperty("markupTool", out _));
            Assert.True(schema.GetProperty("properties").GetProperty("primitives").GetProperty("properties").TryGetProperty("snapPoints", out _));
            var grids = schema.GetProperty("properties").GetProperty("grids").GetProperty("properties");
            foreach (var field in new[] { "systemId", "mode", "lockedLevelId" }) Assert.True(grids.TryGetProperty(field, out _));
            var background = schema.GetProperty("properties").GetProperty("background").GetProperty("properties");
            Assert.Contains(background.GetProperty("mode").GetProperty("type").EnumerateArray(), type => type.GetString() == "string");
            var colors = background.GetProperty("colors");
            Assert.Contains(colors.GetProperty("type").EnumerateArray(), type => type.GetString() == "array");
            Assert.Equal("string", colors.GetProperty("items").GetProperty("type").GetString());
        }
        var mode = new McpReadOnlyMode(readOnly, McpReadOnlyMode.RegisteredToolMethods());
        Assert.True(mode.IsAllowed("get_view_display_settings"));
        Assert.Equal(!readOnly, mode.IsAllowed("set_view_display_settings"));
    }

    [Theory]
    [InlineData("pan", "CommonPan")]
    [InlineData("zoom", "CommonZoom")]
    [InlineData("zoom_window", "CommonZoomWindow")]
    [InlineData("orbit", "CommonOrbit")]
    [InlineData("free_orbit", "CommonFreeOrbit")]
    [InlineData("constrained_orbit", "CommonConstrainedOrbit")]
    [InlineData("look_around", "CommonLookAround")]
    [InlineData("look_at", "CommonLookAt")]
    [InlineData("walk", "CommonWalk")]
    [InlineData("fly", "NavigateFly")]
    public void NavigationModesHaveExactNativeMappingsAndPreviewWithoutWrites(string mode, string tool)
    {
        var plan = ViewDisplaySettingsValidation.Validate(new() { Navigation = " " + mode.ToUpperInvariant() + " " }, false);
        Assert.Equal(mode, plan.Navigation);
        Assert.False(plan.Apply);
        Assert.Equal(tool, NavigationModes.NativeTool(plan.Navigation));
        Assert.Equal(mode, NavigationModes.FromTool(tool));
        NavigationModes.Execute(plan.Navigation, false, () => throw new Exception("read"), _ => throw new Exception("write"), () => false);
    }

    [Fact]
    public void NavigationIsAStandaloneSetting()
    {
        var request = new ViewDisplaySettingsRequest { Navigation = "walk", Apply = true };
        Assert.True(ViewDisplaySettingsValidation.Validate(request, false).Apply);
        foreach (var mixed in new ViewDisplaySettingsRequest[]
        {
            new() { Navigation = "walk", Lighting = "headlight" },
            new() { Navigation = "walk", RenderStyle = "shaded" },
            new() { Navigation = "walk", Background = new() { Mode = "plain", Colors = new[] { "#FFFFFF" } } },
            new() { Navigation = "walk", Primitives = new() { Lines = false } }
        })
            Assert.Throws<ArgumentException>(() => ViewDisplaySettingsValidation.Validate(mixed, true));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("CommonPan")]
    [InlineData("Select")]
    [InlineData("walk;fly")]
    [InlineData("text")]
    [InlineData("tag")]
    public void UnknownNavigationFailsBeforeAnyWrite(string mode)
    {
        Assert.Throws<ArgumentException>(() => ViewDisplaySettingsValidation.Validate(new() { Navigation = mode, Apply = true }, false));
        foreach (var apply in new[] { false, true })
            Assert.Throws<ArgumentException>(() => NavigationModes.Execute(mode, apply,
                () => throw new Exception("read"), _ => throw new Exception("write"), () => false));
    }

    [Fact]
    public void NavigationApplyReadsNativeToolAndDoesNotRepeatSatisfiedWrites()
    {
        var current = "Select";
        var writes = new List<string>();
        void Apply() => NavigationModes.Execute("walk", true, () => current, tool => { writes.Add(tool); current = tool; }, () => false);
        Apply();
        Apply();
        Assert.Equal(new[] { "CommonWalk" }, writes);
        Assert.Equal("walk", NavigationModes.FromTool(current));
        Assert.Null(NavigationModes.FromTool("Select"));
        Assert.Null(NavigationModes.FromTool("CustomToolPlugin"));
    }

    [Fact]
    public void NavigationMismatchAndCancellationCannotReportVerifiedMode()
    {
        var writes = 0;
        var stopped = false;
        Assert.Throws<InvalidOperationException>(() => NavigationModes.Execute("walk", true,
            () => { stopped = true; return "CommonWalk"; }, _ => ++writes, () => stopped));
        Assert.Equal(0, writes);
        Assert.Throws<InvalidOperationException>(() => NavigationModes.Execute("walk", true,
            () => "NavigateFly", _ => ++writes, () => false));
        Assert.Equal(1, writes);
        Assert.Throws<OperationCanceledException>(() => NavigationModes.Execute("fly", true,
            () => "Select", _ => ++writes, () => true));
        Assert.Equal(1, writes);
        var reads = 0;
        Assert.Throws<OperationCanceledException>(() => NavigationModes.Execute("fly", true,
            () => { ++reads; return "Select"; }, _ => ++writes, () => reads > 0));
        Assert.Equal(1, writes);
    }

    [Theory]
    [InlineData("text", "RedlineText")]
    [InlineData("cloud", "RedlineCloud")]
    [InlineData("ellipse", "RedlineEllipse")]
    [InlineData("freehand", "RedlineFreehand")]
    [InlineData("line", "RedlineLine")]
    [InlineData("polyline", "RedlineLineString")]
    [InlineData("arrow", "RedlineArrow")]
    [InlineData("erase", "RedlineErase")]
    [InlineData("tag", "RedlineTag")]
    public void MarkupToolMappingsPreviewAndIdempotentApply(string mode, string tool)
    {
        var plan = ViewDisplaySettingsValidation.Validate(new() { MarkupTool = " " + mode.ToUpperInvariant() + " " }, false);
        Assert.Equal(mode, plan.MarkupTool);
        Assert.Null(plan.Navigation);
        Assert.False(plan.Apply);
        Assert.Equal(tool, MarkupToolModes.NativeTool(plan.MarkupTool));
        Assert.Equal(mode, MarkupToolModes.FromTool(tool));
        Assert.Null(NavigationModes.FromTool(tool));
        MarkupToolModes.Execute(plan.MarkupTool, false,
            () => throw new Exception("Preview read"), _ => throw new Exception("Preview wrote"), () => false);
        var current = "Select";
        var writes = new List<string>();
        var reads = 0;
        string Read() { ++reads; return current; }
        void Write(string value) { writes.Add(value); current = value; }
        MarkupToolModes.Execute(plan.MarkupTool, true, Read, Write, () => false, current);
        Assert.Equal(1, reads);
        MarkupToolModes.Execute(plan.MarkupTool, true, Read, Write, () => false);
        Assert.Equal(3, reads);
        Assert.Equal(new[] { tool }, writes);
        Assert.Equal(tool, current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarkupToolRejectsEveryMixedSetting(bool apply)
    {
        foreach (var request in new ViewDisplaySettingsRequest[]
        {
            new() { Navigation = "walk" }, new() { Lighting = "headlight" }, new() { RenderStyle = "shaded" },
            new() { Background = new() { Mode = "plain", Colors = new[] { "#FFFFFF" } } },
            new() { Primitives = new() { Lines = false } }, new() { Grids = new() { Mode = "All" } }
        })
        {
            request.MarkupTool = "tag";
            request.Apply = apply;
            Assert.Throws<ArgumentException>(() => ViewDisplaySettingsValidation.Validate(request, true));
        }
        Assert.Equal(apply, ViewDisplaySettingsValidation.Validate(new() { MarkupTool = "tag", Apply = apply }, false).Apply);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("0")]
    [InlineData("RedlineTag")]
    [InlineData("walk")]
    [InlineData("free_hand")]
    [InlineData("linestring")]
    [InlineData("delete")]
    [InlineData("renumber")]
    [InlineData("tag;text")]
    public void InvalidMarkupToolFailsWithoutReadingOrWriting(string mode)
    {
        foreach (var apply in new[] { false, true })
        {
            Assert.Throws<ArgumentException>(() => ViewDisplaySettingsValidation.Validate(new() { MarkupTool = mode, Apply = apply }, false));
            Assert.Throws<ArgumentException>(() => MarkupToolModes.Execute(mode, apply,
                () => throw new Exception("read"), _ => throw new Exception("write"), () => false));
        }
    }

    [Fact]
    public void MarkupToolReadbackDoesNotInferNavigationOrOtherTools()
    {
        Assert.Null(MarkupToolModes.Normalize(null));
        foreach (var tool in new[] { "Select", "CustomToolPlugin", "CommonWalk", "Unknown", "redlinetag", null })
            Assert.Null(MarkupToolModes.FromTool(tool));
        Assert.Equal("walk", NavigationModes.FromTool("CommonWalk"));
        Assert.Null(NavigationModes.FromTool("RedlineTag"));
    }

    [Fact]
    public void MarkupToolMismatchCannotCompleteVerification()
    {
        var writes = 0;
        Assert.Throws<InvalidOperationException>(() => MarkupToolModes.Execute("tag", true,
            () => "RedlineText", _ => ++writes, () => false, "Select"));
        Assert.Equal(1, writes);
        Assert.Throws<InvalidOperationException>(() => MarkupToolModes.Execute("tag", true,
            () => throw new InvalidOperationException("Readback unavailable"), _ => ++writes, () => false, "Select"));
        Assert.Equal(2, writes);
    }

    [Fact]
    public void MarkupToolDeadlineBeforeWritePreventsMutation()
    {
        var writes = 0;
        foreach (var apply in new[] { false, true })
            Assert.Throws<OperationCanceledException>(() => MarkupToolModes.Execute("tag", apply,
                () => throw new Exception("read"), _ => ++writes, () => true, "Select"));
        var stopped = false;
        Assert.Throws<OperationCanceledException>(() => MarkupToolModes.Execute("tag", true,
            () => { stopped = true; return "Select"; }, _ => ++writes, () => stopped));
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData("Select", 1)]
    [InlineData("RedlineTag", 0)]
    public void MarkupToolDeadlineDuringVerificationCannotReportSuccess(string initial, int expectedWrites)
    {
        var stopped = false;
        var writes = 0;
        Assert.Throws<InvalidOperationException>(() => MarkupToolModes.Execute("tag", true,
            () => { stopped = true; return "RedlineTag"; }, _ => ++writes, () => stopped, initial));
        Assert.Equal(expectedWrites, writes);
    }
}
