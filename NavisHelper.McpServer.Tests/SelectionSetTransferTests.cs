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
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }
}
