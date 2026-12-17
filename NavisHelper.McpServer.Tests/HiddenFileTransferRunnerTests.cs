using System.Reflection;
using System.Text.Json;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class HiddenFileTransferRunnerTests
{
    [Fact]
    public void ClashTestTransferRootsOnlyIsPerCallAndReachesTheSharedImportRequest()
    {
        var parameter = typeof(NavisworksTransferTools).GetMethod(nameof(NavisworksTransferTools.TransferClashTests))!
            .GetParameters().Single(p => p.Name == "rootsOnly");
        Assert.Equal(false, parameter.DefaultValue);
        Assert.False(new ClashTestsSnapshotImportRequest().RootsOnly);
        var json = JsonSerializer.Serialize(new ClashTestsSnapshotImportRequest { RootsOnly = true });
        Assert.True(JsonSerializer.Deserialize<ClashTestsSnapshotImportRequest>(json)!.RootsOnly);
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper.McpServer", "Tools", "NavisworksTransferTools.cs"));
        Assert.Contains("rootsOnly: rootsOnly", source);
        Assert.Contains("rootsOnly: false", source); // project-data defaults are unchanged
        Assert.Contains("RootsOnly = rootsOnly", source); // common import for hidden, JSON and open sources
    }

    [Fact]
    public void RunnerStartsFromTheResolvedNavisworksDirectory()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper.McpServer", "Services", "HiddenFileTransferRunner.cs"));
        Assert.Contains("WorkingDirectory = navisworksDirectory", source);
    }

    private static NavisworksTransferTools CreateTransferTools(HiddenFileTransferRunner.HiddenTransferExecutor executor) =>
        new(new NavisworksToolContext(new HostBridgeClient(new McpCallLogger()), null, null, null, null), executor);

    private static string CreateTempSourceFile(string root)
    {
        var path = Path.Combine(root, "source.nwd");
        File.WriteAllText(path, "stub");
        return path;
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

    [Fact]
    public async Task ExportFromFileAsync_RefusesConcurrentRunAsBusyAndReleasesGateAfterFailure()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "nh_hidden_gate_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var sourcePath = CreateTempSourceFile(tempRoot);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var request = new HiddenTransferExportRequest { ExportViewpoints = true };
            Task<HiddenTransferExportBundle> firstRun = null;

            try
            {
                firstRun = HiddenFileTransferRunner.ExportFromFileAsync(
                    sourcePath, request, "", "", 0,
                    async (_, _, _, _, _, _) =>
                    {
                        entered.SetResult();
                        await release.Task.ConfigureAwait(false);
                        return new HiddenTransferExportBundle { SourceDocument = sourcePath };
                    },
                    TestContext.Current.CancellationToken);

                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

                var busy = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    HiddenFileTransferRunner.ExportFromFileAsync(
                        sourcePath, request, "", "", 0,
                        (_, _, _, _, _, _) => Task.FromResult(new HiddenTransferExportBundle()),
                        TestContext.Current.CancellationToken));
                Assert.Contains("already running", busy.Message, StringComparison.OrdinalIgnoreCase);
                Assert.StartsWith(ErrorCodes.HostBusy + ":", busy.Message, StringComparison.Ordinal);
            }
            finally
            {
                release.TrySetResult();
                if (firstRun != null)
                    await firstRun;
            }

            Assert.Equal(sourcePath, (await firstRun).SourceDocument);

            await Assert.ThrowsAsync<IOException>(() =>
                HiddenFileTransferRunner.ExportFromFileAsync(
                    sourcePath, request, "", "", 0,
                    (_, _, _, _, _, _) => Task.FromException<HiddenTransferExportBundle>(new IOException("boom")),
                    TestContext.Current.CancellationToken));

            var afterFailure = await HiddenFileTransferRunner.ExportFromFileAsync(
                sourcePath, request, "", "", 0,
                (_, _, _, _, _, _) => Task.FromResult(new HiddenTransferExportBundle { SourceDocument = "ok" }),
                TestContext.Current.CancellationToken);
            Assert.Equal("ok", afterFailure.SourceDocument);

            // A running Datasmith export holds the same gate, so a hidden transfer is refused as busy.
            Assert.True(HiddenFileTransferRunner.RunGate.Wait(0));
            try
            {
                var shared = await Assert.ThrowsAsync<InvalidOperationException>(() => HiddenFileTransferRunner.ExportFromFileAsync(
                    sourcePath, request, "", "", 0, (_, _, _, _, _, _) => throw new InvalidOperationException("executor reached"),
                    TestContext.Current.CancellationToken));
                Assert.StartsWith(ErrorCodes.HostBusy + ":", shared.Message, StringComparison.Ordinal);
            }
            finally
            {
                HiddenFileTransferRunner.RunGate.Release();
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task TransferTools_RefusePackagesLargerThanOneHostFrameBeforeCallingTheHost()
    {
        var tempRoot = Directory.CreateTempSubdirectory("nh_hidden_frame_").FullName;
        try
        {
            var sourcePath = CreateTempSourceFile(tempRoot);
            var oversized = new string('x', ProtocolConstants.MaxFrameLengthBytes);
            var tools = CreateTransferTools((_, _, _, _, _, _) => Task.FromResult(new HiddenTransferExportBundle
            {
                SourceDocument = sourcePath,
                Viewpoints = new() { Package = new SavedViewpointTransferPackage { SourceDocument = oversized } },
            }));

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => tools.TransferSavedViewpoints(
                targetInstanceId: "target-1", sourceFilePath: sourcePath, cancellationToken: TestContext.Current.CancellationToken));
            Assert.StartsWith(ErrorCodes.SchemaViolation + ":", error.Message, StringComparison.Ordinal);
            Assert.Contains("Narrow the transfer", error.Message, StringComparison.Ordinal);

            // Files on disk keep the generous cap: an export-only package may exceed one frame.
            var exportPath = Path.Combine(tempRoot, "big.json");
            NavisworksTransferTools.WriteTransferPackage(exportPath, new SavedViewpointTransferPackage { SourceDocument = oversized }, overwrite: false);
            Assert.Equal(oversized, NavisworksTransferTools.ReadTransferPackage(exportPath).SourceDocument);

            // Clash: the package alone fits with 100 bytes to spare, the full request with a 1000-char set
            // folder does not, and that must be known before any referenced set is imported.
            var clashes = new ClashTestTransferSnapshotPackage
            {
                SourceDocument = string.Empty,
                ReferencedSetsPackage = new SelectionSetTransferPackage { Nodes = { new SelectionSetTransferNode { Name = "set" } } },
            };
            var packageOnly = NavisworksTransferTools.HostRequestBytes(new ClashTestsSnapshotImportRequest { Package = clashes });
            clashes.SourceDocument = new string('x', (int)(NavisworksTransferTools.MaxHostRequestBytes - packageOnly - 100));
            var clashTools = CreateTransferTools((_, _, _, _, _, _) =>
                Task.FromResult(new HiddenTransferExportBundle { SourceDocument = sourcePath, ClashTests = new() { Package = clashes } }));
            var clashError = await Assert.ThrowsAsync<InvalidOperationException>(() => clashTools.TransferClashTests(
                targetInstanceId: "target-1", sourceFilePath: sourcePath, targetSetFolderPath: new string('f', 1000), apply: true,
                cancellationToken: TestContext.Current.CancellationToken));
            Assert.StartsWith(ErrorCodes.SchemaViolation + ":", clashError.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task TransferTools_ForwardTimeoutSecondsAndRejectOutOfRangeValues()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "nh_hidden_timeout_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var sourcePath = CreateTempSourceFile(tempRoot);
            var exportPath = Path.Combine(tempRoot, "out.json");
            var seenTimeouts = new List<int>();
            var tools = CreateTransferTools((_, _, _, _, timeout, _) =>
            {
                seenTimeouts.Add(timeout);
                return Task.FromResult(new HiddenTransferExportBundle
                {
                    SourceDocument = sourcePath,
                    Viewpoints = new SavedViewpointsSnapshotExportResponse { Package = new SavedViewpointTransferPackage() },
                    SelectionSets = new SelectionSetsSnapshotExportResponse { Package = new SelectionSetTransferPackage() },
                    ClashTests = new ClashTestsSnapshotExportResponse { Package = new ClashTestTransferSnapshotPackage() },
                });
            });

            var ct = TestContext.Current.CancellationToken;
            await tools.TransferSavedViewpoints(exportPath: exportPath, sourceFilePath: sourcePath, timeoutSeconds: 1200, cancellationToken: ct);
            await tools.TransferSelectionSets(exportPath: exportPath, sourceFilePath: sourcePath, timeoutSeconds: 1200, cancellationToken: ct);
            await tools.TransferClashTests(exportPath: exportPath, sourceFilePath: sourcePath, timeoutSeconds: 1200, cancellationToken: ct);
            await tools.TransferSavedViewpoints(exportPath: exportPath, sourceFilePath: sourcePath, timeoutSeconds: 0, cancellationToken: ct);

            // transfer_project_data stops after hidden export when a requested bundle part is missing, still proving timeout forwarding.
            var missingPartTools = CreateTransferTools((_, _, _, _, timeout, _) =>
            {
                seenTimeouts.Add(timeout);
                return Task.FromResult(new HiddenTransferExportBundle { SourceDocument = sourcePath });
            });
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                missingPartTools.TransferProjectData(
                    targetInstanceId: "target-1",
                    include: new List<string> { "clash_tests" },
                    sourceFilePath: sourcePath,
                    timeoutSeconds: 1200,
                    cancellationToken: ct));

            Assert.Equal(new[] { 1200, 1200, 1200, 300, 1200 }, seenTimeouts);
            Assert.Throws<ArgumentException>(() => HiddenFileTransferRunner.NormalizeTimeoutSeconds(-1));
            Assert.Throws<ArgumentException>(() => HiddenFileTransferRunner.NormalizeTimeoutSeconds(29));
            Assert.Throws<ArgumentException>(() => HiddenFileTransferRunner.NormalizeTimeoutSeconds(3601));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                tools.TransferSavedViewpoints(exportPath: exportPath, sourceFilePath: sourcePath, timeoutSeconds: 10, cancellationToken: ct));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task TransferProjectData_NullBundlePartThrowsWithoutSecondHiddenRun()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "nh_hidden_nullpart_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var sourcePath = CreateTempSourceFile(tempRoot);
            var runCount = 0;
            var tools = CreateTransferTools((_, _, _, _, _, _) =>
            {
                runCount++;
                return Task.FromResult(new HiddenTransferExportBundle
                {
                    SourceDocument = sourcePath,
                    SelectionSets = new SelectionSetsSnapshotExportResponse { Package = new SelectionSetTransferPackage() },
                    ClashTests = null,
                    Viewpoints = new SavedViewpointsSnapshotExportResponse { Package = new SavedViewpointTransferPackage() },
                });
            });

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                tools.TransferProjectData(
                    targetInstanceId: "target-1",
                    include: new List<string> { "selection_sets", "clash_tests" },
                    sourceFilePath: sourcePath,
                    timeoutSeconds: 600,
                    cancellationToken: TestContext.Current.CancellationToken));

            Assert.Contains("clash tests snapshot", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, runCount);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void TransferTools_DeclareHostCapabilityEffect()
    {
        foreach (var name in new[]
        {
            nameof(NavisworksTransferTools.TransferSavedViewpoints),
            nameof(NavisworksTransferTools.TransferSelectionSets),
            nameof(NavisworksTransferTools.TransferClashTests),
            nameof(NavisworksTransferTools.TransferProjectData),
        })
        {
            var method = typeof(NavisworksTransferTools).GetMethod(name, BindingFlags.Public | BindingFlags.Instance);
            Assert.NotNull(method);
            var capabilities = method!.GetCustomAttribute<ToolCapabilitiesAttribute>();
            Assert.NotNull(capabilities);
            Assert.True((capabilities!.Effects & ToolEffects.Host) != 0, $"{name} must declare ToolEffects.Host");
        }
    }

    [Fact]
    public async Task TransferPathPolicy_RequiresFullyQualifiedJsonAndRefusesUncUnlessOptedIn()
    {
        foreach (var badExport in new[]
        {
            "C:x.txt",
            "C:x.json",
            @"\foo.json",
            "/foo.json",
            @"relative\out.json",
            @"C:\tmp\x.txt",
            @"C:\tmp\x.json.",
            @"\\?\C:\tmp\x.json",
            @"\\.\pipe\x.json",
            @"\??\UNC\server\share\x.json",
            @"\??\C:\tmp\x.json",
            @"\\server\share\out.json",
            "//server/share/out.json",
        })
        {
            Assert.Throws<ArgumentException>(() => NavisworksTransferTools.ResolveFullPath(badExport, "exportPath", allowUnc: false));
        }

        Assert.Throws<ArgumentException>(() =>
            NavisworksTransferTools.WriteJsonPackage("C:x.txt", new SavedViewpointTransferPackage(), overwrite: false));

        var tools = CreateTransferTools((_, _, _, _, _, _) => Task.FromResult(new HiddenTransferExportBundle()));
        var ct = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<ArgumentException>(() =>
            tools.TransferSavedViewpoints(exportPath: "C:x.txt", cancellationToken: ct));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            tools.TransferSelectionSets(exportPath: @"C:\tmp\x.txt", cancellationToken: ct));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            tools.TransferClashTests(exportPath: @"\x.json", cancellationToken: ct));

        var sourceExtensions = new[] { ".nwd", ".nwf", ".nwc" };
        foreach (var uncSource in new[]
        {
            @"\\server\share\model.nwd",
            "//server/share/model.nwd",
            @"/\server\share\model.nwd",
            @"\\?\UNC\server\share\model.nwd",
        })
        {
            var refused = Assert.Throws<ArgumentException>(() => HiddenFileTransferRunner.ValidateSourceFilePath(uncSource, allowUnc: false));
            Assert.Contains(HiddenFileTransferRunner.AllowUncPathsEnvironmentVariable, refused.Message, StringComparison.Ordinal);
            var allowed = HiddenFileTransferRunner.ValidateTransferFilePath(uncSource, "sourceFilePath", sourceExtensions, requireExists: false, allowUnc: true);
            Assert.EndsWith("model.nwd", allowed, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Throws<ArgumentException>(() => HiddenFileTransferRunner.ValidateSourceFilePath(@"\??\UNC\server\share\model.nwd", allowUnc: false));
        Assert.Throws<ArgumentException>(() => HiddenFileTransferRunner.ValidateSourceFilePath(@"\??\UNC\server\share\model.nwd", allowUnc: true));

        Assert.Throws<ArgumentException>(() => HiddenFileTransferRunner.ValidateSourceFilePath(@"\\user@server\share\model.nwd", allowUnc: true));
        Assert.Throws<ArgumentException>(() => HiddenFileTransferRunner.ValidateSourceFilePath(@"\\\server\share\model.nwd", allowUnc: true));
        Assert.Throws<ArgumentException>(() => HiddenFileTransferRunner.ValidateSourceFilePath(@"\\server\model.nwd", allowUnc: true));
        Assert.Throws<ArgumentException>(() => HiddenFileTransferRunner.ValidateSourceFilePath(@"\\?\C:\models\a.nwd", allowUnc: true));

        Assert.True(HiddenFileTransferRunner.ParseAllowUnc("1"));
        Assert.True(HiddenFileTransferRunner.ParseAllowUnc("true"));
        Assert.True(HiddenFileTransferRunner.ParseAllowUnc(" TRUE "));
        Assert.False(HiddenFileTransferRunner.ParseAllowUnc(null));
        Assert.False(HiddenFileTransferRunner.ParseAllowUnc(""));
        Assert.False(HiddenFileTransferRunner.ParseAllowUnc("0"));
        Assert.False(HiddenFileTransferRunner.ParseAllowUnc("false"));
    }
}
