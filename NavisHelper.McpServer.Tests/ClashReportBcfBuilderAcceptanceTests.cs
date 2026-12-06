using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #761 slice gamma-1 (BCF epic #747): clash report rows -> BCF topics.
public sealed class ClashReportBcfBuilderAcceptanceTests
{
    private const string ResultGuid = "a1b2c3d4-0000-4000-8000-000000000001";
    private static readonly DateTimeOffset Generated = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.FromHours(3));
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 5 };

    [Fact]
    public void Build_MapsAReportRowToATopic()
    {
        var result = ClashReportBcfBuilder.Build(new[] { Row() }, Options());

        Assert.Empty(result.Warnings);
        var topic = result.Document.Topics.Single();
        Assert.Equal(Guid.Parse(ResultGuid), topic.Guid);
        Assert.Equal("MEP vs STR: Clash12", topic.Title);
        Assert.Equal("Clash", topic.TopicType);
        Assert.Equal("Active", topic.TopicStatus);
        Assert.Equal(new[] { "MEP vs STR" }, topic.Labels);
        Assert.Equal("mep@example.com", topic.AssignedTo);
        Assert.Equal("curator", topic.CreationAuthor);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), topic.CreationDate);
        foreach (var part in new[] { "Check the duct", "Duct 300x200", "Model/Level 1/Duct", "Beam B1", "Model/Level 1/Beam", "-50 mm" })
            Assert.Contains(part, topic.Description);
    }

    [Fact]
    public void Build_TurnsTheCameraAndClashBoxIntoAViewpointWithASnapshot()
    {
        var row = Row();
        ClashReportItem loaded = null;
        var options = Options();
        options.LoadSnapshotPng = item => { loaded = item; return Png; };

        var topic = ClashReportBcfBuilder.Build(new[] { row }, options).Document.Topics.Single();

        Assert.Same(row, loaded);
        Assert.Equal(Png, topic.SnapshotPng);
        var view = topic.Viewpoint;
        Assert.NotEqual(Guid.Empty, view.Guid);
        Assert.NotEqual(topic.Guid, view.Guid);
        Assert.Equal(45, view.PerspectiveCamera.FieldOfView, 9);
        Assert.Equal(10, view.PerspectiveCamera.ViewPoint.Z, 9);
        Assert.Equal(-1, view.PerspectiveCamera.Direction.Z, 9);
        Assert.Equal(6, view.ClippingPlanes.Count);
        Assert.Equal(1, view.ClippingPlanes.Max(p => p.Location.X), 9);
        Assert.Equal(view.Guid, ClashReportBcfBuilder.Build(new[] { Row() }, Options()).Document.Topics.Single().Viewpoint.Guid);
    }

    [Fact]
    public void Build_WithoutACameraWritesNoViewpointOrSnapshot()
    {
        var row = Row();
        row.Camera = null;
        var options = Options();
        options.LoadSnapshotPng = item => Png;

        var topic = ClashReportBcfBuilder.Build(new[] { row }, options).Document.Topics.Single();

        Assert.Null(topic.Viewpoint);
        Assert.Null(topic.SnapshotPng);
    }

    [Fact]
    public void Build_ABadCameraOrSnapshotCostsOnlyThatPartWithAWarning()
    {
        var badCamera = Row();
        badCamera.Camera.PositionX = double.NaN;
        var badSnapshot = Row();
        badSnapshot.ResultGuid = "a1b2c3d4-0000-4000-8000-000000000002";
        badSnapshot.ResultName = "Clash13";
        var options = Options();
        options.LoadSnapshotPng = item => item == badSnapshot ? throw new IOException("locked") : Png;

        var result = ClashReportBcfBuilder.Build(new[] { badCamera, badSnapshot }, options);

        Assert.Equal(2, result.Document.Topics.Count);
        Assert.Null(result.Document.Topics[0].Viewpoint);
        Assert.NotNull(result.Document.Topics[1].Viewpoint);
        Assert.Null(result.Document.Topics[1].SnapshotPng);
        Assert.Contains(result.Warnings, w => w.Contains("Clash12"));
        Assert.Contains(result.Warnings, w => w.Contains("Clash13") && w.Contains("locked"));
    }

    [Fact]
    public void Build_MissingGuidsAreStableAndDuplicatesKeepTheFirst()
    {
        var a = Row();
        a.ResultGuid = "";
        var again = Row();
        again.ResultGuid = null;
        var other = Row();
        other.ResultGuid = "not-a-guid";
        other.ResultName = "Clash99";
        var duplicate = Row();
        duplicate.Status = "Resolved";

        var first = ClashReportBcfBuilder.Build(new[] { a, other, Row(), duplicate, null }, Options());
        var second = ClashReportBcfBuilder.Build(new[] { again }, Options());

        var topics = first.Document.Topics;
        Assert.Equal(3, topics.Count);
        Assert.NotEqual(Guid.Empty, topics[0].Guid);
        Assert.Equal(topics[0].Guid, second.Document.Topics.Single().Guid);
        Assert.NotEqual(topics[0].Guid, topics[1].Guid);
        Assert.Equal("Active", topics.Single(t => t.Guid == Guid.Parse(ResultGuid)).TopicStatus);
        Assert.Contains(first.Warnings, w => w.Contains(ResultGuid));
    }

    [Fact]
    public void Build_UsesTheReportTimeWhenTheCreatedTimeIsUnknown()
    {
        var row = Row();
        row.CreatedUtc = null;

        Assert.Equal(Generated, ClashReportBcfBuilder.Build(new[] { row }, Options()).Document.Topics.Single().CreationDate);
    }

    [Fact]
    public void Build_OutputSurvivesTheWriterAndTheReader()
    {
        var row = Row();
        row.Item1Name = "Duct\u0001 300x200";
        var options = Options();
        options.LoadSnapshotPng = item => Png;
        var stream = new MemoryStream();

        BcfArchiveWriter.Write(ClashReportBcfBuilder.Build(new[] { row }, options).Document, stream);
        stream.Position = 0;
        var read = BcfArchiveReader.Read(stream);

        Assert.Empty(read.Warnings);
        var topic = read.Document.Topics.Single();
        Assert.Equal("MEP vs STR: Clash12", topic.Title);
        Assert.Equal("Active", topic.TopicStatus);
        Assert.Equal(Png, topic.SnapshotPng);
        Assert.Equal(45, topic.Viewpoint.PerspectiveCamera.FieldOfView, 9);
        Assert.Contains("Duct 300x200", topic.Description);
    }

    [Fact]
    public void Build_RejectsBadArguments()
    {
        var options = Options();
        options.MetresPerModelUnit = 0;

        Assert.Throws<ArgumentNullException>(() => ClashReportBcfBuilder.Build(null, Options()));
        Assert.Throws<ArgumentNullException>(() => ClashReportBcfBuilder.Build(new[] { Row() }, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClashReportBcfBuilder.Build(new[] { Row() }, options));
    }

    // Pre-PR review of #761.
    [Fact]
    public void Build_FallbackGuidsDoNotCollideAndAreVersion3()
    {
        var left = Row();
        left.ResultGuid = "";
        left.TestName = "A|B";
        left.ResultName = "C";
        var right = Row();
        right.ResultGuid = "";
        right.TestName = "A";
        right.ResultName = "B|C";
        var nilA = Row();
        nilA.ResultGuid = Guid.Empty.ToString();
        nilA.ResultName = "Nil A";
        var nilB = Row();
        nilB.ResultGuid = Guid.Empty.ToString();
        nilB.ResultName = "Nil B";

        var topics = ClashReportBcfBuilder.Build(new[] { left, right, nilA, nilB }, Options()).Document.Topics;

        Assert.Equal(4, topics.Select(t => t.Guid).Distinct().Count());
        Assert.DoesNotContain(topics, t => t.Guid == Guid.Empty);
        foreach (var guid in topics.Select(t => t.Guid).Concat(topics.Select(t => t.Viewpoint.Guid)))
            Assert.Equal('3', guid.ToString("D")[14]);
    }

    private static ClashReportBcfOptions Options()
    {
        return new ClashReportBcfOptions { MetresPerModelUnit = 0.001, Author = "curator", GeneratedAt = Generated };
    }

    private static ClashReportItem Row()
    {
        return new ClashReportItem
        {
            ResultGuid = ResultGuid,
            TestName = "MEP vs STR",
            ResultName = "Clash12",
            Status = "Active",
            AssignedTo = "mep@example.com",
            Description = "Check the duct",
            Distance = -50,
            Item1Name = "Duct 300x200",
            Item1Path = "Model/Level 1/Duct",
            Item2Name = "Beam B1",
            Item2Path = "Model/Level 1/Beam",
            CreatedUtc = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc),
            ClashBox = new BoundingBoxInfo
            {
                Min = new Point3Info { X = 0, Y = 0, Z = 0 },
                Max = new Point3Info { X = 1000, Y = 1000, Z = 1000 },
            },
            Camera = new SavedViewpointTransferCamera
            {
                RotationD = -1,
                PositionZ = 10000,
                Projection = "perspective",
                HeightField = Math.PI / 4,
            },
        };
    }
}
