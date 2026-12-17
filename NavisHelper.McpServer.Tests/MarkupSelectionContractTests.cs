using System.Reflection;
using System.Text.Json;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class MarkupSelectionContractTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    [Fact]
    public void Response_RoundTripsBoundedProjectionReportWithStableFields()
    {
        var response = new MarkupSelectionResponse
        {
            WorldBoxProjections = new MarkupWorldBoxProjectionReport
            {
                ViewportWidth = 1600, ViewportHeight = 900, TotalCount = 101,
                Entries = new List<MarkupWorldBoxProjection>
                {
                    new() { SourceIndex = 0, IsPoint = true, Status = "projected", OffFrame = false,
                        CrossesFrame = false, PixelBounds = new double[] { 10.2, 20.3, 10.2, 20.3 },
                        MarkPixelBounds = new double[] { 8, 18, 12, 22 },
                        ArrowTailPixels = new double[] { 40, 20 }, ArrowTipPixels = new double[] { 12, 20 } },
                },
            },
        };
        var serialized = JsonSerializer.Serialize(response, JsonOptions);
        using var json = JsonDocument.Parse(serialized);
        var report = json.RootElement.GetProperty("world_box_projections");
        Assert.Equal(1600, report.GetProperty("viewport_width").GetInt32());
        Assert.Equal(900, report.GetProperty("viewport_height").GetInt32());
        Assert.Equal(101, report.GetProperty("total_count").GetInt32());
        Assert.True(report.GetProperty("truncated").GetBoolean());
        var roundTrip = JsonSerializer.Deserialize<MarkupSelectionResponse>(serialized, JsonOptions).WorldBoxProjections;
        Assert.Equal(response.WorldBoxProjections.Entries[0].ArrowTipPixels, roundTrip.Entries[0].ArrowTipPixels);
        Assert.Null(roundTrip.Entries[0].SkippedReason);
    }

    [Fact]
    public void Request_UsesStableSnakeCasePayloadFields()
    {
        var request = new MarkupSelectionRequest
        {
            Name = "28245 (КП820)",
            ItemId = "sv:0002.0005",
            FolderPath = "MTR/240103-ТХ",
            Source = "current_selection",
            AutoTopView = true,
            FitToSelection = true,
            FitMarginFactor = 0.10,
            EllipseColor = new List<double> { 1, 0, 0 },
            Thickness = 3,
            PaddingFactor = 0.20,
            MinMarkSizeMm = 500,
            MinScreenRadiusPixels = 2,
            MarkStyle = "target",
            ArrowCallout = true,
            ArrowLengthMm = 0,
            TargetCrosshair = false,
            HatchSpacingMm = 500,
            MarkSoloMinSizeMm = 1500,
            MarkMergeGapMm = 1000,
            ClusterBy = SelectionClusterModes.Count,
            ClusterMaxDistanceMm = 10000,
            ClusterTargetSize = 300,
            ClusterCount = 5,
            MaxClusters = 10,
            MaxItemsForClustering = 750,
            Overwrite = true,
            Apply = true,
        };

        using var payload = JsonDocument.Parse(JsonSerializer.Serialize(request, JsonOptions));
        var root = payload.RootElement;

        Assert.Equal("28245 (КП820)", root.GetProperty("name").GetString());
        Assert.Equal("sv:0002.0005", root.GetProperty("item_id").GetString());
        Assert.Equal("MTR/240103-ТХ", root.GetProperty("folder_path").GetString());
        Assert.True(root.GetProperty("auto_top_view").GetBoolean());
        Assert.Equal(0.10, root.GetProperty("fit_margin_factor").GetDouble());
        Assert.Equal(500, root.GetProperty("min_mark_size_mm").GetDouble());
        Assert.Equal(2, root.GetProperty("min_screen_radius_pixels").GetInt32());
        Assert.Equal("target", root.GetProperty("mark_style").GetString());
        Assert.True(root.GetProperty("arrow_callout").GetBoolean());
        Assert.Equal(0, root.GetProperty("arrow_length_mm").GetDouble());
        Assert.False(root.GetProperty("target_crosshair").GetBoolean());
        Assert.Equal(500, root.GetProperty("hatch_spacing_mm").GetDouble());
        Assert.Equal(1500, root.GetProperty("mark_solo_min_size_mm").GetDouble());
        Assert.Equal(1000, root.GetProperty("mark_merge_gap_mm").GetDouble());
        Assert.Equal(10000, root.GetProperty("cluster_max_distance_mm").GetDouble());
        Assert.Equal("count", root.GetProperty("cluster_by").GetString());
        Assert.Equal(300, root.GetProperty("cluster_target_size").GetInt32());
        Assert.Equal(5, root.GetProperty("cluster_count").GetInt32());
        Assert.Equal(10, root.GetProperty("max_clusters").GetInt32());
        Assert.Equal(750, root.GetProperty("max_items_for_clustering").GetInt32());
        Assert.True(root.GetProperty("overwrite").GetBoolean());
        Assert.True(root.GetProperty("apply").GetBoolean());
    }

    [Fact]
    public void Request_RoundTripsWorldBoxes()
    {
        var request = new MarkupSelectionRequest
        {
            Name = "Отсутствует труба",
            MarkStyle = "hatch",
            ClusterBy = SelectionClusterModes.None,
            WorldBoxes = new List<MarkupWorldBox>
            {
                new MarkupWorldBox
                {
                    Min = new SpatialPoint { X = 12000.5, Y = -3400.25, Z = 0 },
                    Max = new SpatialPoint { X = 15500, Y = -3000, Z = 400 },
                },
                new MarkupWorldBox
                {
                    Min = new SpatialPoint { X = -1, Y = -2, Z = -3 },
                    Max = new SpatialPoint { X = 1, Y = 2, Z = 3 },
                },
            },
        };

        using var payload = JsonDocument.Parse(JsonSerializer.Serialize(request, JsonOptions));
        var boxes = payload.RootElement.GetProperty("world_boxes");
        Assert.Equal(2, boxes.GetArrayLength());
        Assert.Equal(12000.5, boxes[0].GetProperty("min").GetProperty("x").GetDouble());
        Assert.Equal(-3400.25, boxes[0].GetProperty("min").GetProperty("y").GetDouble());
        Assert.Equal(400, boxes[0].GetProperty("max").GetProperty("z").GetDouble());
        Assert.Equal(-3, boxes[1].GetProperty("min").GetProperty("z").GetDouble());

        var roundTripped = JsonSerializer.Deserialize<MarkupSelectionRequest>(JsonSerializer.Serialize(request, JsonOptions), JsonOptions);
        Assert.NotNull(roundTripped.WorldBoxes);
        Assert.Equal(2, roundTripped.WorldBoxes.Count);
        Assert.Equal(12000.5, roundTripped.WorldBoxes[0].Min.X);
        Assert.Equal(-3000, roundTripped.WorldBoxes[0].Max.Y);
        Assert.Equal(3, roundTripped.WorldBoxes[1].Max.Z);
    }

    [Fact]
    public void MarkupSelectionTool_ExposesOptionalWorldBoxesParameter()
    {
        var method = typeof(NavisworksMarkupTools).GetMethod(nameof(NavisworksMarkupTools.MarkupSelection));

        var parameter = method!.GetParameters().Single(item => item.Name == "worldBoxes");
        Assert.Equal(typeof(List<MarkupWorldBox>), parameter.ParameterType);
        Assert.True(parameter.IsOptional);
        Assert.Null(parameter.DefaultValue);
        var radius = method.GetParameters().Single(item => item.Name == "minScreenRadiusPixels");
        Assert.Equal(8, radius.DefaultValue);
        var itemId = method.GetParameters().Single(item => item.Name == "itemId");
        Assert.Equal(typeof(string), itemId.ParameterType);
        Assert.Equal("", itemId.DefaultValue);
    }

    [Fact]
    public void Response_RoundTripsMarkupCountsAndWarnings()
    {
        var response = new MarkupSelectionResponse
        {
            Apply = true,
            Name = "28245 (КП820)",
            FolderPath = "MTR/240103-ТХ",
            Path = "MTR/240103-ТХ/28245 (КП820)",
            ItemId = "sv:0002.0005",
            SelectedItemCount = 2,
            MarkStyle = "target",
            ArrowCallout = true,
            ArrowLengthMm = 0,
            TargetCrosshair = false,
            MarkSoloMinSizeMm = 1500,
            MarkMergeGapMm = 1000,
            MarkCount = 1,
            SoloMarkCount = 0,
            MergedMarkCount = 1,
            EllipseCount = 1,
            ArrowCount = 1,
            DroppedClusterCount = 2,
            UncoveredItemCount = 17,
            SkippedItemCount = 0,
            Created = true,
            Warnings = new List<string> { "example" },
        };

        var roundTripped = JsonSerializer.Deserialize<MarkupSelectionResponse>(JsonSerializer.Serialize(response, JsonOptions), JsonOptions);

        Assert.Equal(1, roundTripped.MarkCount);
        Assert.Equal(response.Path, roundTripped.Path);
        Assert.Equal(response.ItemId, roundTripped.ItemId);
        Assert.Equal("target", roundTripped.MarkStyle);
        Assert.Equal(1, roundTripped.MergedMarkCount);
        Assert.Equal(1, roundTripped.EllipseCount);
        Assert.Equal(1, roundTripped.ArrowCount);
        Assert.Equal(2, roundTripped.DroppedClusterCount);
        Assert.Equal(17, roundTripped.UncoveredItemCount);
        Assert.True(roundTripped.ArrowCallout);
        Assert.Equal(0, roundTripped.SkippedItemCount);
        Assert.True(roundTripped.Created);
        Assert.Single(roundTripped.Warnings);
    }

    [Fact]
    public void SectionBoxRequestAndClusterResponse_RoundTripWithStableFields()
    {
        var request = new SectionBoxViewpointRequest
        {
            Name = "28245 — бокс",
            FolderPath = "MTR/240103-ТХ",
            Source = "current_selection",
            BoxOffsetMm = 1500,
            MarkStyle = "target",
            ArrowCallout = true,
            ArrowLengthMm = 0,
            TargetCrosshair = false,
            ClusterBy = SelectionClusterModes.Grid,
            ClusterGridSizeMm = 50000,
            MaxItemsForClustering = 1000,
            Overwrite = true,
            Apply = true,
        };
        var response = new SectionBoxViewpointResponse
        {
            Apply = true,
            Path = "MTR/28245 — бокс",
            ItemId = "sv:0002.0006",
            ClusterCount = 2,
            MarkStyle = "target",
            ArrowCallout = true,
            MarkCount = 3,
            EllipseCount = 3,
            ArrowCount = 3,
            Clusters = new List<SelectionViewpointClusterInfo>
            {
                new()
                {
                    Index = 1,
                    ItemCount = 3,
                    ViewpointName = "28245 — бокс (1)",
                    ViewpointPath = "MTR/240103-ТХ/28245 — бокс (1)",
                    PreviewItemNames = new List<string> { "A", "B" },
                },
            },
        };

        using var requestPayload = JsonDocument.Parse(JsonSerializer.Serialize(request, JsonOptions));
        Assert.Equal(1500, requestPayload.RootElement.GetProperty("box_offset_mm").GetDouble());
        Assert.Equal("grid", requestPayload.RootElement.GetProperty("cluster_by").GetString());
        Assert.Equal(50000, requestPayload.RootElement.GetProperty("cluster_grid_size_mm").GetDouble());
        Assert.Equal(1000, requestPayload.RootElement.GetProperty("max_items_for_clustering").GetInt32());
        Assert.Equal("target", requestPayload.RootElement.GetProperty("mark_style").GetString());
        Assert.True(requestPayload.RootElement.GetProperty("arrow_callout").GetBoolean());
        Assert.True(requestPayload.RootElement.GetProperty("overwrite").GetBoolean());

        var roundTripped = JsonSerializer.Deserialize<SectionBoxViewpointResponse>(JsonSerializer.Serialize(response, JsonOptions), JsonOptions);
        Assert.Equal(2, roundTripped.ClusterCount);
        Assert.Equal(response.Path, roundTripped.Path);
        Assert.Equal(response.ItemId, roundTripped.ItemId);
        Assert.Equal(3, roundTripped.MarkCount);
        Assert.Equal(3, roundTripped.ArrowCount);
        Assert.Single(roundTripped.Clusters);
        Assert.Equal("28245 — бокс (1)", roundTripped.Clusters[0].ViewpointName);
    }

    [Theory]
    [InlineData(" 602 through ж/б platforms ", "602 through ж/б platforms")]
    [InlineData(@" 602 through ж\б platforms ", @"602 through ж\б platforms")]
    [InlineData(" 602  through ж б platforms ", "602  through ж б platforms")]
    public void LeafNames_TrimOnlyAndRoundTripWithoutCollidingWithSanitizedTwin(string input, string expected)
    {
        var name = MarkupViewpointRules.NormalizeName(input);
        Assert.Equal(expected, name);
        var markup = new MarkupSelectionRequest { Name = name, FolderPath = "MTR/Zone A" };
        var section = new SectionBoxViewpointRequest { Name = name, FolderPath = markup.FolderPath };
        Assert.Equal(expected, JsonSerializer.Deserialize<MarkupSelectionRequest>(JsonSerializer.Serialize(markup, JsonOptions), JsonOptions)!.Name);
        Assert.Equal(expected, JsonSerializer.Deserialize<SectionBoxViewpointRequest>(JsonSerializer.Serialize(section, JsonOptions), JsonOptions)!.Name);
        var twin = expected.Replace('/', ' ').Replace('\\', ' ').Replace("  ", " ");
        if (twin == expected) return;
        Assert.Equal(1, ViewpointUpdateRules.FindUniqueExactIndex(new[] { twin, name }, name, out var error));
        Assert.Null(error);
        Assert.Equal(-1, ViewpointUpdateRules.FindUniqueExactIndex(new[] { twin }, name, out error));
        Assert.Equal(ErrorCodes.SavedViewpointNotFound, error);
    }

    [Theory]
    [InlineData(false, 1, "Plan", "MTR", "SavedViewpoint")]
    [InlineData(true, 0, "Plan", "MTR", "SavedViewpoint")]
    [InlineData(true, 2, "Plan", "MTR", "SavedViewpoint")]
    [InlineData(true, 1, "Renamed", "MTR", "SavedViewpoint")]
    [InlineData(true, 1, "plan", "MTR", "SavedViewpoint")]
    [InlineData(true, 1, "Plan", "Moved", "SavedViewpoint")]
    [InlineData(true, 1, "Plan", "MTR", "FolderItem")]
    [InlineData(true, 1, "Plan", "MTR", "SavedAnimation")]
    public void ExplicitTarget_RejectsInvalidInputsEvenForPreview(bool overwrite, int clusters, string name, string folder, string type)
    {
        var preview = new MarkupSelectionRequest { Name = "Plan", FolderPath = "MTR", ItemId = "sv:0000", Apply = false };
        var target = new SavedViewpointItemInfo { Name = name, ParentPath = folder, Type = type };
        Assert.Equal(ErrorCodes.SchemaViolation,
            MarkupViewpointRules.TargetError(overwrite, clusters, preview.Name, preview.FolderPath, target));
    }

    [Fact]
    public void ExplicitTarget_MissingFailsAndDuplicateLabelsCanUseAnExactItem()
    {
        Assert.Equal(ErrorCodes.SavedViewpointNotFound, MarkupViewpointRules.TargetError(true, 1, "Plan", "MTR", null));
        Assert.Equal(-1, ViewpointUpdateRules.FindUniqueExactIndex(new[] { "Plan", "PLAN" }, "Plan", out var error));
        Assert.Equal(ErrorCodes.SavedItemAmbiguous, error);
        var target = new SavedViewpointItemInfo { ItemId = "sv:0000.0001", Name = "Plan", ParentPath = "MTR", Type = "SavedViewpoint" };
        Assert.Null(MarkupViewpointRules.TargetError(true, 1, "Plan", "MTR", target));
    }

    [Fact]
    public void ExplicitTarget_PreflightsBeforeMutationAndBypassesNameResolutionAndAppend()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root,
            "NavisHelper", "Agent", "Services", "DocumentCommandService.Markup.cs"));
        var validate = source.IndexOf("MarkupViewpointRules.TargetError(", StringComparison.Ordinal);
        var preview = source.IndexOf("if (!apply)", StringComparison.Ordinal);
        var camera = source.IndexOf("ApplyMarkupSelectionCamera(document", StringComparison.Ordinal);
        Assert.True(validate >= 0 && preview > validate && camera > preview);
        Assert.Contains("node.Info.ItemId, request.ItemId, StringComparison.Ordinal", source);
        Assert.Contains("overwrite, targetNode?.Item as SavedViewpoint)", source);
        Assert.Contains("targetNode == null && !currentViewWorldBoxes", source);
        Assert.Contains("targetNode == null && currentViewWorldBoxes", source);
        var direct = source.IndexOf("if (target != null)", StringComparison.Ordinal);
        var resolve = source.IndexOf("ValidateMarkupFolder(", direct, StringComparison.Ordinal);
        Assert.Contains("return UpdateMarkupViewpoint(document, target);", source[direct..resolve]);
        Assert.DoesNotContain("AddCopy", source[direct..resolve]);
        var update = source[source.IndexOf("private static SavedViewpointItemInfo UpdateMarkupViewpoint", StringComparison.Ordinal)..
            source.IndexOf("private static void ValidateMarkupFolder", StringComparison.Ordinal)];
        Assert.Contains("LcOpSavedViewsElement.TryUpdateViewCopy(document.State, savedViewpoint)", update);
        Assert.Contains("StableId(savedViewpoint.Guid)", update);
        Assert.DoesNotContain("BuildSavedViewpointNodes", update);
        Assert.DoesNotContain("AddCopy", update);
        Assert.DoesNotContain("savedViewpoint.DisplayName =", update);
        Assert.Null(MarkupViewpointRules.StableId(Guid.Empty));
        var guid = Guid.NewGuid();
        Assert.Equal("sv-guid:" + guid.ToString("D"), MarkupViewpointRules.StableId(guid));
        Assert.Contains("return MarkupViewpointRules.NormalizeName(name)", source);
    }

    [Theory]
    [InlineData("public MarkupSelectionResponse MarkupSelection")]
    [InlineData("public SectionBoxViewpointResponse SectionBoxViewpoint")]
    public void BothSaveTools_ValidateOverwriteBeforePreviewAndReturnActualIdentity(string signature)
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root,
            "NavisHelper", "Agent", "Services", "DocumentCommandService.Markup.cs"));
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        var method = source[start..source.IndexOf("\n        }", start, StringComparison.Ordinal)];
        var validation = method.IndexOf("ValidateOverwriteTargets(targetFolder, viewpointNames)", StringComparison.Ordinal);
        var preview = method.IndexOf("if (!apply)", StringComparison.Ordinal);
        Assert.True(validation >= 0 && preview > validation);
        Assert.DoesNotContain("if (apply && overwrite", method[..preview]);
        Assert.Contains("ValidateMarkupFolder(document.SavedViewpoints.RootItem, folderPath)", method[..preview]);
        Assert.Contains("response.ItemId = saved.ItemId", method);
        Assert.Contains("response.Path = response.Clusters[0].ViewpointPath = saved.Path", method);
        var folder = source[source.IndexOf("private static void ValidateMarkupFolder", StringComparison.Ordinal)..
            source.IndexOf("private static void ValidateOverwriteTargets", StringComparison.Ordinal)];
        Assert.Contains("ViewpointUpdateRules.FindUniqueExactIndex", folder);
        Assert.Contains("children[index] as FolderItem", folder);
    }

    [Fact]
    public void HostCommandName_IsStable()
    {
        Assert.Equal("markup_selection", HostCommandNames.MarkupSelection);
        Assert.Equal("section_box_viewpoint", HostCommandNames.SectionBoxViewpoint);
    }
}
