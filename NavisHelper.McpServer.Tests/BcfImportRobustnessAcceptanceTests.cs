using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #803 (post-2.30 audit F02, F06, F07, F11, F20, F23).
public sealed class BcfImportRobustnessAcceptanceTests
{
    private static BcfDocument Document(BcfViewpoint viewpoint, params BcfComment[] comments)
    {
        return new BcfDocument
        {
            Topics = new List<BcfTopic>
            {
                new BcfTopic
                {
                    Guid = Guid.Parse("c1000000-0000-4000-8000-000000000001"),
                    Title = "Duct vs beam",
                    TopicStatus = "Open",
                    Viewpoint = viewpoint,
                    Comments = comments.ToList(),
                },
            },
        };
    }

    private static BcfViewpoint Ortho(params BcfClippingPlane[] planes) => new BcfViewpoint
    {
        Guid = Guid.NewGuid(),
        OrthogonalCamera = new BcfOrthogonalCamera
        {
            ViewPoint = new BcfVector(0, 0, 10),
            Direction = new BcfVector(0, 0, -1),
            UpVector = new BcfVector(0, 1, 0),
            ViewToWorldScale = 10,
            AspectRatio = 2.0,
        },
        ClippingPlanes = planes.ToList(),
    };

    // F07: clipping the importer cannot turn into a section box is reported per topic, not dropped silently.
    [Fact]
    public void Planner_WarnsWhenClippingPlanesAreNotImported()
    {
        var plane = new BcfClippingPlane { Location = new BcfVector(0, 0, 3), Direction = new BcfVector(0, 0, 1) };

        var plan = BcfImportPlanner.Plan(Document(Ortho(plane)), 1.0);

        Assert.NotNull(plan.Viewpoints.Single().Camera);
        Assert.Null(plan.Viewpoints.Single().SectionBox);
        Assert.Contains(plan.Warnings, warning => warning.Contains("Duct vs beam", StringComparison.Ordinal)
            && warning.Contains("clipping", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Planner_StaysQuietWithoutClippingPlanes()
    {
        var plan = BcfImportPlanner.Plan(Document(Ortho()), 1.0);

        Assert.DoesNotContain(plan.Warnings, warning => warning.Contains("clipping", StringComparison.OrdinalIgnoreCase));
    }

    // F06: the BCF 3.0 aspect ratio reaches the planned camera.
    [Fact]
    public void Planner_KeepsTheCameraAspectRatio()
    {
        var plan = BcfImportPlanner.Plan(Document(Ortho()), 1.0);

        Assert.Equal(2.0, plan.Viewpoints.Single().Camera.AspectRatio);
    }

    [Fact]
    public void Reader_ParsesTheAspectRatioElement()
    {
        var reader = Read("NavisHelper.Contracts", "BcfArchiveReader.cs");

        Assert.Matches(new Regex(@"Child\(\w+,\s*""AspectRatio""\)|Text\(\w+,\s*""AspectRatio""\)|""AspectRatio""\)"), reader);
    }

    // Pass-1 review: an invalid aspect ratio from a direct caller is dropped, not planned.
    [Theory]
    [InlineData(-1.0)]
    [InlineData(0.0)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NaN)]
    public void Planner_DropsAnInvalidAspectRatio(double ratio)
    {
        var viewpoint = Ortho();
        viewpoint.OrthogonalCamera.AspectRatio = ratio;

        var plan = BcfImportPlanner.Plan(Document(viewpoint), 1.0);

        Assert.Null(plan.Viewpoints.Single().Camera.AspectRatio);
    }

    // Pass-1 review: the folder walk must not buffer every sibling of a very wide folder (no Reverse()/ToList()).
    [Fact]
    public void Host_WalksFoldersWithoutBufferingSiblings()
    {
        var collect = Method(Read("NavisHelper", "Agent", "Services", "DocumentCommandService.Viewpoints.Import.cs"), "CollectSavedViewpointImportPlans(");

        Assert.DoesNotContain(".Reverse()", collect, StringComparison.Ordinal);
        Assert.DoesNotContain(".ToList()", collect, StringComparison.Ordinal);
    }

    // L2: System.Xml must not be imported wholesale next to Newtonsoft (Formatting becomes ambiguous).
    [Fact]
    public void Host_DoesNotImportSystemXmlNamespaceWholesale()
    {
        var host = Read("NavisHelper", "Agent", "Services", "DocumentCommandService.Viewpoints.Import.cs");

        Assert.DoesNotMatch(new Regex(@"^using System\.Xml;", RegexOptions.Multiline), host);
    }

    // F23: an unknown comment date is left out instead of printing year 0001.
    [Fact]
    public void Planner_OmitsAnUnknownCommentDate()
    {
        var plan = BcfImportPlanner.Plan(Document(Ortho(), new BcfComment { Guid = Guid.NewGuid(), Author = "a@b.c", Text = "Moved" }), 1.0);

        var line = plan.Viewpoints.Single().CommentLines.Single(text => text.Contains("Moved", StringComparison.Ordinal));
        Assert.DoesNotContain("0001", line, StringComparison.Ordinal);
        Assert.StartsWith("a@b.c", line, StringComparison.Ordinal);
    }

    // F02: the BCF import observes the host request deadline before each topic and before the status write-back.
    [Fact]
    public void Host_ChecksTheDeadlineInsideTheImport()
    {
        var host = Read("NavisHelper", "Agent", "Services", "DocumentCommandService.Viewpoints.Import.cs");
        var import = host.Substring(host.IndexOf("SavedViewpointsImportResponse ImportBcfViewpoints(", StringComparison.Ordinal));
        var loop = import.IndexOf("foreach (var plan in plans.Viewpoints)", StringComparison.Ordinal);
        var check = import.IndexOf("HostRequestDeadline.Current", loop, StringComparison.Ordinal);
        var statuses = import.IndexOf("UpdateBcfClashStatuses(document", loop, StringComparison.Ordinal);

        Assert.True(loop > 0 && check > loop && check < statuses, "the deadline is checked inside the topic loop");
        var nextTopicCheck = import.IndexOf("HostRequestDeadline.Current", check + 1, StringComparison.Ordinal);
        Assert.True(nextTopicCheck > check && nextTopicCheck < statuses, "a second check guards the status write-back");
        Assert.Contains("ErrorCodes.RequestTimeout", import, StringComparison.Ordinal);
    }

    // F11: the panel refuses a non-BCF file instead of showing a BCF summary with zero topics.
    [Fact]
    public void Panel_RefusesANonBcfPreview()
    {
        var workflow = Read("NavisHelper", "WPF", "ClashBcfImportWorkflow.cs");
        var preview = workflow.IndexOf("Apply = false", StringComparison.Ordinal);
        var format = workflow.IndexOf("preview.Format", preview, StringComparison.Ordinal);
        var dialog = workflow.IndexOf("MessageBoxButton.YesNoCancel", preview, StringComparison.Ordinal);

        Assert.True(format > preview && format < dialog, "the format is checked before the confirmation");
        var stop = workflow.IndexOf("return;", format, StringComparison.Ordinal);
        Assert.True(stop > format && stop < dialog, "a non-BCF preview returns before the confirmation");
    }

    // F20: the Saved Viewpoints XML path reads with a size cap, no DTDs and a bounded, iterative folder walk.
    [Fact]
    public void Host_ReadsSavedViewpointsXmlWithinBudgets()
    {
        var host = Read("NavisHelper", "Agent", "Services", "DocumentCommandService.Viewpoints.Import.cs");
        var parse = Method(host, "ParseSavedViewpointsXml(");

        Assert.Contains("DtdProcessing.Prohibit", parse, StringComparison.Ordinal);
        Assert.Contains("MaxCharactersInDocument", parse, StringComparison.Ordinal);
        Assert.Contains("XDocument.Load(reader", parse, StringComparison.Ordinal);
        Assert.DoesNotContain("XDocument.Load(inputPath", parse, StringComparison.Ordinal);
        var collect = Method(host, "CollectSavedViewpointImportPlans(");
        Assert.Single(Regex.Matches(collect, @"CollectSavedViewpointImportPlans\("));
        Assert.Matches(new Regex(@"Stack<|Queue<"), collect);
    }

    private static string Method(string source, string name)
    {
        var declaration = Regex.Match(source, @"\n\s*(?:private|internal|public) static [^\n(]*\b" + Regex.Escape(name));
        Assert.True(declaration.Success, name + " declaration not found");
        var next = source.IndexOf("\n        private ", declaration.Index + declaration.Length, StringComparison.Ordinal);
        return next < 0 ? source.Substring(declaration.Index) : source.Substring(declaration.Index, next - declaration.Index);
    }

    private static string Read(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(new[] { root!.FullName }.Concat(parts).ToArray()));
    }
}
