using NavisHelper.Agent.Contracts;
using NavisHelper.AutomationRunner;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class HiddenFileTransferTests
{
    [Fact]
    public void TransferExportArguments_Parse_ValidatesRoundTripAndRejectsBadInputs()
    {
        var jobName = @"Local\NavisHelper-Transfer-" + new string('a', 32);
        var args = new[]
        {
            TransferExportArguments.CommandName,
            "--navisworks-dir", @"C:\Program Files\Autodesk\Navisworks Manage 2026",
            "--source", @"D:\models\project.nwf",
            "--request", @"C:\Temp\request.json",
            "--output", @"C:\Temp\output.json",
            "--overwrite",
            "--job", jobName,
        };

        var parsed = TransferExportArguments.Parse(args, out var error);
        Assert.Null(error);
        Assert.NotNull(parsed);
        Assert.Equal(@"C:\Program Files\Autodesk\Navisworks Manage 2026", parsed.NavisworksDirectory);
        Assert.Equal(@"D:\models\project.nwf", parsed.SourcePath);
        Assert.Equal(@"C:\Temp\request.json", parsed.RequestPath);
        Assert.Equal(@"C:\Temp\output.json", parsed.OutputPath);
        Assert.True(parsed.Overwrite);
        Assert.Equal(jobName, parsed.JobName);
        Assert.Equal(new[] { @"C:\Temp\request.json", @"C:\Temp\output.json", "overwrite" }, parsed.ToPluginParameters());
        Assert.Equal(args, parsed.ToCommandLine());

        var noOverwrite = TransferExportArguments.Parse(new[]
        {
            TransferExportArguments.CommandName,
            "--navisworks-dir", @"C:\Program Files\Autodesk\Navisworks Manage 2026",
            "--source", @"D:\models\project.nwd",
            "--request", @"C:\Temp\request.json",
            "--output", @"C:\Temp\output.json",
        }, out var noOverwriteErr);
        Assert.Null(noOverwriteErr);
        Assert.Equal(new[] { @"C:\Temp\request.json", @"C:\Temp\output.json" }, noOverwrite.ToPluginParameters());

        Assert.Null(TransferExportArguments.Parse(new[]
        {
            TransferExportArguments.CommandName,
            "--navisworks-dir", @"C:\Program Files\Autodesk\Navisworks Manage 2026",
            "--source", @"D:\models\project.nwf",
            "--request", @"C:\Temp\request.json",
            "--output", @"C:\Temp\output.json",
            "--job", @"Local\NavisHelper-Datasmith-" + new string('a', 32),
        }, out var badJobError));
        Assert.Contains("--job", badJobError);

        Assert.Null(TransferExportArguments.Parse(new[]
        {
            TransferExportArguments.CommandName,
            "--navisworks-dir", @"C:\Program Files\Autodesk\Navisworks Manage 2026",
            "--source", @"D:\models\project.rvt",
            "--request", @"C:\Temp\request.json",
            "--output", @"C:\Temp\output.json",
        }, out var badExtError));
        Assert.Contains(".nwd", badExtError);

        Assert.Null(TransferExportArguments.Parse(new[]
        {
            TransferExportArguments.CommandName,
            "--navisworks-dir", @"C:\Program Files\Autodesk\Navisworks Manage 2026",
            "--source", @"models\project.nwd",
            "--request", @"C:\Temp\request.json",
            "--output", @"C:\Temp\output.json",
        }, out var badRelError));
        Assert.Contains("absolute", badRelError);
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
}
