using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator acceptance for #851. Host-native row generation and file publication still require L3.
public sealed class ClashReportRecheckAcceptanceTests
{
    private static readonly Guid TestA = new("10000000-0000-4000-8000-000000000001");
    private static readonly Guid TestB = new("10000000-0000-4000-8000-000000000002");

    [Fact]
    public void ScopeKey_AcceptsContinuationOfTheSameResolvedScope()
    {
        var first = Request();
        var next = Request();
        next.Append = true;
        next.ResultOffset = 100;
        next.Limit = 20;

        var firstKey = ScopeKey(first, "model-1", TestA, TestB);

        Assert.StartsWith("v2|", firstKey, StringComparison.Ordinal);
        Assert.Equal(firstKey, ScopeKey(next, "model-1", TestA, TestB));
        Assert.StartsWith("v1|", ClashReportScopeKey.Build(first), StringComparison.Ordinal);
    }

    [Fact]
    public void ScopeKey_DistinguishesActualModelsAndOrderedTestIdentities()
    {
        var request = Request();
        var baseline = ScopeKey(request, "model-1", TestA, TestB);

        Assert.NotEqual(baseline, ScopeKey(request, "model-2", TestA, TestB));
        Assert.NotEqual(baseline, ScopeKey(request, "model-1", TestA));
        Assert.NotEqual(baseline, ScopeKey(request, "model-1", TestB, TestA));
    }

    [Fact]
    public void ScopeKey_DistinguishesEffectiveSpatialGroupingDistances()
    {
        var first = Request();
        var next = Request();
        next.ClusterDistanceMm = 400;

        Assert.NotEqual(ScopeKey(first, "model-1", TestA), ScopeKey(next, "model-1", TestA));
    }

    [Fact]
    public void ScopeKey_DistinguishesObjectPairDistanceGranularityAndOriginalTestPositions()
    {
        var request = Request();
        request.GroupMode = "object_pair";
        var positions = new[] { 1, 3 };
        var ids = new[] { TestA, TestB };
        var baseline = ClashReportScopeKey.Build(request, "model-1", ids, positions);

        Assert.NotEqual(baseline, ClashReportScopeKey.Build(request, "model-1", ids, new[] { 2, 4 }));
        request.ClusterDistanceMm = 400;
        Assert.NotEqual(baseline, ClashReportScopeKey.Build(request, "model-1", ids, positions));
        request.ClusterDistanceMm = 100;
        request.ArtifactGranularity = "cluster";
        Assert.NotEqual(baseline, ClashReportScopeKey.Build(request, "model-1", ids, positions));
    }

    [Fact]
    public void Report_BindsAppendToResolvedTestsBeforeCreatingArtifacts()
    {
        var service = ReadService("ClashReportService.cs");
        var resolved = service.IndexOf("var matchedTests = ResolveClashTests", StringComparison.Ordinal);
        var currentScope = Regex.Match(service, @"ClashReportScopeKey\.Build\(\s*request\s*,");
        var createsArtifacts = service.IndexOf("Directory.CreateDirectory(outputDirectory", StringComparison.Ordinal);

        Assert.True(resolved >= 0 && currentScope.Success && currentScope.Index > resolved,
            "scope provenance must come from the resolved model and tests");
        Assert.True(createsArtifacts > currentScope.Index, "scope is checked before report files are created");
    }

    [Fact]
    public void Report_InvalidatesScopeOnModelReloadEvenWhenDocumentIsReused()
    {
        var host = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Host", "AgentHostService.Document.cs"));
        var service = ReadService("ClashReportService.cs");

        Assert.Contains("models.CollectionChanged += OnReportModelsChanged;", host, StringComparison.Ordinal);
        Assert.Contains("_trackedReportModels.CollectionChanged -= OnReportModelsChanged;", host, StringComparison.Ordinal);
        Assert.Matches(@"void OnReportModelsChanged\([^)]*\)\s*\{[^}]*if \(!_fbxLevelExportJobService\.IsPublishingCopy\)\s*" +
            @"\{\s*_measureMinDistanceService\.ResetCapture\(\);\s*" +
            @"_commandService\.FailRunningClashReport\(", host);
        Assert.Matches(@"void FailRunningClashReport\([^)]*\)\s*\{\s*_reportDocument\s*=\s*null;\s*_reportDocumentKey\s*=\s*null;", service);
    }

    [Fact]
    public void Report_ChecksHostCancellationAsWellAsItsDedicatedCancelFlag()
    {
        var service = ReadService("ClashReportService.cs");
        var execution = ReadService("DocumentCommandService.Clash.ExecutionSupport.cs");

        Assert.Contains("IsClashReportCancellationRequested(operation)", service, StringComparison.Ordinal);
        Assert.Contains("_clashReportOperations.IsCancellationRequested(operation)", execution, StringComparison.Ordinal);
        Assert.Matches(@"\bHostRequestDeadline\.Current\??\.\s*ShouldStop\b", service + execution);

        AssertCheckpointBefore(service, "ClashReportClusterProcessingService.Process(");
        AssertCheckpointBefore(service, "ClashReportItemProcessingService.Process(");
        Assert.Contains("CompleteClashReportOperation(operation, cancelled", service, StringComparison.Ordinal);
    }

    private static void AssertCheckpointBefore(string service, string nativeProcessing)
    {
        var processing = service.IndexOf(nativeProcessing, StringComparison.Ordinal);
        Assert.True(processing >= 0, "the report processing entry point was not found");
        var preceding = service[..processing];
        Assert.True(preceding.LastIndexOf("IsClashReportCancellationRequested(operation)", StringComparison.Ordinal)
            > preceding.LastIndexOf("foreach", StringComparison.Ordinal), "the report must check for a stop inside its unit loop");
    }

    private static ClashGenerateReportRequest Request() => new()
    {
        TestName = "Services and structure",
        GroupMode = "spatial",
        ClusterDistanceMm = 100,
    };

    private static string ScopeKey(ClashGenerateReportRequest request, string model, params Guid[] testIds)
    {
        // Reflection keeps the acceptance file runnable on the pre-fix branch and pins the versioned API.
        var build = typeof(ClashReportScopeKey).GetMethod("Build",
            new[] { typeof(ClashGenerateReportRequest), typeof(string), typeof(IReadOnlyList<Guid>) });
        Assert.NotNull(build);
        return (string)build.Invoke(null, new object[] { request, model, testIds });
    }

    private static string ReadService(string name) =>
        File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", name));
}
