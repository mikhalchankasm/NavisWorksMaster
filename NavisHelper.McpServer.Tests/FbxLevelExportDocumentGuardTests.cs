using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class FbxLevelExportDocumentGuardTests
{
    private static readonly DateTime T0 = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    private sealed class Node : IFbxTreeNode
    {
        public Node(string name) { Name = name; }
        public string Name { get; }
        public string ClassName => "Model";
        public bool IsHidden => false;
        public IFbxTreeNode? Parent => null;
        public IEnumerable<IFbxTreeNode> Children => Array.Empty<IFbxTreeNode>();
    }

    private sealed class Host : IItemExportHost, IFbxExportDocumentGuard
    {
        public bool Unchanged = true;
        public readonly List<string> Calls = new();
        public string TempFolder => @"D:\temp";
        public bool DocumentUnchanged() => Unchanged;
        public void SetHidden(IReadOnlyList<IFbxTreeNode> nodes, bool hidden) => Calls.Add("visibility");
        public string Export(string path) { Calls.Add("fbx"); return null; }
        public string PublishCopy(string path) { Calls.Add("copy"); return null; }
        public string ExportDatasmith(string sourcePath, string outputPath) => throw new NotSupportedException();
        public void DeleteFile(string path) => Calls.Add("delete");
        public bool FileExists(string path) => false;
        public long FileSize(string path) => 1;
        public long FreeBytes(string folder) => long.MaxValue;
    }

    [Theory]
    [InlineData(ItemExportFormats.Fbx, false)]
    [InlineData(ItemExportFormats.Fbx, true)]
    [InlineData(ItemExportFormats.Datasmith, false)]
    [InlineData(ItemExportFormats.Datasmith, true)]
    [InlineData(ItemExportFormats.Fbx | ItemExportFormats.Datasmith, false)]
    [InlineData(ItemExportFormats.Fbx | ItemExportFormats.Datasmith, true)]
    public void ChangedDocumentFailsBeforeVisibilityOrExport(ItemExportFormats formats, bool exportFirstItem)
    {
        var roots = new IFbxTreeNode[] { new Node("A"), new Node("B") };
        var plan = FbxLevelExportPlan.BuildFromItems(roots, roots, 0, out var error);
        Assert.Null(error);
        var host = new Host();
        var job = FbxLevelExportJob.Start("guard-test", plan, @"D:\out", false, host, null, T0, formats);
        if (exportFirstItem)
        {
            Assert.True(job.Step(host, () => T0.AddSeconds(1)));
            Assert.Contains("visibility", host.Calls);
        }
        var callsBeforeChange = host.Calls.ToArray();
        host.Unchanged = false;

        Assert.False(job.Step(host, () => T0.AddSeconds(2)));

        var status = job.BuildStatus(T0.AddSeconds(3));
        Assert.Equal(FbxLevelExportJobStates.Failed, status.State);
        Assert.Contains("model changed during the export", status.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(exportFirstItem ? 1 : 0, status.ExportedItems);
        Assert.Equal(T0.AddSeconds(2), status.CompletedAtUtc);
        Assert.Equal(callsBeforeChange, host.Calls);
        Assert.False(job.Step(host, () => T0.AddSeconds(4)));
        Assert.Equal(callsBeforeChange, host.Calls);
    }
}
