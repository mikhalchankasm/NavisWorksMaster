using System.Reflection;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class SubtreeBoundingBoxExportTests
{
    private sealed class FakeNode
    {
        public string Name { get; set; } = string.Empty;
        public bool Hidden { get; set; }
        public List<FakeNode> Children { get; } = new List<FakeNode>();
        public bool Disposed { get; set; }
    }

    [Fact]
    public void RulesValidatePathExtensionScopeLevelModeAndDepth()
    {
        Assert.NotNull(SubtreeBoundingBoxExportRules.Describe(new ExportSubtreeBoundingBoxesRequest()));
        Assert.NotNull(SubtreeBoundingBoxExportRules.Describe(new ExportSubtreeBoundingBoxesRequest { OutputPath = "relative.csv" }));
        Assert.NotNull(SubtreeBoundingBoxExportRules.Describe(new ExportSubtreeBoundingBoxesRequest { OutputPath = @"C:\out\boxes.json" }));
        Assert.NotNull(SubtreeBoundingBoxExportRules.Describe(new ExportSubtreeBoundingBoxesRequest
        {
            OutputPath = @"C:\out\boxes.csv",
            RootMatchHandle = "mh_000001",
            RootPath = "Model / Zone",
        }));
        Assert.NotNull(SubtreeBoundingBoxExportRules.Describe(new ExportSubtreeBoundingBoxesRequest
        {
            OutputPath = @"C:\out\boxes.csv",
            LevelMode = "invalid",
        }));
        Assert.NotNull(SubtreeBoundingBoxExportRules.Describe(new ExportSubtreeBoundingBoxesRequest
        {
            OutputPath = @"C:\out\boxes.csv",
            LevelMode = "fixed_depth",
            Depth = 25,
        }));

        Assert.Null(SubtreeBoundingBoxExportRules.Describe(new ExportSubtreeBoundingBoxesRequest
        {
            OutputPath = @"C:\out\boxes.csv",
            LevelMode = "penultimate",
        }));
        Assert.Null(SubtreeBoundingBoxExportRules.Describe(new ExportSubtreeBoundingBoxesRequest
        {
            OutputPath = @"C:\out\boxes.csv",
            RootPath = "Model / Zone",
            LevelMode = "fixed_depth",
            Depth = 3,
        }));
    }

    [Fact]
    public void PenultimateSelectorEmitsLeafParentsAndMixedLeafSiblingsAndDisposesIntermediates()
    {
        // Tree:
        // Model (root)
        //   ZoneA
        //     Pipe1 -> [Prim1, Prim2]        (penultimate -> emit Pipe1)
        //     Valve1 -> [Prim3]              (penultimate -> emit Valve1)
        //     LooseLeaf                      (mixed child leaf -> emit LooseLeaf)
        //   HiddenZone (hidden)
        //     PipeHidden -> [Prim4]
        var prim1 = new FakeNode { Name = "Prim1" };
        var prim2 = new FakeNode { Name = "Prim2" };
        var pipe1 = new FakeNode { Name = "Pipe1" };
        pipe1.Children.AddRange(new[] { prim1, prim2 });

        var prim3 = new FakeNode { Name = "Prim3" };
        var valve1 = new FakeNode { Name = "Valve1" };
        valve1.Children.Add(prim3);

        var looseLeaf = new FakeNode { Name = "LooseLeaf" };

        var zoneA = new FakeNode { Name = "ZoneA" };
        zoneA.Children.AddRange(new[] { pipe1, valve1, looseLeaf });

        var prim4 = new FakeNode { Name = "Prim4" };
        var pipeHidden = new FakeNode { Name = "PipeHidden" };
        pipeHidden.Children.Add(prim4);
        var hiddenZone = new FakeNode { Name = "HiddenZone", Hidden = true };
        hiddenZone.Children.Add(pipeHidden);

        var root = new FakeNode { Name = "Model" };
        root.Children.AddRange(new[] { zoneA, hiddenZone });

        var emitted = new List<(string Name, int Depth, string Path)>();
        var stats = SubtreeBoundingBoxSelector.Select(
            new[] { root },
            SubtreeBoundingBoxExportRules.LevelModePenultimate,
            targetDepth: 1,
            includeHidden: false,
            maxItems: 100,
            n => n.Name,
            n => n.Name,
            n => n.Hidden,
            n => n.Children,
            n => n.Children.Count > 0,
            (node, depth, path) => emitted.Add((node.Name, depth, path)),
            n => n.Disposed = true);

        Assert.False(stats.ItemsTruncated);
        Assert.False(stats.DeadlineTruncated);
        Assert.Equal(1, stats.SkippedHiddenCount);
        Assert.Equal(3, emitted.Count);
        Assert.Equal(("LooseLeaf", 2, "Model / ZoneA / LooseLeaf"), emitted[0]);
        Assert.Equal(("Pipe1", 2, "Model / ZoneA / Pipe1"), emitted[1]);
        Assert.Equal(("Valve1", 2, "Model / ZoneA / Valve1"), emitted[2]);
        Assert.True(zoneA.Disposed);
        Assert.True(pipe1.Disposed);
        Assert.True(prim1.Disposed);
        Assert.False(root.Disposed);
    }

    [Fact]
    public void FixedDepthSelectorStopsAtTargetDepthAndRespectsMaxItems()
    {
        var leaf = new FakeNode { Name = "Leaf" };
        var b1 = new FakeNode { Name = "B1" };
        b1.Children.Add(leaf);
        var b2 = new FakeNode { Name = "B2" };
        var root = new FakeNode { Name = "Root" };
        root.Children.AddRange(new[] { b1, b2 });

        var emitted = new List<string>();
        var stats = SubtreeBoundingBoxSelector.Select(
            new[] { root },
            SubtreeBoundingBoxExportRules.LevelModeFixedDepth,
            targetDepth: 1,
            includeHidden: true,
            maxItems: 1,
            n => n.Name,
            n => n.Name,
            n => n.Hidden,
            n => n.Children,
            n => n.Children.Count > 0,
            (node, depth, path) => emitted.Add(path),
            n => n.Disposed = true);

        Assert.True(stats.ItemsTruncated);
        Assert.Equal(new[] { "Root / B1" }, emitted);
    }

    [Fact]
    public void RowFormatsInvariantCsvAndToolDefaultsToDryRun()
    {
        var row = SubtreeBoundingBoxExportRules.Row(1, 2, "Pipe,A", "Model / Pipe,A", "a.rvm",
            new BoundingBoxInfo { Min = new Point3Info { X = 1.5, Y = -2, Z = 0 }, Max = new Point3Info { X = 3.25, Y = 4, Z = 5 } });
        Assert.Equal("1,2,\"Pipe,A\",\"Model / Pipe,A\",a.rvm,1.5,-2,0,3.25,4,5", row);

        var method = typeof(NavisworksSubtreeBoundingBoxTools).GetMethod("ExportSubtreeBoundingBoxes", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(method);
        Assert.Equal(false, method!.GetParameters().Single(p => p.Name == "apply").DefaultValue);
        Assert.Equal(false, method.GetParameters().Single(p => p.Name == "background").DefaultValue);
        Assert.True(HostCommandEffects.RequiresApproval(HostCommandNames.ExportSubtreeBoundingBoxes));
    }
}
