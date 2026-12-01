using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class DocumentRefreshTests
{
    [Fact]
    public void RefreshDocument_IsKnownAndRequiresApproval()
    {
        Assert.Equal("refresh_document", HostCommandNames.RefreshDocument);
        Assert.True(HostCommandEffects.IsKnown(HostCommandNames.RefreshDocument));
        Assert.True(HostCommandEffects.RequiresApproval(HostCommandNames.RefreshDocument));
    }

    [Theory]
    [InlineData(@"D:\models\project.nwf", "nwf")]
    [InlineData(@"D:\models\snapshot.NWD", "nwd")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    public void DetectFormat_NormalizesLowercaseExtension(string path, string expected)
    {
        Assert.Equal(expected, DocumentRefreshRules.DetectFormat(path));
    }

    [Fact]
    public void BuildStaticSnapshotWarning_WarnsOnlyForNwd()
    {
        Assert.NotNull(DocumentRefreshRules.BuildStaticSnapshotWarning("nwd"));
        Assert.NotNull(DocumentRefreshRules.BuildStaticSnapshotWarning("NWD"));
        Assert.Null(DocumentRefreshRules.BuildStaticSnapshotWarning("nwf"));
        Assert.Null(DocumentRefreshRules.BuildStaticSnapshotWarning(""));
    }

    [Fact]
    public void BuildSummaryMessage_DistinguishesUpdatedAndUpToDate()
    {
        var updatedMsg = DocumentRefreshRules.BuildSummaryMessage(true, @"D:\models\plant.nwf", 10, 12);
        Assert.Contains("plant.nwf", updatedMsg);
        Assert.Contains("10 -> 12", updatedMsg);

        var unchangedMsg = DocumentRefreshRules.BuildSummaryMessage(false, @"D:\models\plant.nwf", 10, 10);
        Assert.Contains("already up to date", unchangedMsg);
        Assert.Contains("10", unchangedMsg);
    }
}
