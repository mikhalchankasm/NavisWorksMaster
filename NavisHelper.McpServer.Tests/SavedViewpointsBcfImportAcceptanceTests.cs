using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #773 (slice epsilon-2 of #747): saved_viewpoints_import reads .bcf.
// Host behaviour (viewpoints, section boxes, comments, status write-back, restored view) is checked at L3.
public sealed class SavedViewpointsBcfImportAcceptanceTests
{
    [Fact]
    public void Tool_ExposesAnOptInClashStatusUpdateAndNamesBcf()
    {
        var tool = typeof(NavisworksViewpointTools).GetMethod(nameof(NavisworksViewpointTools.SavedViewpointsImport))!;

        var update = tool.GetParameters().Single(parameter => parameter.Name == "updateClashStatus");
        Assert.Equal(typeof(bool), update.ParameterType);
        Assert.Equal(false, update.DefaultValue);
        Assert.Contains(".bcf", tool.GetCustomAttribute<DescriptionAttribute>()!.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("UpdateClashStatus = updateClashStatus", Read("NavisHelper.McpServer", "Tools", "NavisworksViewpointTools.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void Contracts_CarryTheBcfFields()
    {
        Assert.Equal(typeof(bool?), typeof(SavedViewpointsImportRequest).GetProperty("UpdateClashStatus")!.PropertyType);
        var response = typeof(SavedViewpointsImportResponse);
        Assert.Equal(typeof(string), response.GetProperty("Format")!.PropertyType);
        Assert.Equal(typeof(int), response.GetProperty("BcfTopicCount")!.PropertyType);
        Assert.Equal(typeof(int), response.GetProperty("UpdatedClashStatusCount")!.PropertyType);
        Assert.Equal(typeof(int), response.GetProperty("UnmatchedClashStatusCount")!.PropertyType);
    }

    [Fact]
    public void Host_ReadsThroughTheSafeReaderAndPlannerAndRestoresTheView()
    {
        var host = string.Concat(Directory.GetFiles(Path.Combine(Root(), "NavisHelper", "Agent", "Services"), "DocumentCommandService.Viewpoints.*.cs")
            .Select(File.ReadAllText));

        Assert.Contains("BcfArchiveReader.Read(", host, StringComparison.Ordinal);
        Assert.Contains("BcfImportPlanner.Plan(", host, StringComparison.Ordinal);
        Assert.Contains("ClashDocumentStateService.Capture(", host, StringComparison.Ordinal);
        Assert.Contains("ClashDocumentStateService.RestoreAll(", host, StringComparison.Ordinal);
        Assert.Contains("256L * 1024 * 1024", host, StringComparison.Ordinal);
        var dispatch = host.IndexOf("\".bcf\"", StringComparison.OrdinalIgnoreCase);
        var xmlParse = host.IndexOf("ParseSavedViewpointsXml(inputPath", StringComparison.Ordinal);
        Assert.True(dispatch > 0 && dispatch < xmlParse, "a .bcf path is dispatched before the XML parser runs");
    }

    // Pre-PR review of #773.
    [Fact]
    public void Host_UndoesItsOwnWritesWhenAnImportFailsHalfway()
    {
        var host = string.Concat(Directory.GetFiles(Path.Combine(Root(), "NavisHelper", "Agent", "Services"), "DocumentCommandService.Viewpoints.*.cs")
            .Select(File.ReadAllText));
        var start = host.IndexOf("SavedViewpointsImportResponse ImportBcfViewpoints(", StringComparison.Ordinal);
        // #803 (audit T1): stop at the next member, so the helper's own declaration cannot satisfy the check.
        var bcf = host.Substring(start, host.IndexOf("\n        private ", start + 10, StringComparison.Ordinal) - start);

        Assert.Contains("RemoveImportedBcfItems(", bcf, StringComparison.Ordinal);
    }

    [Fact]
    public void Docs_DescribeTheBcfImport()
    {
        var contracts = Read("docs", "MCP_TOOL_CONTRACTS.md");
        var section = contracts.Substring(contracts.IndexOf("saved_viewpoints_import", StringComparison.Ordinal));
        Assert.Contains(".bcf", section, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("updateClashStatus", section, StringComparison.Ordinal);
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root() }.Concat(parts).ToArray()));

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "NavisHelper.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
