using System.IO;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class SavedViewpointTransferTests
{
    [Fact]
    public void TransferItemIndex_ResolvesByPriority_Guid_ElementId_Path_UniqueName_ClassName()
    {
        var index = new TransferItemIndex<string>();
        index.Add(new TransferItemCandidate<string>
        {
            InstanceGuid = "11111111-1111-1111-1111-111111111111",
            ElementId = "E-100",
            Path = "Model/Site/PipeA",
            Name = "PipeA",
            ClassName = "Pipe",
            Item = "item-guid",
        });
        index.Add(new TransferItemCandidate<string>
        {
            InstanceGuid = "22222222-2222-2222-2222-222222222222",
            ElementId = "E-200",
            Path = "Model/Site/ValveB",
            Name = "ValveB",
            ClassName = "Valve",
            Item = "item-elid",
        });
        index.Add(new TransferItemCandidate<string>
        {
            InstanceGuid = "33333333-3333-3333-3333-333333333333",
            ElementId = "E-300",
            Path = "Model/Site/UniquePath/Pump",
            Name = "Pump",
            ClassName = "Equipment",
            Item = "item-path",
        });
        index.Add(new TransferItemCandidate<string>
        {
            InstanceGuid = "44444444-4444-4444-4444-444444444444",
            ElementId = "E-400",
            Path = "Model/NewZone/RenamedParent/Motor-01",
            Name = "Motor-01",
            ClassName = "Equipment",
            Item = "item-name",
        });
        index.Add(new TransferItemCandidate<string>
        {
            InstanceGuid = "55555555-5555-5555-5555-555555555555",
            ElementId = "E-500",
            Path = "Model/A/Flange",
            Name = "Flange",
            ClassName = "SteelFlange",
            Item = "item-class-steel",
        });
        index.Add(new TransferItemCandidate<string>
        {
            InstanceGuid = "66666666-6666-6666-6666-666666666666",
            ElementId = "E-600",
            Path = "Model/B/Flange",
            Name = "Flange",
            ClassName = "PipeFlange",
            Item = "item-class-pipe",
        });

        var rGuid = index.Resolve(new TransferModelItemRef
        {
            InstanceGuid = "11111111-1111-1111-1111-111111111111",
            ElementId = "WRONG",
            Path = "Wrong/Path",
            Name = "Wrong",
        });
        Assert.True(rGuid.Matched);
        Assert.Equal(TransferItemMatchKinds.Guid, rGuid.MatchKind);
        Assert.Equal("item-guid", rGuid.MatchedItem);

        var rId = index.Resolve(new TransferModelItemRef
        {
            InstanceGuid = "99999999-9999-9999-9999-999999999999",
            ElementId = "E-200",
            Path = "OldModel/OldSite/ValveB",
            Name = "ValveB",
        });
        Assert.True(rId.Matched);
        Assert.Equal(TransferItemMatchKinds.ElementId, rId.MatchKind);
        Assert.Equal("item-elid", rId.MatchedItem);

        var rPath = index.Resolve(new TransferModelItemRef
        {
            InstanceGuid = "99999999-9999-9999-9999-999999999999",
            ElementId = "CHANGED",
            Path = "Model/Site/UniquePath/Pump",
            Name = "Pump",
        });
        Assert.True(rPath.Matched);
        Assert.Equal(TransferItemMatchKinds.Path, rPath.MatchKind);
        Assert.Equal("item-path", rPath.MatchedItem);

        var rName = index.Resolve(new TransferModelItemRef
        {
            InstanceGuid = "99999999-9999-9999-9999-999999999999",
            ElementId = "CHANGED",
            Path = "OldModel/OldZone/Motor-01",
            Name = "Motor-01",
        });
        Assert.True(rName.Matched);
        Assert.Equal(TransferItemMatchKinds.Name, rName.MatchKind);
        Assert.Equal("item-name", rName.MatchedItem);

        var rClass = index.Resolve(new TransferModelItemRef
        {
            Name = "Flange",
            ClassName = "PipeFlange",
        });
        Assert.True(rClass.Matched);
        Assert.Equal(TransferItemMatchKinds.NameAndClass, rClass.MatchKind);
        Assert.Equal("item-class-pipe", rClass.MatchedItem);

        var rAmbiguous = index.Resolve(new TransferModelItemRef
        {
            Name = "Flange",
            ClassName = "UnknownClass",
        });
        Assert.False(rAmbiguous.Matched);
        Assert.Equal(TransferItemMatchKinds.AmbiguousName, rAmbiguous.MatchKind);
        Assert.Equal(2, rAmbiguous.CandidateCount);

        var rMissing = index.Resolve(new TransferModelItemRef
        {
            ElementId = "NO-SUCH-ID",
            Name = "NoSuchItem",
        });
        Assert.False(rMissing.Matched);
        Assert.Equal(TransferItemMatchKinds.NotFound, rMissing.MatchKind);
    }

    [Fact]
    public void MatchStats_TracksAllOutcomes()
    {
        var stats = new TransferItemMatchStats();
        stats.Record(TransferItemMatchKinds.Guid);
        stats.Record(TransferItemMatchKinds.ElementId);
        stats.Record(TransferItemMatchKinds.Path);
        stats.Record(TransferItemMatchKinds.Name);
        stats.Record(TransferItemMatchKinds.NameAndClass);
        stats.Record(TransferItemMatchKinds.AmbiguousName);
        stats.Record(TransferItemMatchKinds.NotFound);

        Assert.Equal(1, stats.MatchedByGuid);
        Assert.Equal(1, stats.MatchedByElementId);
        Assert.Equal(1, stats.MatchedByPath);
        Assert.Equal(2, stats.MatchedByName);
        Assert.Equal(1, stats.AmbiguousCount);
        Assert.Equal(1, stats.NotFoundCount);
    }

    [Fact]
    public void Helper_FiltersViewpointsAndNormalizesPolicies()
    {
        Assert.Equal(SavedViewpointTransferConstants.ConflictSkip, SavedViewpointTransferHelper.NormalizeConflictPolicy(""));
        Assert.Equal(SavedViewpointTransferConstants.ConflictOverwrite, SavedViewpointTransferHelper.NormalizeConflictPolicy("OVERWRITE"));
        Assert.Equal(SavedViewpointTransferConstants.ConflictDuplicate, SavedViewpointTransferHelper.NormalizeConflictPolicy(" duplicate "));
        Assert.Null(SavedViewpointTransferHelper.NormalizeConflictPolicy("merge"));

        Assert.True(SavedViewpointTransferHelper.MatchesViewpointFilter("VP-01", "Folder/VP-01", null, null));
        Assert.True(SavedViewpointTransferHelper.MatchesViewpointFilter("VP-01", "Folder/VP-01", new[] { "VP-01" }, null));
        Assert.True(SavedViewpointTransferHelper.MatchesViewpointFilter("VP-01", "Folder/VP-01", new[] { "Folder\\VP-01" }, null));
        Assert.True(SavedViewpointTransferHelper.MatchesViewpointFilter("MTR_01", "Folder/MTR_01", null, "MTR_"));
        Assert.False(SavedViewpointTransferHelper.MatchesViewpointFilter("Other", "Folder/Other", new[] { "VP-01" }, "MTR_"));
    }

    [Fact]
    public void ResolveTransferMode_ValidatesAllModesAndConflicts()
    {
        Assert.Equal("instance_to_instance", NavisworksTransferTools.ResolveTransferMode("src-1", "dst-2", "", ""));
        Assert.Equal("instance_to_instance", NavisworksTransferTools.ResolveTransferMode("src-1", "dst-2", @"C:\tmp\vp.json", ""));
        Assert.Equal("export_json", NavisworksTransferTools.ResolveTransferMode("src-1", "", @"C:\tmp\vp.json", ""));
        Assert.Equal("export_json", NavisworksTransferTools.ResolveTransferMode("", "", @"C:\tmp\vp.json", ""));
        Assert.Equal("import_json", NavisworksTransferTools.ResolveTransferMode("", "dst-2", "", @"C:\tmp\vp.json"));
        Assert.Equal("import_json", NavisworksTransferTools.ResolveTransferMode("", "", "", @"C:\tmp\vp.json"));

        Assert.Throws<ArgumentException>(() => NavisworksTransferTools.ResolveTransferMode("same", "same", "", ""));
        Assert.Throws<ArgumentException>(() => NavisworksTransferTools.ResolveTransferMode("src-1", "", "", @"C:\tmp\vp.json"));
        Assert.Throws<ArgumentException>(() => NavisworksTransferTools.ResolveTransferMode("", "", @"C:\tmp\a.json", @"C:\tmp\b.json"));
        Assert.Throws<ArgumentException>(() => NavisworksTransferTools.ResolveTransferMode("", "", "", ""));
    }

    [Fact]
    public void WriteAndReadTransferPackage_RoundTripsAndRejectsBadSchema()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "NavisHelper-vp-transfer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var filePath = Path.Combine(tempDir, "viewpoints.json");
            var pkg = new SavedViewpointTransferPackage
            {
                SourceDocument = @"D:\models\a.nwd",
                SourceUnits = "m",
                FolderCount = 1,
                ViewpointCount = 1,
                Nodes =
                {
                    new SavedViewpointTransferNode { Type = "folder", Name = "Review", RelativePath = "Review" },
                    new SavedViewpointTransferNode
                    {
                        Type = "view",
                        Name = "Section 1",
                        RelativeFolderPath = "Review",
                        RelativePath = "Review/Section 1",
                        Camera = new SavedViewpointTransferCamera { PositionX = 1, PositionY = 2, PositionZ = 3, RotationA = 1, Projection = "perspective" },
                        ClipPlanesJson = "{\"Type\":\"ClipPlaneSet\",\"Version\":1,\"Enabled\":true}",
                        Comments = { new SavedViewpointTransferComment { Body = "Check clash", Status = "Active", Author = "QA" } },
                        HiddenItems = { new TransferModelItemRef { ElementId = "E-42", Name = "Wall-42", Path = "Model/Wall-42" } },
                    },
                },
            };

            var written = NavisworksTransferTools.WriteTransferPackage(filePath, pkg, overwrite: false);
            Assert.True(written.BytesWritten > 0);
            Assert.Equal(64, written.Sha256.Length);
            Assert.Throws<IOException>(() => NavisworksTransferTools.WriteTransferPackage(filePath, pkg, overwrite: false));

            var loaded = NavisworksTransferTools.ReadTransferPackage(filePath);
            Assert.Equal(SavedViewpointTransferConstants.Schema, loaded.Schema);
            Assert.Equal(2, loaded.Nodes.Count);
            Assert.Equal("Section 1", loaded.Nodes[1].Name);
            Assert.Single(loaded.Nodes[1].Comments);
            Assert.Single(loaded.Nodes[1].HiddenItems);

            var badPath = Path.Combine(tempDir, "bad.json");
            File.WriteAllText(badPath, "{\"Schema\":\"wrong_v1\",\"Version\":1,\"Nodes\":[]}");
            Assert.Throws<InvalidOperationException>(() => NavisworksTransferTools.ReadTransferPackage(badPath));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void ApplyPartialOutcome_SetsPartialMetadataAndCountsForViewpoints()
    {
        var resp = new SavedViewpointsSnapshotImportResponse { Apply = true, Applied = true, CreatedViewpointCount = 2, OverwrittenViewpointCount = 1,
            CreatedFolderCount = 1, Message = "Transferred 3 viewpoint(s) (2 created, 1 overwritten, 0 skipped, 0 failed) and 1 folder(s)." };
        TransferImportPartialHelper.ApplyPartialOutcome(resp, TransferImportPartialHelper.StopReasonCancelled, 4, 9);
        Assert.True(resp.Partial);
        Assert.Equal("cancelled", resp.StopReason);
        Assert.True(resp.Changed);
        Assert.Contains("processed 4/9", resp.Message, StringComparison.Ordinal);
        Assert.Contains("2 created", resp.Message, StringComparison.Ordinal);
        Assert.Single(resp.Warnings);
    }

    // The export walk runs inside Navisworks, so L0 cannot drive it. This wiring check guards
    // the TECH-W13 disposal rules (docs/ARCHITECTURE.md): roots are never owned, children are
    // materialized before their collection is disposed, kept items outlive the walk until
    // Dispose(), and the service always releases the captured state and original viewpoint.
    [Fact]
    public void ExportModelStateWalk_KeepsTechW13DisposalWiring()
    {
        var servicesRoot = Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services");
        var serviceSource = File.ReadAllText(Path.Combine(servicesRoot, "SavedViewpointTransferService.cs"));
        var stateSource = File.ReadAllText(Path.Combine(servicesRoot, "SavedViewpointExportModelState.cs"));

        // Both releases must run on the exception path too, so they sit in the same finally block.
        Assert.Matches(
            new System.Text.RegularExpressions.Regex(
                @"finally\s*\{[^{}]*modelState\.Restore\(document\);[^{}]*modelState\.Dispose\(\);\s*" +
                @"SavedViewpointExportModelState\.TryDispose\(originalViewpoint\);\s*\}"),
            serviceSource);
        // Dispose() must release the wrappers the walk kept and the colours it owns.
        Assert.Matches(
            new System.Text.RegularExpressions.Regex(
                @"public void Dispose\(\)\s*\{[^{}]*DisposeAll\(OwnedColors\);[^{}]*DisposeAll\(OwnedWalkItems\);"),
            stateSource);
        Assert.Contains("ownedWalkItems.Add(item);", stateSource, StringComparison.Ordinal);
        Assert.Contains("internal sealed class SavedViewpointExportModelState : IDisposable", stateSource, StringComparison.Ordinal);
        Assert.Matches(@"new ModelWalkEntry\(model\.RootItem,\s*ownedByWalk:\s*false\)", stateSource);
        Assert.DoesNotMatch(@"new ModelWalkEntry\(model\.RootItem,\s*ownedByWalk:\s*true\)", stateSource);
        Assert.Contains("TryDispose(children as IDisposable);", stateSource, StringComparison.Ordinal);
        Assert.Contains("if (entry.OwnedByWalk && !keepItem)", stateSource, StringComparison.Ordinal);
        Assert.Contains("TryDispose(geom);", stateSource, StringComparison.Ordinal);

        // Materialize (enumerate into the buffer) -> dispose the collection -> push from the buffer.
        var materialize = stateSource.IndexOf("foreach (ModelItem child in children)", StringComparison.Ordinal);
        var buffered = stateSource.IndexOf("childrenBuffer.Add(child);", StringComparison.Ordinal);
        Assert.True(materialize < buffered, "Each enumerated child must be added to the buffer.");
        var childrenDispose = stateSource.IndexOf("TryDispose(children as IDisposable);", StringComparison.Ordinal);
        var childPush = stateSource.IndexOf("new ModelWalkEntry(childrenBuffer[i], ownedByWalk: true)", StringComparison.Ordinal);
        Assert.True(materialize > 0 && childPush > 0, "The walk must buffer children and push them as owned by the walk.");
        Assert.True(
            materialize < childrenDispose && childrenDispose < childPush,
            "Children must be enumerated into the buffer before their collection is disposed, and pushed after.");
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(stateSource, @"\bin children\b"));
    }

    [Fact]
    public void ExportModelStateGate_NoOverridesSkipsCaptureAndRestore()
    {
        var gate = new NavisHelper.Agent.Services.SavedViewpointExportModelStateGate();
        var calls = 0;
        var ok = gate.PrepareForActivation(false, false, (_, _) => { calls++; return new(true, true); });
        Assert.True(ok);
        Assert.Equal(0, calls);
        Assert.False(gate.ShouldRestoreVisibility);
        Assert.False(gate.ShouldRestoreAppearance);
    }

    [Fact]
    public void ExportModelStateGate_PlannedMixedOverridesCaptureOnceAndFailedCaptureSkipsRestore()
    {
        var gate = new NavisHelper.Agent.Services.SavedViewpointExportModelStateGate();
        gate.Plan(affectsVisibility: true, affectsAppearance: false);
        gate.Plan(affectsVisibility: false, affectsAppearance: true);

        var captures = new List<(bool Vis, bool App)>();
        Assert.True(gate.PrepareForActivation(true, false, (vis, app) => { captures.Add((vis, app)); return new(vis, app); }));
        Assert.True(gate.PrepareForActivation(false, true, (vis, app) => { captures.Add((vis, app)); return new(vis, app); }));
        Assert.Equal((true, true), Assert.Single(captures));
        Assert.True(gate.ShouldRestoreVisibility);
        Assert.True(gate.ShouldRestoreAppearance);

        var failingGate = new NavisHelper.Agent.Services.SavedViewpointExportModelStateGate();
        Assert.False(failingGate.PrepareForActivation(false, true, (_, _) => new(false, false)));
        Assert.False(failingGate.ShouldRestoreAppearance);
        Assert.False(failingGate.AppearanceTouched);
    }

    [Fact]
    public void MaterialOverrideClassifier_SeparatesPermanentAndTemporaryOverridesWithAliasSafeDisposal()
    {
        var orig = new NavisHelper.Agent.Services.ExportRgbColor(0.2, 0.2, 0.2);
        var perm = new NavisHelper.Agent.Services.ExportRgbColor(1.0, 0.0, 0.0);
        var temp = new NavisHelper.Agent.Services.ExportRgbColor(0.0, 0.5, 1.0);

        var both = NavisHelper.Agent.Services.SavedViewpointMaterialOverrideClassifier.Classify(
            0.0, 0.25, 0.6, orig, perm, temp, false, false, false);
        Assert.True(both.KeepPermanentTransparency && both.KeepTemporaryTransparency);
        Assert.True(both.KeepPermanentColor && both.KeepTemporaryColor && both.KeepItem);
        Assert.True(both.DisposeOriginalColor && !both.DisposePermanentColor && !both.DisposeActiveColor);

        var aliased = NavisHelper.Agent.Services.SavedViewpointMaterialOverrideClassifier.Classify(
            0.0, 0.0, 0.0, orig, perm, perm, false, false, true);
        Assert.True(aliased.KeepPermanentColor && !aliased.KeepTemporaryColor);
        Assert.True(aliased.DisposeOriginalColor && !aliased.DisposePermanentColor && !aliased.DisposeActiveColor);

        Assert.Equal(
            NavisHelper.Agent.Services.SavedViewpointMaterialOverrideClassifier.ColorKey(-0.0, 0.5, 1.0),
            NavisHelper.Agent.Services.SavedViewpointMaterialOverrideClassifier.ColorKey(0.0, 0.5, 1.0));
    }
}
