using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class FbxLevelExportOverwriteTests
{
    private sealed class Node : IFbxTreeNode
    {
        public string Name => "Item";
        public string ClassName => "Group";
        public bool IsHidden => false;
        public IFbxTreeNode? Parent => null;
        public IEnumerable<IFbxTreeNode> Children => Array.Empty<IFbxTreeNode>();
    }

    private sealed class Host : IFbxExportHost, IFbxExportOverwriteHost
    {
        public bool? ReceivedOverwrite;
        public string ExportedPath;
        public void SetHidden(IReadOnlyList<IFbxTreeNode> nodes, bool hidden) { }
        public string Export(string path) => throw new InvalidOperationException("Legacy export must not be used.");
        public string Export(string path, bool overwrite)
        {
            ReceivedOverwrite = overwrite;
            ExportedPath = path;
            return null;
        }
        public bool FileExists(string path) => false;
        public long FileSize(string path) => 1;
        public long FreeBytes(string folder) => long.MaxValue;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JobPassesOverwritePolicyToCapableHost(bool overwrite)
    {
        var roots = new IFbxTreeNode[] { new Node() };
        var plan = FbxLevelExportPlan.BuildFromItems(roots, roots, 0, out var error);
        Assert.Null(error);
        var host = new Host();
        var now = DateTime.UtcNow;
        var job = FbxLevelExportJob.Start("overwrite-job", plan, @"D:\out", overwrite, host, null, now);

        job.Step(host, () => now);

        Assert.Equal(overwrite, host.ReceivedOverwrite);
        Assert.Equal(Path.Combine(@"D:\out", plan.Items[0].FileName), host.ExportedPath);
        Assert.Equal(FbxLevelExportJobStates.Completed, job.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StagedPublishCreatesAbsentDestination(bool overwrite)
    {
        var folder = Directory.CreateTempSubdirectory("nh-fbx-publish-");
        var staging = Path.Combine(folder.FullName, "staged.fbx");
        var destination = Path.Combine(folder.FullName, "destination.fbx");
        try
        {
            File.WriteAllText(staging, "export");

            FbxOutputFile.Publish(staging, destination, overwrite);

            Assert.Equal("export", File.ReadAllText(destination));
            Assert.False(File.Exists(staging));
        }
        finally
        {
            File.Delete(staging);
            File.Delete(destination);
            folder.Delete();
        }
    }
}
