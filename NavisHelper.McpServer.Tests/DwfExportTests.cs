using System.Text.Json.Nodes;
using System.IO.Compression;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class DwfExportTests : IDisposable
{
    private static readonly byte[] Dwf = Package();
    private static byte[] Package()
    {
        using var output = new MemoryStream();
        output.Write("(DWF V06.00)"u8);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
        using (var manifest = zip.CreateEntry("manifest.xml").Open())
            manifest.Write("<Manifest/>"u8);
        return output.ToArray();
    }
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("nh-dwf-");
    private string Target => Path.Combine(_folder.FullName, "model.dwf");
    private SaveDocumentAsRequest Request => new() { Path = Target, ExportDwf = true, Overwrite = true };
    private static Action<string> Exporter(Action<string> write) => DwfExport.CreateExporter(new FakeSdk(write))!;

    [Fact]
    public void DwfOptionDefaultsOffAndTravelsInContract()
    {
        var method = McpReadOnlyMode.RegisteredToolMethods().Single(candidate => candidate.Name == "SaveDocumentAs");
        var tool = McpServerTool.Create(method, _ => throw new InvalidOperationException("not invoked"));
        var schema = JsonNode.Parse(tool.ProtocolTool.InputSchema.GetRawText())!;
        Assert.False(schema["properties"]!["exportDwf"]!["default"]!.GetValue<bool>());
        Assert.Null(new SaveDocumentAsRequest().ExportDwf);
        var json = System.Text.Json.JsonSerializer.Serialize(Request);
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<SaveDocumentAsRequest>(json)!.ExportDwf);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public void DwfExtensionDoesNotOptIn(bool? optIn)
    {
        var request = Request;
        request.ExportDwf = optIn;
        Assert.Throws<ArgumentException>(() => DwfExport.Export(request, "", Exporter(_ => Assert.Fail("SDK called"))));
    }

    [Theory]
    [InlineData(true, "")]
    [InlineData(false, "2018")]
    [InlineData(false, "invalid")]
    public void NwdOptionsAreRejected(bool embedTextures, string version)
    {
        var request = Request;
        request.EmbedTextures = embedTextures;
        request.FileVersion = version;
        Assert.Throws<ArgumentException>(() => DwfExport.Export(request, "", Exporter(_ => Assert.Fail("SDK called"))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative.dwf")]
    [InlineData(@"C:relative.dwf")]
    [InlineData(@"\root-relative.dwf")]
    [InlineData(@"\\?\C:\model.dwf")]
    [InlineData("model.dwfx")]
    [InlineData("model.nwd")]
    [InlineData("bad?.dwf")]
    [InlineData("CON.dwf")]
    [InlineData("COM².dwf")]
    [InlineData("LPT1.dwf")]
    [InlineData("bad.dwf:stream.dwf")]
    [InlineData("bad\0.dwf")]
    [InlineData("model.dwf ")]
    [InlineData("missing/model.dwf")]
    public void InvalidPathsNeverReachSdk(string path)
    {
        var request = Request;
        request.Path = path == "relative.dwf" || path.Length == 0 ? path : Path.Combine(_folder.FullName, path);
        Assert.ThrowsAny<ArgumentException>(() => DwfExport.Export(request, "", Exporter(_ => Assert.Fail("SDK called"))));
        Assert.Empty(_folder.GetFiles());
    }

    [Fact]
    public void SourcePathAndOverwriteAreGuarded()
    {
        File.WriteAllText(Target, "original");
        var export = Exporter(_ => Assert.Fail("SDK called"));
        Assert.Throws<ArgumentException>(() => DwfExport.Export(Request, Target.ToUpperInvariant(), export));
        var request = Request;
        request.Overwrite = false;
        Assert.Throws<ArgumentException>(() => DwfExport.Export(request, "", export));
        Assert.Equal("original", File.ReadAllText(Target));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SuccessPublishesValidatedBytesAndMetadata(bool existing)
    {
        if (existing) File.WriteAllText(Target, "original");
        var response = DwfExport.Export(Request, "", Exporter(staged =>
        {
            Assert.Equal(".dwf", Path.GetExtension(staged));
            Assert.NotEqual(Target, staged);
            File.WriteAllBytes(staged, Dwf);
        }));
        Assert.Equal(Target, response.Path);
        Assert.Equal("dwf", response.Format);
        Assert.Equal(Dwf.Length, response.FileSizeBytes);
        Assert.Equal(existing, response.Overwritten);
        Assert.False(response.Published);
        Assert.False(response.TexturesEmbedded);
        Assert.Null(response.FileVersion);
        Assert.Equal(Dwf, File.ReadAllBytes(Target));
        Assert.Single(_folder.GetFiles());
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("empty")]
    [InlineData("header")]
    [InlineData("short")]
    [InlineData("invalid")]
    [InlineData("exception")]
    [InlineData("argumentException")]
    [InlineData("unavailable")]
    public void FailedSdkPreservesTargetAndCleansStaging(string failure)
    {
        File.WriteAllText(Target, "original");
        var export = failure == "unavailable" ? DwfExport.CreateExporter(new object()) : Exporter(staged =>
        {
            if (failure == "missing") return;
            File.WriteAllText(staged, failure == "empty" ? "" : failure == "header" ? "(DWF V06.00)" : failure == "short" ? "(DWF V06.00)X" : "PK invalid DWF");
            if (failure == "exception") throw new InvalidOperationException("SDK failure");
            if (failure == "argumentException") throw new ArgumentException("SDK failure");
        });
        var error = Assert.ThrowsAny<Exception>(() => DwfExport.Export(Request, "", export));
        if (failure == "exception") Assert.IsType<InvalidOperationException>(error);
        else if (failure == "unavailable") Assert.IsType<NotSupportedException>(error);
        else Assert.IsAssignableFrom<IOException>(error);
        Assert.Equal("original", File.ReadAllText(Target));
        Assert.Single(_folder.GetFiles());
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void CancellationOrDeadlineBeforeSdkAfterSdkOrBeforePublicationPreservesTarget(int stopCheck, bool expire)
    {
        File.WriteAllText(Target, "original");
        using var cancellation = new CancellationTokenSource();
        var checks = 0;
        var called = false;
        using var deadline = HostRequestDeadline.Begin(100, () =>
        {
            if (++checks < stopCheck) return 0;
            if (expire) return 100;
            cancellation.Cancel();
            return 0;
        }, cancellation.Token);
        Assert.Throws<OperationCanceledException>(() => DwfExport.Export(Request, "", Exporter(staged =>
        {
            called = true;
            File.WriteAllBytes(staged, Dwf);
        })));
        Assert.Equal(stopCheck > 1, called);
        Assert.Equal("original", File.ReadAllText(Target));
        Assert.Single(_folder.GetFiles());
    }

    [Fact]
    public void FileIdentityProtectsAliasesAndConcurrentUpdates()
    {
        File.WriteAllText(Target, "original");
        Assert.Throws<ArgumentException>(() => DwfExport.Export(Request, "source.dwf",
            Exporter(_ => Assert.Fail("SDK called")), _ => "1:2:3/size/time"));
        Assert.Throws<IOException>(() => DwfExport.Export(Request, "", Exporter(staged =>
        {
            File.WriteAllBytes(staged, Dwf);
            File.WriteAllText(Target, "other");
        }), File.ReadAllText));
        Assert.Equal("other", File.ReadAllText(Target));
        Assert.Single(_folder.GetFiles());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DestinationRacePreservesCompetingWriter(bool overwrite)
    {
        var request = Request;
        request.Overwrite = overwrite;
        Assert.Throws<IOException>(() => DwfExport.Export(request, "", Exporter(staged =>
        {
            File.WriteAllBytes(staged, Dwf);
            File.WriteAllText(Target, "other");
        })));
        Assert.Equal("other", File.ReadAllText(Target));
        Assert.Single(_folder.GetFiles());
    }

    public sealed class FakeSdk(Action<string> export)
    {
        public void ExportAsDwf(string path) => export(path);
    }

    public void Dispose() => _folder.Delete(true);
}
