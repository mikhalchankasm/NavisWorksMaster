using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #772 (slice epsilon-1 of #747): BCF topics -> saved-viewpoint import plan.
public sealed class BcfImportPlannerAcceptanceTests
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Plan_RoundTripsAReportTopicIntoAViewpointWithCameraAndBox()
    {
        var row = Row("c1000000-0000-4000-8000-000000000001", "Clash1", "Active");
        var document = ReadBack(ClashReportBcfBuilder.Build(new[] { row }, new ClashReportBcfOptions { MetresPerModelUnit = 0.001, GeneratedAt = Now }).Document);

        var plan = BcfImportPlanner.Plan(document, 0.001);

        Assert.Empty(plan.Warnings);
        var item = plan.Viewpoints.Single();
        Assert.Equal(Guid.Parse(row.ResultGuid), item.TopicGuid);
        Assert.Equal("001 MEP vs STR: Clash1", item.Name);
        Assert.Equal("MEP vs STR: Clash1", item.Title);
        Assert.Equal("Active", item.TopicStatus);
        Assert.Equal("Active", item.ClashStatus);
        Assert.Equal("perspective", item.Camera.Projection, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(5000, item.Camera.PositionZ, 6);
        Assert.Equal(0, item.SectionBox.Min.X, 6);
        Assert.Equal(1000, item.SectionBox.Max.Z, 6);
        Assert.Contains(item.CommentLines, line => line.Contains("Model/Duct"));
    }

    [Theory]
    [InlineData("New", "New")]
    [InlineData("open", "Active")]
    [InlineData("In Progress", "Active")]
    [InlineData("InProgress", "Active")]
    [InlineData("Reopened", "Active")]
    [InlineData("Reviewed", "Reviewed")]
    [InlineData("APPROVED", "Approved")]
    [InlineData("Resolved", "Resolved")]
    [InlineData(" closed ", "Resolved")]
    [InlineData("Done", "Resolved")]
    [InlineData("Fixed", "Resolved")]
    public void Plan_MapsBcfStatusesToClashStatuses(string topicStatus, string clashStatus)
    {
        var plan = BcfImportPlanner.Plan(Document(new BcfTopic { Guid = Guid.NewGuid(), Title = "T", TopicStatus = topicStatus }), 0.001);

        Assert.Equal(clashStatus, plan.Viewpoints.Single().ClashStatus);
        Assert.Empty(plan.Warnings);
    }

    [Fact]
    public void Plan_AnUnknownStatusGivesNoClashStatusAndAWarning()
    {
        var plan = BcfImportPlanner.Plan(Document(new BcfTopic { Guid = Guid.NewGuid(), Title = "Odd", TopicStatus = "Waiting for client" }), 0.001);

        Assert.Null(plan.Viewpoints.Single().ClashStatus);
        Assert.Contains(plan.Warnings, w => w.Contains("Waiting for client"));
    }

    [Fact]
    public void Plan_AnEmptyStatusGivesNoClashStatusAndNoWarning()
    {
        var plan = BcfImportPlanner.Plan(Document(new BcfTopic { Guid = Guid.NewGuid(), Title = "Quiet" }), 0.001);

        Assert.Null(plan.Viewpoints.Single().ClashStatus);
        Assert.Empty(plan.Warnings);
    }

    [Fact]
    public void Plan_NamesAreNumberedSanitisedAndBounded()
    {
        var plan = BcfImportPlanner.Plan(Document(
            new BcfTopic { Guid = Guid.NewGuid(), Title = "Duct / beam\u0001 clash\t" },
            new BcfTopic { Guid = Guid.NewGuid(), Title = "" },
            new BcfTopic { Guid = Guid.NewGuid(), Title = new string('x', 300) }), 0.001);

        Assert.Equal("001 Duct - beam clash", plan.Viewpoints[0].Name);
        Assert.Equal("002 Topic", plan.Viewpoints[1].Name);
        Assert.True(plan.Viewpoints[2].Name.Length <= 124);
        Assert.StartsWith("003 xxx", plan.Viewpoints[2].Name);
    }

    [Fact]
    public void Plan_ATopicWithoutACameraIsPlannedWithoutCameraAndNotWarned()
    {
        var plan = BcfImportPlanner.Plan(Document(new BcfTopic { Guid = Guid.NewGuid(), Title = "No view" }), 0.001);

        var item = plan.Viewpoints.Single();
        Assert.Null(item.Camera);
        Assert.Null(item.SectionBox);
        Assert.Empty(plan.Warnings);
    }

    [Fact]
    public void Plan_ABadCameraCostsOnlyTheCameraWithAWarning()
    {
        var topic = new BcfTopic
        {
            Guid = Guid.NewGuid(),
            Title = "Zero direction",
            Viewpoint = new BcfViewpoint
            {
                Guid = Guid.NewGuid(),
                PerspectiveCamera = new BcfPerspectiveCamera { ViewPoint = new BcfVector(1, 2, 3), Direction = new BcfVector(0, 0, 0), UpVector = new BcfVector(0, 0, 1), FieldOfView = 60 },
            },
        };

        var plan = BcfImportPlanner.Plan(Document(topic), 0.001);

        Assert.Null(plan.Viewpoints.Single().Camera);
        Assert.Contains(plan.Warnings, w => w.Contains("Zero direction"));
    }

    [Fact]
    public void Plan_CommentsFollowTheDescriptionWithAuthorAndDate()
    {
        var topic = new BcfTopic
        {
            Guid = Guid.NewGuid(),
            Title = "Talk",
            Description = "Move the duct",
            Comments =
            {
                new BcfComment { Guid = Guid.NewGuid(), Author = "anna", Date = new DateTimeOffset(2026, 12, 2, 9, 30, 0, TimeSpan.Zero), Text = "Agreed" },
            },
        };

        var lines = BcfImportPlanner.Plan(Document(topic), 0.001).Viewpoints.Single().CommentLines;

        Assert.Equal("Move the duct", lines[0]);
        Assert.Equal("anna (2026-12-02 09:30): Agreed", lines[1]);
    }

    [Fact]
    public void Plan_RejectsBadArguments()
    {
        Assert.Throws<ArgumentNullException>(() => BcfImportPlanner.Plan(null, 0.001));
        Assert.Throws<ArgumentOutOfRangeException>(() => BcfImportPlanner.Plan(new BcfDocument(), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BcfImportPlanner.Plan(new BcfDocument(), double.NaN));
    }

    // Pre-PR review of #772.
    [Fact]
    public void Plan_TruncationNeverSplitsASurrogatePair()
    {
        var plan = BcfImportPlanner.Plan(Document(new BcfTopic { Guid = Guid.NewGuid(), Title = new string('a', 119) + "😀 tail" }), 0.001);

        var name = plan.Viewpoints.Single().Name;
        Assert.False(char.IsHighSurrogate(name[name.Length - 1]), "name ends with a lone high surrogate");
        Assert.True(name.Length <= 124);
    }

    private static BcfDocument Document(params BcfTopic[] topics)
    {
        var document = new BcfDocument();
        document.Topics.AddRange(topics);
        return document;
    }

    private static BcfDocument ReadBack(BcfDocument document)
    {
        var stream = new MemoryStream();
        BcfArchiveWriter.Write(document, stream);
        stream.Position = 0;
        return BcfArchiveReader.Read(stream).Document;
    }

    private static ClashReportItem Row(string guid, string name, string status)
    {
        return new ClashReportItem
        {
            ResultGuid = guid,
            TestName = "MEP vs STR",
            ResultName = name,
            Status = status,
            Item1Path = "Model/Duct",
            Item2Path = "Model/Beam",
            ClashBox = new BoundingBoxInfo
            {
                Min = new Point3Info { X = 0, Y = 0, Z = 0 },
                Max = new Point3Info { X = 1000, Y = 1000, Z = 1000 },
            },
            Camera = new SavedViewpointTransferCamera { RotationD = 1, PositionZ = 5000, Projection = "perspective", HeightField = 0.8 },
        };
    }
}
