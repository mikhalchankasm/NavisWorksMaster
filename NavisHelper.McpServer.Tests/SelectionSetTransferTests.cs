using System.IO;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class SelectionSetTransferTests
{
    [Theory]
    [InlineData("LcRevitData_Element", "Element", "LcRevitPropertyElementId", "Id", "Equal", true)]
    [InlineData("Element ID", "Element ID", "Value", "Value", "Equal", true)]
    [InlineData("LcOpDwgEntityAttrib", "AutoCAD", "LcOpDwgEntityHandle", "Entity Handle", "Equal", true)]
    [InlineData("LcOaNode", "Item", "LcOaNodeGuid", "GUID", "Equal", true)]
    [InlineData("PDMS", "PDMS", "RefNo", "RefNo", "DisplayStringContains", true)]
    [InlineData("LcOaNode", "Item", "LcOaSceneBaseUserName", "Name", "DisplayStringContains", false)]
    [InlineData("LcRevitData_Element", "Element", "LcRevitPropertyElementId", "Id", "HasProperty", false)]
    public void IsIdLikeCondition_DetectsKnownIdFieldsOnlyForValueComparisons(
        string catName,
        string catDisp,
        string propName,
        string propDisp,
        string comparison,
        bool expected)
    {
        Assert.Equal(expected, SelectionSetTransferHelper.IsIdLikeCondition(catName, catDisp, propName, propDisp, comparison));
    }

    [Fact]
    public void NormalizeRemapIdMode_AcceptsValidModesAndRejectsUnknown()
    {
        Assert.Equal(SelectionSetTransferConstants.RemapIdAuto, SelectionSetTransferHelper.NormalizeRemapIdMode(""));
        Assert.Equal(SelectionSetTransferConstants.RemapIdAuto, SelectionSetTransferHelper.NormalizeRemapIdMode("AUTO"));
        Assert.Equal(SelectionSetTransferConstants.RemapIdWarn, SelectionSetTransferHelper.NormalizeRemapIdMode(" warn "));
        Assert.Equal(SelectionSetTransferConstants.RemapIdOff, SelectionSetTransferHelper.NormalizeRemapIdMode("off"));
        Assert.Null(SelectionSetTransferHelper.NormalizeRemapIdMode("force"));
    }

    [Fact]
    public void WriteAndReadSelectionSetPackage_RoundTripsSearchAndStaticSetsAndRejectsBadSchema()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "NavisHelper-set-transfer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var filePath = Path.Combine(tempDir, "sets.json");
            var pkg = new SelectionSetTransferPackage
            {
                SourceDocument = @"D:\models\source.nwd",
                SourceUnits = "m",
                FolderCount = 1,
                SearchSetCount = 1,
                SelectionSetCount = 1,
                Nodes =
                {
                    new SelectionSetTransferNode { Type = "folder", Name = "Piping", RelativePath = "Piping" },
                    new SelectionSetTransferNode
                    {
                        Type = "search_set",
                        Name = "Pipe By ID",
                        RelativeFolderPath = "Piping",
                        RelativePath = "Piping/Pipe By ID",
                        Search = new TransferSearchDefinition
                        {
                            Locations = "DescendantsAndSelf",
                            ScopeKind = SelectionSetTransferConstants.ScopeAll,
                            Conditions =
                            {
                                new TransferSearchCondition
                                {
                                    CategoryName = "LcRevitData_Element",
                                    CategoryDisplayName = "Element",
                                    PropertyName = "LcRevitPropertyElementId",
                                    PropertyDisplayName = "Id",
                                    Options = 0,
                                    Comparison = "Equal",
                                    Value = new TransferVariantData { DataType = "Int32", Int64Value = 421590 },
                                    IsIdCondition = true,
                                    IdAnchor = new TransferModelItemRef
                                    {
                                        InstanceGuid = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
                                        ElementId = "421590",
                                        Path = "Model/Piping/PIPE-100",
                                        Name = "PIPE-100",
                                        ClassName = "Pipe",
                                    },
                                },
                            },
                        },
                    },
                    new SelectionSetTransferNode
                    {
                        Type = "selection_set",
                        Name = "Manual Pick",
                        RelativeFolderPath = "Piping",
                        RelativePath = "Piping/Manual Pick",
                        ExplicitItems =
                        {
                            new TransferModelItemRef { ElementId = "E-1", Path = "Model/Pump-1", Name = "Pump-1" },
                        },
                    },
                },
            };

            var written = NavisworksTransferTools.WriteJsonPackage(filePath, pkg, overwrite: false);
            Assert.True(written.BytesWritten > 0);
            Assert.Equal(64, written.Sha256.Length);

            var loaded = NavisworksTransferTools.ReadSelectionSetPackage(filePath);
            Assert.Equal(SelectionSetTransferConstants.Schema, loaded.Schema);
            Assert.Equal(3, loaded.Nodes.Count);
            Assert.True(loaded.Nodes[1].Search.Conditions[0].IsIdCondition);
            Assert.Equal("PIPE-100", loaded.Nodes[1].Search.Conditions[0].IdAnchor.Name);
            Assert.Single(loaded.Nodes[2].ExplicitItems);

            var badPath = Path.Combine(tempDir, "bad.json");
            File.WriteAllText(badPath, "{\"Schema\":\"wrong_v1\",\"Version\":1,\"Nodes\":[]}");
            Assert.Throws<InvalidOperationException>(() => NavisworksTransferTools.ReadSelectionSetPackage(badPath));

            var emptyObjPath = Path.Combine(tempDir, "empty.json");
            File.WriteAllText(emptyObjPath, "{}");
            Assert.Throws<InvalidOperationException>(() => NavisworksTransferTools.ReadSelectionSetPackage(emptyObjPath));
            Assert.Throws<InvalidOperationException>(() => NavisworksTransferTools.ReadTransferPackage(emptyObjPath));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void RebaseScopePath_StripsExportedSourceFolderPrefixOnly()
    {
        Assert.Equal("Base", SelectionSetTransferHelper.RebaseScopePath("F/Base", "F"));
        Assert.Equal("Sub/Base", SelectionSetTransferHelper.RebaseScopePath("F/Sub/Base", "F"));
        Assert.Equal("Other/Base", SelectionSetTransferHelper.RebaseScopePath("Other/Base", "F"));
        Assert.Equal("F/Base", SelectionSetTransferHelper.RebaseScopePath("F/Base", ""));
    }

    [Fact]
    public void TransferItemIndex_AnchorLookupExcludesReusedElementId()
    {
        var index = new TransferItemIndex<string>();
        index.Add(new TransferItemCandidate<string>
        {
            InstanceGuid = "99999999-0000-0000-0000-000000000001",
            ElementId = "42",
            Path = "Model/Walls/UnrelatedWall",
            Name = "UnrelatedWall",
            Item = "wrong-reused-id-item",
        });
        index.Add(new TransferItemCandidate<string>
        {
            InstanceGuid = "99999999-0000-0000-0000-000000000002",
            ElementId = "77",
            Path = "Model/Piping/PIPE-100",
            Name = "PIPE-100",
            Item = "real-target-pipe",
        });

        var anchor = new TransferModelItemRef
        {
            InstanceGuid = "11111111-0000-0000-0000-000000000000",
            ElementId = "42",
            Path = "Model/Piping/PIPE-100",
            Name = "PIPE-100",
        };

        var res = index.Resolve(anchor, includeElementId: false);
        Assert.True(res.Matched);
        Assert.Equal(TransferItemMatchKinds.Path, res.MatchKind);
        Assert.Equal("real-target-pipe", res.MatchedItem);
    }

    [Fact]
    public void ResolveDeferredScopes_EarlyStopResolvesReadyDependenciesAndRollsBackMissingChainsAndCycles()
    {
        var live = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["ready"] = "ready-v1", ["a"] = "a-v1", ["c"] = "c-v1", ["d"] = "d-v1",
            ["p"] = "p-v1", ["q"] = "q-v1" };
        var applied = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var rolledBack = new List<string>();
        var warnings = new List<string>();
        var pkgPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ready", "a", "b", "c", "d", "p", "q" };
        Assert.True(TransferImportPartialHelper.ShouldDeferScopeReference("a", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a" }, pkgPaths,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["a"] = "A" }));
        Assert.True(TransferImportPartialHelper.ShouldDeferScopeReference("b", new HashSet<string>(StringComparer.OrdinalIgnoreCase), pkgPaths,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)));
        Assert.False(TransferImportPartialHelper.ShouldDeferScopeReference("ready", new HashSet<string>(StringComparer.OrdinalIgnoreCase), pkgPaths,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["ready"] = "Ready" }));
        var entries = new List<DeferredScopeResolutionEntry<string>> { new() { TargetSet = "c-v1", FullPath = "C", SourceRelPath = "c",
            ScopePaths = new() { "a" } }, new() { TargetSet = "a-v1", FullPath = "A", SourceRelPath = "a", ScopePaths = new() { "b" } },
            new() { TargetSet = "d-v1", FullPath = "D", SourceRelPath = "d", ScopePaths = new() { "ready" } }, new() { TargetSet = "p-v1", FullPath = "P",
            SourceRelPath = "p", ScopePaths = new() { "q" } }, new() { TargetSet = "q-v1", FullPath = "Q", SourceRelPath = "q", ScopePaths = new() { "p" } } };
        TransferImportPartialHelper.ResolveDeferredScopes(entries, pkgPaths, stoppedEarly: true, p => live.TryGetValue(p, out var s) ? s : null, (e, srcs) =>
        {
            if (e.SourceRelPath == "p") return false; applied[e.SourceRelPath] = srcs; return true;
        }, (e, reason) =>
        {
            live.Remove(e.SourceRelPath); rolledBack.Add(e.SourceRelPath); warnings.Add(reason); return true;
        }, w => warnings.Add(w));
        Assert.Equal(new[] { "a", "c", "p", "q" }, rolledBack.OrderBy(x => x).ToArray()); Assert.Equal(new[] { "ready-v1" }, applied["d"]);
    }

    [Fact]
    public void ResolveDeferredScopes_BindsDependenciesBeforeDependentsAndRollsBackApplyFailure()
    {
        var live = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["b"] = "b-live", ["a"] = "a-stale", ["c"] = "c-stale", ["x"] = "x-stale",
            ["f"] = "f-stale" };
        var bound = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var rolledBack = new List<string>();
        var warnings = new List<string>();
        var entries = new List<DeferredScopeResolutionEntry<string>> { new() { TargetSet = "c-stale", FullPath = "C", SourceRelPath = "c",
            ScopePaths = new() { "a" } }, new() { TargetSet = "a-stale", FullPath = "A", SourceRelPath = "a", ScopePaths = new() { "b" } },
            new() { TargetSet = "x-stale", FullPath = "X", SourceRelPath = "x", ScopePaths = new() { "missing-ext" } }, new() { TargetSet = "f-stale",
            FullPath = "F", SourceRelPath = "f", ScopePaths = new() { "b" } } };
        TransferImportPartialHelper.ResolveDeferredScopes(entries, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a", "b", "c", "x", "f" },
            stoppedEarly: false, p => live.TryGetValue(p, out var s) ? s : null, (e, srcs) =>
        {
            if (e.SourceRelPath == "f") return false; bound[e.SourceRelPath] = srcs; live[e.SourceRelPath] = e.SourceRelPath + "-rebound"; return true;
        }, (e, reason) =>
        {
            rolledBack.Add(e.SourceRelPath); warnings.Add(reason); return true;
        }, w => warnings.Add(w));
        Assert.Equal(new[] { "b-live" }, bound["a"]);
        Assert.Equal(new[] { "a-rebound" }, bound["c"]);
        Assert.Equal(new[] { "f" }, rolledBack);
        Assert.Equal(2, warnings.Count);
        Assert.Contains("missing-ext", warnings[0], StringComparison.Ordinal);
        Assert.Contains("F", warnings[1], StringComparison.Ordinal);
    }

    // #1187: the set a scope waited for may fail to import; the overwritten search set gets its old scope back.
    [Theory]
    [InlineData(true, "old")]
    [InlineData(false, "")]
    public void ResolveDeferredScopes_RestoresAnOverwrittenSetWhoseScopeNeverArrived(bool restores, string dependentScope)
    {
        var applied = new Dictionary<string, List<string>>();
        var restored = new List<string>();
        var warnings = new List<string>();
        var entries = new List<DeferredScopeResolutionEntry<string>>
        {
            new() { TargetSet = "old", FullPath = "Old", SourceRelPath = "old", ScopePaths = new() { "failed" }, Overwritten = true },
            new() { TargetSet = "new", FullPath = "New", SourceRelPath = "new", ScopePaths = new() { "failed" } },
            new() { TargetSet = "part", FullPath = "Part", SourceRelPath = "part", ScopePaths = new() { "failed", "live" }, Overwritten = true },
            new() { TargetSet = "dep", FullPath = "Dep", SourceRelPath = "dep", ScopePaths = new() { "old" } },
        };
        TransferImportPartialHelper.ResolveDeferredScopes(entries,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "old", "new", "part", "dep", "failed" }, stoppedEarly: false,
            path => path is "live" or "old" ? path : null, (entry, sources) => { applied[entry.SourceRelPath] = sources; return true; },
            (entry, reason) => { restored.Add(entry.SourceRelPath); warnings.Add(reason); return restores; }, _ => { });

        Assert.Equal(new[] { "old" }, restored);
        Assert.Contains("[failed]", Assert.Single(warnings), StringComparison.Ordinal);
        // A set that refers to the restored one keeps working and is not rolled back with it.
        Assert.Equal(dependentScope, applied.TryGetValue("dep", out var scope) ? string.Join(",", scope) : string.Empty);
        Assert.Equal("live", Assert.Single(applied["part"]));
    }

    // #617: an ID condition can match more items than the 32-item sample; the anchor sitting past
    // the cap must still count as a match, otherwise the condition is remapped for nothing.
    [Fact]
    public void SampleMatchesWithAnchor_FindsAnchorPastTheSampleCapAndStopsWhenDone()
    {
        var items = Enumerable.Range(0, 40).Select(i => "item-" + i).ToList();
        var consumed = 0;
        IEnumerable<string> Track() { foreach (var item in items) { consumed++; yield return item; } }

        var sample = SelectionSetTransferHelper.SampleMatchesWithAnchor(Track(), 32, "item-35", out var anchorMatched);
        Assert.True(anchorMatched);
        Assert.Equal(32, sample.Count);
        Assert.Equal(36, consumed);

        consumed = 0;
        sample = SelectionSetTransferHelper.SampleMatchesWithAnchor(Track(), 32, "absent", out anchorMatched);
        Assert.False(anchorMatched);
        Assert.Equal(32, sample.Count);
        Assert.Equal(40, consumed);

        consumed = 0;
        sample = SelectionSetTransferHelper.SampleMatchesWithAnchor(Track(), 32, null, out anchorMatched);
        Assert.False(anchorMatched);
        Assert.Equal(32, consumed);
        Assert.Empty(SelectionSetTransferHelper.SampleMatchesWithAnchor<string>(null, 32, "item-1", out anchorMatched));
    }

    [Fact]
    public void ImportSearchSet_ChecksAnchorMembershipBeyondTheSampleAndWarnsDuringDryRun()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "SelectionSetTransferService.cs"));
        Assert.DoesNotContain("originalMatches.Contains(res.MatchedItem)", source, StringComparison.Ordinal);
        Assert.Contains("SelectionSetTransferHelper.SampleMatchesWithAnchor(", source, StringComparison.Ordinal);
        // The dry-run branch reports unresolvable scope references before it returns.
        Assert.Matches(new System.Text.RegularExpressions.Regex(
            @"if \(!apply\)\s*\{(?:(?!return;).)*FindUnresolvableScopeReferences\((?:(?!return;).)*MissingScopeReferenceWarning\(",
            System.Text.RegularExpressions.RegexOptions.Singleline), source);
    }

    // #617: apply=false skips the deferred pass, so the dry run must flag references that neither the
    // package nor the target can provide, with the same wording the apply pass uses.
    [Fact]
    public void FindUnresolvableScopeReferences_ReportsOnlyReferencesMissingFromPackageAndTarget()
    {
        var pkgPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Pkg/A" };
        var target = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Existing/B" };
        var missing = TransferImportPartialHelper.FindUnresolvableScopeReferences(
            new[] { "pkg/a", "Existing/B", "Gone/C", "/Gone/D/" }, pkgPaths, target.Contains);
        Assert.Equal(new[] { "Gone/C", "/Gone/D/" }, missing);
        Assert.Empty(TransferImportPartialHelper.FindUnresolvableScopeReferences(null, pkgPaths, target.Contains));
        Assert.Equal("Search Set 'X/Y' scope reference 'Gone/C' was not found in target; scope remains empty.",
            TransferImportPartialHelper.MissingScopeReferenceWarning("X/Y", "Gone/C"));
    }

    [Fact]
    public void ApplyPartialOutcome_SetsPartialMetadataAndCountsForSelectionSets()
    {
        var resp = new SelectionSetsSnapshotImportResponse { Apply = true, Applied = true, CreatedSearchSetCount = 3, CreatedFolderCount = 1,
            Message = "Transferred 3 Search Set(s)." };
        TransferImportPartialHelper.ApplyPartialOutcome(resp, TransferImportPartialHelper.StopReasonTimeout, 4, 10);
        Assert.True(resp.Partial);
        Assert.Equal("timeout", resp.StopReason);
        Assert.True(resp.Changed);
        Assert.Contains("processed 4/10", resp.Message, StringComparison.Ordinal);
        Assert.Single(resp.Warnings);
    }
}
