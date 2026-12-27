using System;
using System.IO;
using System.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #1188: the panel's folder "HVAC / Steel" was looked up as folder "Steel" inside "HVAC", so nothing was saved.
public sealed class SavedViewpointFolderPathTests
{
    [Theory]
    [InlineData("HVAC / Steel")]
    [InlineData("A\\B")]
    [InlineData("Plain")]
    public void AFolderNameIsOneSegment(string name) =>
        Assert.Equal(new[] { name }, SavedViewpointFolderPath.FromName(name).Segments);

    [Fact]
    public void ATypedPathIsSplitAndTrimmed()
    {
        Assert.Equal(new[] { "Reports", "HVAC", "Steel" }, SavedViewpointFolderPath.Parse(" Reports/ HVAC \\Steel/").Segments);
        Assert.Empty(SavedViewpointFolderPath.Parse(null).Segments);
        Assert.Empty(SavedViewpointFolderPath.Parse(" / ").Segments);
        Assert.Empty(SavedViewpointFolderPath.FromName("").Segments);
    }

    [Fact]
    public void ThePanelNeverSplitsAFolderName()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        var panel = Directory.GetFiles(Path.Combine(root!.FullName, "NavisHelper", "WPF"), "NavisHelperPanel*.cs")
            .Select(File.ReadAllText).ToList();
        Assert.Contains(panel, source => source.Contains("SavedViewpointFolderPath.FromName(", StringComparison.Ordinal));
        Assert.DoesNotContain(panel, source => source.Contains("SavedViewpointFolderPath.Parse(", StringComparison.Ordinal));
    }
}
