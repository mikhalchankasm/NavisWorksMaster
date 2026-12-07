using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NavisHelper.Agent.Host;
using Newtonsoft.Json.Linq;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #822 (post-2.31 audit Z01-01, Z01-02, Z01-03).
public sealed class HostDispatchAuditAcceptanceTests
{
    private static JArray Rows(int offset, int count) =>
        new JArray(Enumerable.Range(offset, count).Select(index => new JObject { ["index"] = index }));

    // Z01-01: clash_list_clusters pages count clusters in result_offset / next_result_offset.
    [Fact]
    public void TrimmingClusters_RepairsTheirCursor()
    {
        var page = new JObject
        {
            ["result_offset"] = 10,
            ["returned_cluster_count"] = 4,
            ["next_result_offset"] = 14,
            ["has_more_clusters"] = false,
            ["clusters"] = Rows(10, 4),
        };

        Assert.True(HostReplyArrayTrimmer.TrimLargestArray(page));

        Assert.Equal(2, ((JArray)page["clusters"]!).Count);
        Assert.Equal(12, (int)page["next_result_offset"]!);
        Assert.Equal(2, (int)page["returned_cluster_count"]!);
        Assert.True((bool)page["has_more_clusters"]!);
    }

    // Z01-01: clash_list_tests pages use offset / next_offset.
    [Fact]
    public void TrimmingTests_RepairsTheirCursor()
    {
        var page = new JObject
        {
            ["offset"] = 20,
            ["returned_test_count"] = 8,
            ["next_offset"] = 28,
            ["has_more_tests"] = false,
            ["tests"] = Rows(20, 8),
        };

        Assert.True(HostReplyArrayTrimmer.TrimLargestArray(page));

        Assert.Equal(4, ((JArray)page["tests"]!).Count);
        Assert.Equal(24, (int)page["next_offset"]!);
        Assert.Equal(4, (int)page["returned_test_count"]!);
        Assert.True((bool)page["has_more_tests"]!);
    }

    // Z01-01: clash_root_matrix omits next_offset on the last page; a trim must still give a cursor.
    [Fact]
    public void TrimmingTheLastRootMatrixPage_AddsACursor()
    {
        var page = new JObject
        {
            ["offset"] = 0,
            ["returned_pair_count"] = 6,
            ["pairs_truncated"] = false,
            ["pairs"] = Rows(0, 6),
        };

        Assert.True(HostReplyArrayTrimmer.TrimLargestArray(page));

        Assert.Equal(3, ((JArray)page["pairs"]!).Count);
        Assert.Equal(3, (int)page["next_offset"]!);
        Assert.Equal(3, (int)page["returned_pair_count"]!);
        Assert.True((bool)page["pairs_truncated"]!);
    }

    // Z01-01: a clash_generate_report reply has the same cluster fields except has_more_clusters, and its
    // next_result_offset counts processed results; trimming its cluster rows must not move it.
    [Fact]
    public void TrimmingAReportReply_LeavesItsProgressCursor()
    {
        var page = new JObject
        {
            ["result_offset"] = 0,
            ["next_result_offset"] = 40,
            ["returned_cluster_count"] = 6,
            ["clusters"] = Rows(0, 6),
        };

        Assert.True(HostReplyArrayTrimmer.TrimLargestArray(page));

        Assert.Equal(40, (int)page["next_result_offset"]!);
        Assert.Null(page["has_more_clusters"]);
        Assert.Equal(((JArray)page["clusters"]!).Count, (int)page["returned_cluster_count"]!);
    }

    // Z01-02: a request cancelled while it waited for the UI thread fails before the command runs.
    [Fact]
    public void Dispatch_ChecksCancellationBeforeTheCommandRuns()
    {
        var dispatch = Read("NavisHelper", "Agent", "Host", "AgentHostService.Dispatch.cs");
        var start = dispatch.IndexOf("object payload = InvokeOnUiThread<object>(() =>", StringComparison.Ordinal);
        Assert.True(start > 0, "UI dispatch lambda not found");
        var end = dispatch.IndexOf("RefreshDiscoveryFile(document);", start, StringComparison.Ordinal);
        Assert.True(end > start, "RefreshDiscoveryFile not found in the lambda");
        var beforeCommand = dispatch.Substring(start, end - start);

        Assert.Matches(@"if \(operationLease != null && operationLease\.Token\.IsCancellationRequested\)\s*"
            + @"throw new AgentCommandException\(ErrorCodes\.OperationCancelled", beforeCommand);
    }

    // Z01-03: a failed start rolls back what it opened, and the discovery file is written last.
    [Theory]
    [InlineData("public void Start(SynchronizationContext")]
    [InlineData("public void Start(Control uiControl)")]
    public void Start_UsesTheSharedTransaction(string signature)
    {
        var lifecycle = Read("NavisHelper", "Agent", "Host", "AgentHostService.Lifecycle.cs").Replace("\r\n", "\n");
        var start = lifecycle.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature + " not found");
        var end = lifecycle.IndexOf("\n        p", start + signature.Length, StringComparison.Ordinal);
        Assert.Contains("StartCore(", lifecycle.Substring(start, end - start), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("private void StartCore(")]
    public void Start_RollsBackAndPublishesDiscoveryLast(string signature)
    {
        var lifecycle = Read("NavisHelper", "Agent", "Host", "AgentHostService.Lifecycle.cs").Replace("\r\n", "\n");
        var start = lifecycle.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature + " not found");
        var end = lifecycle.IndexOf("\n        p", start + signature.Length, StringComparison.Ordinal);
        var body = lifecycle.Substring(start, (end > start ? end : lifecycle.Length) - start);

        Assert.Matches(@"catch\s*\{\s*RollbackFailedStart\(\);\s*throw;", body);
        var listener = body.LastIndexOf("StartListener();", StringComparison.Ordinal);
        var discovery = body.IndexOf("WriteDiscoveryFile(", StringComparison.Ordinal);
        Assert.True(listener > 0 && discovery > listener, "the discovery file must be written after the listeners start");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("write")]
    [InlineData("drain")]
    public void CommittedClose_SchedulesExitAfterAttemptingReply(string? failingStep)
    {
        var helper = typeof(HostReplyArrayTrimmer).Assembly.GetType("NavisHelper.Agent.Host.CloseNavisworksReplyDelivery");
        Assert.NotNull(helper);
        var method = helper.GetMethod("Deliver", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(method);
        var deliver = method.CreateDelegate<Action<Action, Action, Action>>();
        var steps = new List<string>();
        var failure = new IOException("The client disconnected.");

        void Attempt(string step)
        {
            steps.Add(step);
            if (step == failingStep)
                throw failure;
        }

        var error = Record.Exception(() => deliver(() => Attempt("write"), () => Attempt("drain"), () => steps.Add("exit")));

        if (error != null)
            Assert.Same(failure, error);
        var expected = failingStep == "write" ? new[] { "write", "exit" } : new[] { "write", "drain", "exit" };
        Assert.Equal(expected, steps);
    }

    [Fact]
    public void Dispatch_RecordsCommittedCloseBeforeItsReplyDelivery()
    {
        var dispatch = Read("NavisHelper", "Agent", "Host", "AgentHostService.Dispatch.cs");
        var completion = Regex.Match(dispatch, @"\bRecordOperationCompleted\s*\(");
        var delivery = Regex.Match(dispatch, @"\bCloseNavisworksReplyDelivery\s*\.\s*Deliver\s*\(");

        Assert.True(delivery.Success, "close response delivery must use the tested helper");
        Assert.True(completion.Success && completion.Index < delivery.Index, "history must record the committed command before reply delivery");
    }

    private static string Read(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(new[] { root!.FullName }.Concat(parts).ToArray()));
    }
}
