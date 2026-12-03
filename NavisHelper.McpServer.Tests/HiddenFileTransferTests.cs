using System.Text.Json;
using NavisHelper.Agent.Contracts;
using NavisHelper.AutomationRunner;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class HiddenFileTransferTests
{
    [Fact]
    public void TransferExportArguments_Parse_ValidatesRoundTripAndRejectsBadInputs()
    {
        var jobName = @"Local\NavisHelper-Transfer-" + new string('a', 32);
        var built = HiddenFileTransferRunner.BuildRunnerArguments(
            @"C:\Program Files\Autodesk\Navisworks Manage 2026",
            @"D:\models\project.nwf",
            @"C:\Temp\request.json",
            @"C:\Temp\output.json",
            jobName);

        var parsed = TransferExportArguments.Parse(built.ToArray(), out var error);
        Assert.Null(error);
        Assert.NotNull(parsed);
        Assert.Equal(@"C:\Program Files\Autodesk\Navisworks Manage 2026", parsed.NavisworksDirectory);
        Assert.Equal(@"D:\models\project.nwf", parsed.SourcePath);
        Assert.Equal(@"C:\Temp\request.json", parsed.RequestPath);
        Assert.Equal(@"C:\Temp\output.json", parsed.OutputPath);
        Assert.True(parsed.Overwrite);
        Assert.Equal(jobName, parsed.JobName);
        Assert.Equal(new[] { @"C:\Temp\request.json", @"C:\Temp\output.json", "overwrite" }, parsed.ToPluginParameters());

        // Reject non-transfer job name
        var badJob = HiddenFileTransferRunner.BuildRunnerArguments(
            @"C:\Program Files\Autodesk\Navisworks Manage 2026",
            @"D:\models\project.nwf",
            @"C:\Temp\request.json",
            @"C:\Temp\output.json",
            @"Local\NavisHelper-Datasmith-" + new string('a', 32));
        Assert.Null(TransferExportArguments.Parse(badJob.ToArray(), out var badJobError));
        Assert.Contains("--job", badJobError);

        // Reject non-Navisworks source extension
        var badExt = HiddenFileTransferRunner.BuildRunnerArguments(
            @"C:\Program Files\Autodesk\Navisworks Manage 2026",
            @"D:\models\project.rvt",
            @"C:\Temp\request.json",
            @"C:\Temp\output.json");
        Assert.Null(TransferExportArguments.Parse(badExt.ToArray(), out var badExtError));
        Assert.Contains(".nwd", badExtError);

        // Reject relative paths
        var badRel = HiddenFileTransferRunner.BuildRunnerArguments(
            @"C:\Program Files\Autodesk\Navisworks Manage 2026",
            @"models\project.nwd",
            @"C:\Temp\request.json",
            @"C:\Temp\output.json");
        Assert.Null(TransferExportArguments.Parse(badRel.ToArray(), out var badRelError));
        Assert.Contains("absolute", badRelError);
    }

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
    public void HiddenTransferExportHelper_ValidatesRequestAndBundle()
    {
        Assert.NotNull(HiddenTransferExportHelper.ValidateRequest(null));
        Assert.NotNull(HiddenTransferExportHelper.ValidateRequest(new HiddenTransferExportRequest { Schema = "bad" }));
        Assert.NotNull(HiddenTransferExportHelper.ValidateRequest(new HiddenTransferExportRequest { Version = 2, ExportViewpoints = true }));
        Assert.NotNull(HiddenTransferExportHelper.ValidateRequest(new HiddenTransferExportRequest()));
        Assert.Null(HiddenTransferExportHelper.ValidateRequest(new HiddenTransferExportRequest { ExportClashTests = true }));

        Assert.NotNull(HiddenTransferExportHelper.ValidateBundle(null));
        Assert.NotNull(HiddenTransferExportHelper.ValidateBundle(new HiddenTransferExportBundle { Schema = "bad" }));
        Assert.NotNull(HiddenTransferExportHelper.ValidateBundle(new HiddenTransferExportBundle { Version = 99 }));
        Assert.Null(HiddenTransferExportHelper.ValidateBundle(new HiddenTransferExportBundle()));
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

            // Stale temp directory sweep only removes old NavisHelper-Transfer-<32hex> dirs
            var oldDir = Path.Combine(tempRoot, "NavisHelper-Transfer-" + new string('b', 32));
            var freshDir = Path.Combine(tempRoot, "NavisHelper-Transfer-" + new string('c', 32));
            var unrelatedDir = Path.Combine(tempRoot, "OtherFolder");
            Directory.CreateDirectory(oldDir);
            Directory.CreateDirectory(freshDir);
            Directory.CreateDirectory(unrelatedDir);
            Directory.SetLastWriteTimeUtc(oldDir, DateTime.UtcNow.AddHours(-48));

            var swept = HiddenFileTransferRunner.SweepStaleTempDirectories(tempRoot, DateTime.UtcNow);
            Assert.Equal(1, swept);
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
