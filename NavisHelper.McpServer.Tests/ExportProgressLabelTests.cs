using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// L3 on 2026-12-07: a Datasmith-only export showed "001_x.fbx" in the panel progress line.
public sealed class ExportProgressLabelTests
{
    [Theory]
    [InlineData(ItemExportFormats.Fbx, "001_A.fbx")]
    [InlineData(ItemExportFormats.Fbx | ItemExportFormats.Datasmith, "001_A.fbx")]
    [InlineData(ItemExportFormats.Datasmith, "001_A.udatasmith")]
    public void ProgressNamesTheFileBeingWritten(ItemExportFormats formats, string expected)
    {
        Assert.Equal(expected, FbxLevelExportJob.CurrentItemName("001_A.fbx", formats));
    }
}
