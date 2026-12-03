using System.Text.Json;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class HiddenFileTransferRunnerTests
{
    [Fact]
    public void ResolveTransferMode_HandlesHiddenFileModesAndConflicts()
    {
        Assert.Equal("file_to_instance", NavisworksTransferTools.ResolveTransferMode("", "target-1", "", "", @"D:\models\a.nwd"));
        Assert.Equal("file_to_instance", NavisworksTransferTools.ResolveTransferMode("", "", "", "", @"D:\models\a.nwf"));
        Assert.Equal("file_to_instance", NavisworksTransferTools.ResolveTransferMode("", "target-1", @"D:\out.json", "", @"D:\models\a.nwd"));
        Assert.Equal("file_to_json", NavisworksTransferTools.ResolveTransferMode("", "", @"D:\out.json", "", @"D:\models\a.nwd"));

        Assert.Throws<ArgumentException>(() => NavisworksTransferTools.ResolveTransferMode("src-1", "target-1", "", "", @"D:\models\a.nwd"));
        Assert.Throws<ArgumentException>(() => NavisworksTransferTools.ResolveTransferMode("", "target-1", "", @"D:\in.json", @"D:\models\a.nwd"));
    }

    [Fact]
    public void ResolveNavisworksDirectory_PrefersRequestedThenFallbackThenNewest()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "nh_hidden_pf_" + Guid.NewGuid().ToString("N"));
        try
        {
            var dir2025 = Path.Combine(tempRoot, "Autodesk", "Navisworks Manage 2025");
            var dir2027 = Path.Combine(tempRoot, "Autodesk", "Navisworks Manage 2027");
            Directory.CreateDirectory(dir2025);
            Directory.CreateDirectory(dir2027);
            File.WriteAllText(Path.Combine(dir2025, "Autodesk.Navisworks.Automation.dll"), "stub");
            File.WriteAllText(Path.Combine(dir2027, "Autodesk.Navisworks.Automation.dll"), "stub");

            Assert.Equal(dir2025, HiddenFileTransferRunner.ResolveNavisworksDirectory("2025", "2027", tempRoot));
            Assert.Equal(dir2025, HiddenFileTransferRunner.ResolveNavisworksDirectory("", "2025", tempRoot));
            Assert.Equal(dir2027, HiddenFileTransferRunner.ResolveNavisworksDirectory("", "", tempRoot));

            Assert.Throws<ArgumentException>(() => HiddenFileTransferRunner.ResolveNavisworksDirectory("2023", "", tempRoot));
            Assert.Throws<FileNotFoundException>(() => HiddenFileTransferRunner.ResolveNavisworksDirectory("2026", "", tempRoot));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ReadAndValidateBundle_AndSweepStaleTempDirectories_WorkSafely()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "nh_hidden_bundle_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var bundlePath = Path.Combine(tempRoot, "bundle.json");
            var bundle = new HiddenTransferExportBundle
            {
                SourceDocument = @"D:\models\source.nwf",
                Viewpoints = new SavedViewpointsSnapshotExportResponse
                {
                    SourceDocument = @"D:\models\source.nwf",
                    ViewpointCount = 3,
                    Package = new SavedViewpointTransferPackage { ViewpointCount = 3 },
                },
            };
            File.WriteAllText(bundlePath, JsonSerializer.Serialize(bundle));

            var loaded = HiddenFileTransferRunner.ReadAndValidateBundle(bundlePath);
            Assert.Equal(@"D:\models\source.nwf", loaded.SourceDocument);
            Assert.NotNull(loaded.Viewpoints);
            Assert.Equal(3, loaded.Viewpoints.ViewpointCount);

            var oldDir = Path.Combine(tempRoot, "NavisHelper-Transfer-" + new string('b', 32));
            var freshDir = Path.Combine(tempRoot, "NavisHelper-Transfer-" + new string('c', 32));
            var unrelatedDir = Path.Combine(tempRoot, "OtherFolder");
            Directory.CreateDirectory(oldDir);
            Directory.CreateDirectory(freshDir);
            Directory.CreateDirectory(unrelatedDir);
            Directory.SetLastWriteTimeUtc(oldDir, DateTime.UtcNow.AddHours(-48));

            Assert.Equal(1, HiddenFileTransferRunner.SweepStaleTempDirectories(tempRoot, DateTime.UtcNow));
            Assert.False(Directory.Exists(oldDir));
            Assert.True(Directory.Exists(freshDir));
            Assert.True(Directory.Exists(unrelatedDir));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
