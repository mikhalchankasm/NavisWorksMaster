using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NavisHelper.AI;
using NavisHelper.AutomationRunner;
using Newtonsoft.Json.Linq;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #828 (post-2.31 audit Z08-01, Z08-02, Z08-03, Z08-04).
public sealed class WorkerRunnerAuditAcceptanceTests
{
    // Z08-01: an object named like an ISO date-time stays a string and matches the requested name exactly.
    [Theory]
    [InlineData("2026-12-07T08:00:00Z")]
    [InlineData("2026-12-07T08:00:00.000+03:00")]
    public void ColorParser_KeepsDateShapedNamesAsText(string name)
    {
        var content = new JObject
        {
            ["colors"] = new JArray(new JObject { ["object"] = name, ["color"] = "1,2,3" })
        }.ToString();
        var response = new JObject
        {
            ["choices"] = new JArray(new JObject
            {
                ["finish_reason"] = "stop",
                ["message"] = new JObject { ["content"] = content }
            })
        }.ToString();

        var parsed = OpenRouterColorResponseParser.Parse(response, [name]);

        Assert.True(parsed.IsSuccess, parsed.FailureKind.ToString());
        Assert.Equal("1,2,3", parsed.Colors[name]);
    }

    // Z08-02: a zero-byte output is not a finished Datasmith export.
    [Fact]
    public void FreshExport_RequiresBytes()
    {
        var now = DateTime.UtcNow;

        Assert.False(DatasmithExporter.IsFreshExport(0, true, now, null, 0));
        Assert.True(DatasmithExporter.IsFreshExport(0, true, now, null, 1));
    }

    // Z08-03: the worker reads at most a bounded request, and refuses one over the cap.
    [Fact]
    public async Task WorkerInput_IsBounded()
    {
        var atCap = new string('a', 64);
        var overCap = new string('a', 65);

        Assert.Equal(atCap, await AiWorkerInput.ReadBoundedAsync(new StringReader(atCap), 64));
        await Assert.ThrowsAsync<InvalidDataException>(() => AiWorkerInput.ReadBoundedAsync(new StringReader(overCap), 64));
        // The cap holds across reads, not per read.
        await Assert.ThrowsAsync<InvalidDataException>(() => AiWorkerInput.ReadBoundedAsync(new TrickleReader(overCap), 64));
        Assert.Equal(atCap, await AiWorkerInput.ReadBoundedAsync(new TrickleReader(atCap), 64));
    }

    private sealed class TrickleReader : TextReader
    {
        private readonly string _text;
        private int _position;

        public TrickleReader(string text) => _text = text;

        public override int Read(char[] buffer, int index, int count)
        {
            if (_position >= _text.Length || count == 0)
                return 0;
            buffer[index] = _text[_position++];
            return 1;
        }

        public override Task<int> ReadAsync(char[] buffer, int index, int count) => Task.FromResult(Read(buffer, index, count));

        public override int Peek() => _position < _text.Length ? _text[_position] : -1;

        public override int Read() => _position < _text.Length ? _text[_position++] : -1;
    }

    [Fact]
    public void Worker_UsesTheBoundedReader()
    {
        var program = Read("NavisHelper.AiWorker", "Program.cs");

        Assert.Contains("AiWorkerInput.ReadBoundedAsync(", program, StringComparison.Ordinal);
        Assert.DoesNotContain("ReadToEndAsync()", program, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"\.WaitAsync\(\s*TimeSpan\.From"), program);
    }

    // Z08-04: the Datasmith runner child does not inherit the OpenRouter key.
    [Fact]
    public void DatasmithRunner_DoesNotInheritTheOpenRouterKey()
    {
        var host = Read("NavisHelper", "Agent", "Services", "NavisworksFbxExportHost.cs");
        var start = host.IndexOf("new ProcessStartInfo(DatasmithPanelExportJob.RunnerPath", StringComparison.Ordinal);
        Assert.True(start > 0, "runner start info not found");
        var launch = host.Substring(start, Math.Min(1500, host.Length - start));

        var removal = Regex.Match(launch, @"EnvironmentVariables\.Remove\(\s*(AiWorkerProtocol\.KeyEnvironmentVariable|""OPEN_ROUTER_NW_KEY"")");
        Assert.True(removal.Success, "the runner start info must drop the key");
        var started = launch.IndexOf(".Start()", StringComparison.Ordinal);
        Assert.True(started < 0 || removal.Index < started, "the key must be removed before the process starts");
    }

    private static string Read(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(new[] { root!.FullName }.Concat(parts).ToArray()));
    }
}
