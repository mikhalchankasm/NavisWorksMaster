using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #825 part B (post-2.31 audit Z06-02).
public sealed class HostRebindByPathAcceptanceTests
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private static InstanceDiscoveryRecord Record(string id, string title, string path) => new()
    {
        InstanceId = id,
        NavisworksVersion = "2027",
        DocumentTitle = title,
        DocumentPath = path,
        Pid = 1000,
    };

    // The same file name in another folder is another project: no silent rebind to it.
    [Fact]
    public void Rebind_RefusesTheSameFileNameInAnotherFolder()
    {
        var error = Assert.Throws<HostCallException>(() => HostTargetResolver.ResolveWithRecovery(
            new[] { Record("nw-new", "Plant.nwd", @"D:\ProjectB\Plant.nwd") },
            new HostTargetOptions { InstanceId = "nw-old" },
            string.Empty, JsonOptions, allowAutoRebind: true,
            rememberedDocumentTitle: @"C:\ProjectA\Plant.nwd"));

        Assert.Equal(ErrorCodes.InstanceNotFound, error.ErrorCode);
    }

    [Fact]
    public void Rebind_AcceptsTheSameFullPath()
    {
        var result = HostTargetResolver.ResolveWithRecovery(
            new[] { Record("nw-new", "Plant.nwd", @"C:\ProjectA\Plant.nwd") },
            new HostTargetOptions { InstanceId = "nw-old" },
            string.Empty, JsonOptions, allowAutoRebind: true,
            rememberedDocumentTitle: @"c:\projecta\plant.nwd");

        Assert.Equal("nw-new", result.Record.InstanceId);
    }

    // A host from before this change publishes no path; the title rule still applies to it.
    [Fact]
    public void Rebind_FallsBackToTheTitleWhenNoPathIsPublished()
    {
        var result = HostTargetResolver.ResolveWithRecovery(
            new[] { Record("nw-new", "Plant.nwd", null) },
            new HostTargetOptions { InstanceId = "nw-old" },
            string.Empty, JsonOptions, allowAutoRebind: true,
            rememberedDocumentTitle: "Plant.nwd");

        Assert.Equal("nw-new", result.Record.InstanceId);
    }

    // The client remembers the full path, not the title, for the next rebind.
    [Fact]
    public void Client_RemembersTheDocumentPath()
    {
        Assert.Equal(@"C:\ProjectA\Plant.nwd", HostTargetResolver.DocumentIdentity(Record("x", "Plant.nwd", @"C:\ProjectA\Plant.nwd")));
        Assert.Equal("Plant.nwd", HostTargetResolver.DocumentIdentity(Record("x", "Plant.nwd", "")));
        var discovery = Read("NavisHelper.McpServer", "Services", "HostBridgeClient.Discovery.cs");
        Assert.Contains("HostTargetResolver.DocumentIdentity(record)", discovery, StringComparison.Ordinal);
    }

    // The plugin publishes the document path in its discovery record.
    [Fact]
    public void Plugin_PublishesTheDocumentPath()
    {
        var sources = Directory.GetFiles(Path.Combine(Root(), "NavisHelper", "Agent", "Host"), "AgentHostService*.cs")
            .Select(File.ReadAllText);

        Assert.Contains(sources, source => System.Text.RegularExpressions.Regex.IsMatch(source, @"(?<![\w.])DocumentPath\s*=\s*\w"));
    }

    // host_status shows the rebind warning instead of dropping it.
    [Fact]
    public void HostStatus_CarriesTheRebindWarning()
    {
        var response = new HostStatusResponse();

        HostTargetResolver.TryAppendWarning(response, "rebound");

        Assert.Contains("rebound", response.Warnings);
    }

    private static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return root!.FullName;
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root() }.Concat(parts).ToArray()));
}
