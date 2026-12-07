using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #826 (post-2.31 audit Z03-02, Z04-09, Z02-05, Z04-05).
public sealed class ItemExportAuditAcceptanceTests
{
    private static readonly DateTime T0 = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    private sealed class Node : IFbxTreeNode
    {
        private readonly List<IFbxTreeNode> _children = new();

        public Node(string name, params Node[] children)
        {
            Name = name;
            _children.AddRange(children);
            foreach (var child in children)
                child.Parent = this;
        }

        public string Name { get; }
        public string ClassName => "Group";
        public bool IsHidden { get; set; }
        public IFbxTreeNode? Parent { get; private set; }
        public IEnumerable<IFbxTreeNode> Children => _children;
    }

    private sealed class GuardedHost : IFbxExportHost, IFbxExportDocumentGuard
    {
        public readonly List<string> Exports = new();
        public bool Unchanged = true;

        public bool DocumentUnchanged() => Unchanged;
        public void SetHidden(IReadOnlyList<IFbxTreeNode> nodes, bool hidden) { foreach (Node node in nodes) node.IsHidden = hidden; }
        public string Export(string path) { Exports.Add(Path.GetFileName(path)); return null; }
        public bool FileExists(string path) => false;
        public long FileSize(string path) => 1;
        public long FreeBytes(string folder) => long.MaxValue;
    }

    // Z03-02: a model appended or removed after the job started stops the job before the next item.
    [Fact]
    public void Job_StopsWhenTheModelChangesUnderIt()
    {
        var roots = new IFbxTreeNode[] { new Node("F1", new Node("A"), new Node("B")), new Node("F2", new Node("C")) };
        var plan = FbxLevelExportPlan.BuildFromItems(roots, roots, 1, out var error);
        Assert.True(error == null, error);
        var host = new GuardedHost();
        var job = FbxLevelExportJob.Start("job-1", plan, @"D:\out", false, host, null, T0);

        Assert.True(job.Step(host, () => T0.AddSeconds(1)));
        Assert.Single(host.Exports);

        host.Unchanged = false;
        job.Step(host, () => T0.AddSeconds(2));

        Assert.Single(host.Exports);
        Assert.Equal(FbxLevelExportJobStates.Failed, job.State);
        Assert.Contains("changed", job.BuildStatus(T0.AddSeconds(3)).ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    // Z03-02: the real host implements the guard.
    [Fact]
    public void NavisworksHost_ImplementsTheDocumentGuard()
    {
        var host = Read("NavisHelper", "Agent", "Services", "NavisworksFbxExportHost.cs");

        Assert.Matches(new Regex(@"class NavisworksFbxExportHost\s*:[^{]*IFbxExportDocumentGuard"), host);
        Assert.Contains("public bool DocumentUnchanged()", host, StringComparison.Ordinal);
    }

    // Z02-05: the FBX is exported to a staging name and moved into place; a failed export leaves the old target.
    [Fact]
    public void NavisworksHost_ExportsToAStagingFile()
    {
        var host = Read("NavisHelper", "Agent", "Services", "NavisworksFbxExportHost.cs");
        var start = host.IndexOf("public string Export(string path, bool overwrite)", StringComparison.Ordinal);
        Assert.True(start > 0, "The exporter must receive the job's overwrite policy");
        var end = host.IndexOf("public bool FileExists(", start, StringComparison.Ordinal);
        var export = host.Substring(start, end - start);

        Assert.Matches(new Regex(@"DriveIOPlugin\(\s*""LcFbxExporterPlugin""\s*,\s*(?!path\b)\w+"), export);
        Assert.Matches(@"FbxOutputFile\.Publish\([^;]*,\s*overwrite\)", export);
        Assert.Contains("File.Delete(", export, StringComparison.Ordinal);

        var job = Read("NavisHelper.Contracts", "FbxLevelExportJob.cs");
        Assert.Matches(@"\.Export\(\s*path\s*,\s*_overwrite\s*\)", job);
    }

    // Z04-09: while a job runs the panel ignores only its own NWD publish; another file opening resets the list.
    [Fact]
    public void Panel_IgnoresOnlyItsOwnPublish()
    {
        var section = Read("NavisHelper", "WPF", "FbxLevelExportSection.cs");
        var start = section.IndexOf("private void OnModelsChanged(", StringComparison.Ordinal);
        Assert.True(start > 0, "OnModelsChanged not found");
        var handler = section.Substring(start, Math.Min(900, section.Length - start));

        Assert.DoesNotMatch(new Regex(@"if \(_running\)\s*return;"), handler);
        Assert.Matches(new Regex(@"if \([^)]*IsPublishingCopy\s*==\s*true\)\s*return;"), handler);
    }

    // Z04-05: the completion status counts items, not files (FBX + Datasmith = two files per item).
    [Theory]
    [InlineData("Resources.resx", "files")]
    [InlineData("Resources.ru.resx", "файл")]
    public void CompletedStatus_SaysItems(string file, string wrongWord)
    {
        var resx = Read("NavisHelper", "Properties", file);
        var value = Regex.Match(resx, @"name=""Panel_Model_FbxCompleted_Status""[^>]*><value>([^<]*)<").Groups[1].Value;

        Assert.NotEmpty(value);
        Assert.DoesNotContain(wrongWord, value, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StagedPublish_EnforcesThePolicyWhenADestinationAppears(bool overwrite)
    {
        // In this race the destination was absent during initial validation but exists at publication.
        var folder = Directory.CreateTempSubdirectory("nh-fbx-publish-");
        try
        {
            var staging = Path.Combine(folder.FullName, "staged.fbx");
            var destination = Path.Combine(folder.FullName, "destination.fbx");
            File.WriteAllText(staging, "new export");
            File.WriteAllText(destination, "other writer");

            var publisher = typeof(FbxLevelExportJob).Assembly.GetType("NavisHelper.Agent.Contracts.FbxOutputFile");
            Assert.NotNull(publisher);
            var publish = publisher.GetMethod("Publish");
            Assert.NotNull(publish);
            if (overwrite)
            {
                publish.Invoke(null, new object[] { staging, destination, true });
                Assert.Equal("new export", File.ReadAllText(destination));
            }
            else
            {
                var failure = Assert.Throws<System.Reflection.TargetInvocationException>(
                    () => publish.Invoke(null, new object[] { staging, destination, false }));
                Assert.IsAssignableFrom<IOException>(failure.InnerException);
                Assert.Equal("other writer", File.ReadAllText(destination));
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("DatasmithExportJobService.cs")]
    [InlineData("HiddenFileTransferRunner.cs")]
    public void AutomationLaunch_StripsTheAiWorkerKeyBeforeStarting(string file)
    {
        var source = Read("NavisHelper.McpServer", "Services", file);
        var startInfo = source.IndexOf("new ProcessStartInfo(", StringComparison.Ordinal);
        Assert.True(startInfo >= 0, "Runner start info not found");
        var launch = source.IndexOf("Process.Start(", startInfo, StringComparison.Ordinal);
        if (launch < 0)
            launch = source.IndexOf(".Start()", startInfo, StringComparison.Ordinal);
        Assert.True(launch > startInfo, "Runner launch not found");
        Assert.Matches(@"startInfo\.Environment(?:Variables)?\.Remove\(\s*(?:" +
            @"AiWorkerProtocol\.KeyEnvironmentVariable|DatasmithExportPlan\.AiWorkerKeyEnvironmentVariable|""OPEN_ROUTER_NW_KEY"")\s*\)",
            source.Substring(startInfo, launch - startInfo));
    }

    private static string Read(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(new[] { root!.FullName }.Concat(parts).ToArray()));
    }
}
