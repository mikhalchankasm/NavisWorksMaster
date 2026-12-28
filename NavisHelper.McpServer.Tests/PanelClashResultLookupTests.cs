using System;
using System.IO;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #1234: a nested scan over the results of a large test is quadratic.
// The panel is not compiled into this project, so these are source checks anchored to the methods.
public sealed class PanelClashResultLookupTests
{
    [Theory]
    [InlineData("NavisHelperPanel.Clash.PreviewState.cs", "private void LoadClashResultsFromChildren(")]
    [InlineData("NavisHelperPanel.Clash.PreviewState.cs", "private void EnsureSelectedClashRowFreshForPreview(")]
    [InlineData("NavisHelperPanel.Clash.cs", "private void RestoreCachedClashGroups(")]
    public void ResultMembership_IsCheckedWithASet(string file, string method)
    {
        var body = Method(file, method);
        Assert.Contains("ClashVirtualGroupMembershipHelper.CreateReferenceSet(", body, StringComparison.Ordinal);
        Assert.DoesNotContain("object.ReferenceEquals(", body, StringComparison.Ordinal);
    }

    private static string Method(string file, string signature)
    {
        var source = Read(file);
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature + " not found");
        var end = source.IndexOf("\n        private ", start + signature.Length, StringComparison.Ordinal);
        return source.Substring(start, (end > start ? end : source.Length) - start);
    }

    private static string Read(string file)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(root!.FullName, "NavisHelper", "WPF", file)).Replace("\r\n", "\n");
    }
}
