using System.Reflection;
using System.Security.Cryptography;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Host;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class TimelinerToolsTests
{
    [Theory]
    [InlineData(nameof(TimelinerTools.TimelinerListTasks), HostCommandNames.TimelinerListTasks, false)]
    [InlineData(nameof(TimelinerTools.TimelinerExportCsv), HostCommandNames.TimelinerExportCsv, true)]
    public void SchemasCapabilitiesAndGuardsAgree(string methodName, string command, bool writes)
    {
        var method = typeof(TimelinerTools).GetMethod(methodName)!;
        var capabilities = method.GetCustomAttribute<ToolCapabilitiesAttribute>()!;
        Assert.Equal(writes ? ToolEffects.Files : ToolEffects.None, capabilities.Effects);
        Assert.True(capabilities.RequiresHost && capabilities.RequiresDocument);
        Assert.True(HostCommandEffects.IsKnown(command));
        Assert.Equal(writes, HostCommandEffects.RequiresApproval(command));
        Assert.False(HostRequestPolicy.IsRequestGateBypassCommand(command));
        Assert.False(HostRequestPolicy.IsOperationStatusPollCommand(command));
        Assert.Equal(!writes, new McpReadOnlyMode(true, [method]).IsAllowed(command));
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToArray();
        var names = methods.Select(McpReadOnlyMode.ToolName).ToArray();
        Assert.Contains(command, McpToolProfile.Resolve("reports", names).ToolNames);
        Assert.DoesNotContain(command, McpToolProfile.Resolve("core", names).ToolNames);
        var schema = McpServerTool.Create(method, _ => throw new InvalidOperationException()).ProtocolTool.InputSchema;
        var fields = writes
            ? new[] { "outputPath", "apply", "overwrite", "expectedSha256", "instanceId", "navisworksVersion" }
            : new[] { "offset", "limit", "nameContains", "taskType", "status", "indexPath", "expectedSha256", "enabled",
                "instanceId", "navisworksVersion" };
        Assert.Equal(fields.Order(), schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        var required = schema.TryGetProperty("required", out var value)
            ? value.EnumerateArray().Select(p => p.GetString()).ToArray() : [];
        Assert.Equal(writes ? new[] { "outputPath" } : Array.Empty<string>(), required);
        if (writes)
        {
            Assert.Equal(false, method.GetParameters().Single(p => p.Name == "apply").DefaultValue);
            Assert.Equal(false, method.GetParameters().Single(p => p.Name == "overwrite").DefaultValue);
        }
    }

    [Fact]
    public void FingerprintsFiltersAndDatesSurviveBothProtocolSerializers()
    {
        var digest = new string('a', 64);
        var list = new TimelinerListRequest { NameContains = "Секция", IndexPath = "0/1", ExpectedSha256 = digest, Enabled = false };
        var export = new TimelinerExportRequest { OutputPath = "report.csv", ExpectedSha256 = digest, Apply = true };
        var settings = HostRequestJsonParser.CreateJsonSettings();
        T Decode<T>(string command, T payload)
        {
            var envelope = HostRequestEnvelope.Build("id", "instance", command, 1000, payload, "session", null);
            var data = HostRequestJsonParser.ParseRequestObject(envelope)["payload"]!;
            return data.ToObject<T>(Newtonsoft.Json.JsonSerializer.Create(settings))!;
        }
        var decoded = Decode(HostCommandNames.TimelinerListTasks, list);
        Assert.False(decoded.Enabled);
        Assert.Equal(list.NameContains, decoded.NameContains);
        Assert.Equal(list.IndexPath, decoded.IndexPath);
        Assert.Equal(digest, decoded.ExpectedSha256);
        var request = Decode(HostCommandNames.TimelinerExportCsv, export);
        Assert.True(request.Apply);
        Assert.False(request.Overwrite);
        Assert.Equal(digest, request.ExpectedSha256);
        var date = "2026-10-05T10:23:45.1234567+03:00";
        var result = new TimelinerListResponse { Available = true, ScheduleSha256 = digest, Tasks = [new() { PlannedStart = date }] };
        var wire = Newtonsoft.Json.JsonConvert.SerializeObject(result, settings);
        var page = System.Text.Json.JsonSerializer.Deserialize<TimelinerListResponse>(wire, HostBridgeClient.RequestJsonOptions)!;
        Assert.Equal(date, Assert.Single(page.Tasks).PlannedStart);
        Assert.Equal(digest, page.ScheduleSha256);
    }

    [Fact]
    public void FilteredPagedListFingerprintAuthorizesOnlyIdenticalCompleteExport()
    {
        var snapshot = TimelinerReader.Read(new { Timeliner = new { Tasks = new[] { Task("=root", Task("child")), Task("other") } } });
        Assert.True(snapshot.Available);
        var digest = TimelinerCsv.Fingerprint(snapshot);
        var page = TimelinerQuery.List(snapshot, new TimelinerListRequest { Limit = 1 }, digest);
        var filtered = TimelinerQuery.List(snapshot, new TimelinerListRequest { NameContains = "CHILD", ExpectedSha256 = digest }, digest);
        Assert.True(page.HasMore);
        Assert.Equal(1, page.NextOffset);
        var next = TimelinerQuery.List(snapshot, new TimelinerListRequest { Offset = 1, Limit = 1, ExpectedSha256 = digest }, digest);
        Assert.Equal("0/0", Assert.Single(next.Tasks).IndexPath);
        Assert.Equal(3, filtered.TotalTaskCount);
        Assert.Single(filtered.Tasks);
        Assert.Equal(page.ScheduleSha256, filtered.ScheduleSha256);
        var path = Path.Combine(Path.GetTempPath(), "timeliner-" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            var preview = TimelinerCsv.Export(snapshot, new TimelinerExportRequest { OutputPath = path });
            Assert.False(preview.Applied || preview.Verified || File.Exists(path));
            Assert.Equal(filtered.ScheduleSha256, preview.Sha256);
            Assert.Equal(3, preview.TaskCount);
            Assert.Throws<ArgumentException>(() => TimelinerCsv.Export(snapshot, new TimelinerExportRequest { OutputPath = path, Apply = true }));
            var apply = new TimelinerExportRequest { OutputPath = path, Apply = true, ExpectedSha256 = filtered.ScheduleSha256 };
            snapshot.Tasks[2].Name = "changed";
            Assert.Throws<InvalidDataException>(() => TimelinerCsv.Export(snapshot, apply));
            Assert.False(File.Exists(path));
            Assert.Throws<InvalidOperationException>(() => TimelinerQuery.List(snapshot,
                new TimelinerListRequest { Offset = page.NextOffset.Value, ExpectedSha256 = digest }, TimelinerCsv.Fingerprint(snapshot)));
            snapshot.Tasks[2].Name = "other";
            var result = TimelinerCsv.Export(snapshot, apply);
            Assert.True(result.Applied && result.Verified);
            var bytes = File.ReadAllBytes(path);
            Assert.Equal(result.FileSizeBytes, bytes.LongLength);
            Assert.Equal(digest, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void MissingModuleReturnsUnavailableWithoutWriting()
    {
        var snapshot = TimelinerReader.Read(new object());
        var list = TimelinerQuery.List(snapshot, new TimelinerListRequest(), null);
        var export = TimelinerCsv.Export(snapshot, new TimelinerExportRequest { Apply = true });
        Assert.False(list.Available || export.Available || export.Applied || export.Verified);
        Assert.NotEmpty(list.Reason);
        Assert.NotEmpty(export.Reason);
        Assert.Null(list.ScheduleSha256);
        Assert.Null(export.Sha256);
    }

    private static object Task(string name, params object[] children) => new
    {
        DisplayName = name, DisplayId = "", SynchronizationId = "", SimulationTaskTypeName = "Construct",
        TaskStatus = "Planned", IsEnabled = true, PlannedStartDate = (DateTime?)null, PlannedEndDate = (DateTime?)null,
        ActualStartDate = (DateTime?)null, ActualEndDate = (DateTime?)null, ProgressPercent = (double?)null,
        TotalCost = (double?)null, Children = children,
    };
}
