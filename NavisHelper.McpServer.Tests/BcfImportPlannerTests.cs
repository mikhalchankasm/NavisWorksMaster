using System;
using System.Globalization;
using System.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class BcfImportPlannerTests
{
    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-0.001)]
    public void Plan_RejectsInvalidScaleEvenWithoutTopics(double factor)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => BcfImportPlanner.Plan(new BcfDocument(), factor));

        Assert.Equal("metresPerModelUnit", exception.ParamName);
    }

    [Fact]
    public void Plan_SkipsNullTopicsWithoutNumberingGapsAndPreservesOriginalFields()
    {
        var first = new BcfTopic { Guid = Guid.NewGuid(), Title = "  A\\B / C\u007f\t\n  D  ", TopicStatus = " open " };
        var second = new BcfTopic { Guid = Guid.NewGuid(), Title = null };
        var document = new BcfDocument { Topics = { null, first, null, second } };

        var plan = BcfImportPlanner.Plan(document, 1);

        Assert.Equal(new[] { first.Guid, second.Guid }, plan.Viewpoints.Select(item => item.TopicGuid));
        Assert.Equal("001 A-B - C D", plan.Viewpoints[0].Name);
        Assert.Equal(first.Title, plan.Viewpoints[0].Title);
        Assert.Equal(" open ", plan.Viewpoints[0].TopicStatus);
        Assert.Equal("Active", plan.Viewpoints[0].ClashStatus);
        Assert.Equal("002 Topic", plan.Viewpoints[1].Name);
        Assert.Equal(string.Empty, plan.Viewpoints[1].Title);
        Assert.Null(plan.Viewpoints[1].TopicStatus);
        Assert.Equal(4, document.Topics.Count);
        Assert.Empty(plan.Warnings);
    }

    [Theory]
    [InlineData(120)]
    [InlineData(121)]
    public void Plan_LimitsOnlyTheCleanedTitle(int length)
    {
        var title = new string('x', length);

        var item = BcfImportPlanner.Plan(Document(new BcfTopic { Title = title }), 1).Viewpoints.Single();

        Assert.Equal("001 " + new string('x', 120), item.Name);
        Assert.Equal(title, item.Title);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n ")]
    public void Plan_EmptyStatusDoesNotWarn(string status)
    {
        var plan = BcfImportPlanner.Plan(Document(new BcfTopic { TopicStatus = status }), 1);

        Assert.Null(plan.Viewpoints.Single().ClashStatus);
        Assert.Empty(plan.Warnings);
    }

    [Fact]
    public void Plan_UnknownStatusWarningIncludesOriginalTitleAndStatus()
    {
        var plan = BcfImportPlanner.Plan(Document(new BcfTopic { Title = "A/B", TopicStatus = " Waiting " }), 1);

        Assert.Null(plan.Viewpoints.Single().ClashStatus);
        var warning = Assert.Single(plan.Warnings);
        Assert.Contains("A/B", warning);
        Assert.Contains(" Waiting ", warning);
    }

    [Fact]
    public void Plan_CommentsKeepTheirOwnOffsetAndOrderWithInvariantDates()
    {
        var topic = new BcfTopic
        {
            Description = "Description",
            Comments =
            {
                null,
                new BcfComment { Author = "", Date = new DateTimeOffset(2026, 12, 2, 0, 15, 0, TimeSpan.FromHours(3)), Text = "First" },
                new BcfComment { Author = null, Date = new DateTimeOffset(2026, 12, 1, 23, 45, 0, TimeSpan.FromHours(-4)), Text = null },
            },
        };
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");

            var item = BcfImportPlanner.Plan(Document(topic), 1).Viewpoints.Single();

            Assert.Equal("001 Topic", item.Name);
            Assert.Equal(new[] { "Description", "unknown (2026-12-02 00:15): First", "unknown (2026-12-01 23:45): " }, item.CommentLines);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void Plan_ViewpointWithoutCameraDoesNotConvertClippingPlanes()
    {
        var topic = new BcfTopic { Viewpoint = new BcfViewpoint { ClippingPlanes = { null } } };

        var plan = BcfImportPlanner.Plan(Document(topic), 1);

        var item = Assert.Single(plan.Viewpoints);
        Assert.Null(item.Camera);
        Assert.Null(item.SectionBox);
        Assert.Empty(plan.Warnings);
    }

    [Fact]
    public void Plan_ConversionFailureClearsBothOutputsAndContinuesToNextTopic()
    {
        var badView = OrthogonalView();
        badView.ClippingPlanes.Add(new BcfClippingPlane { Location = new BcfVector(double.NaN, 0, 0) });
        var document = Document(new BcfTopic { Title = "Bad box", Viewpoint = badView });
        document.Topics.Add(new BcfTopic { Title = "Good camera", Viewpoint = OrthogonalView() });

        var plan = BcfImportPlanner.Plan(document, 0.001);

        Assert.Null(plan.Viewpoints[0].Camera);
        Assert.Null(plan.Viewpoints[0].SectionBox);
        Assert.Equal("Bad box: Plane location must be finite.", Assert.Single(plan.Warnings));
        var good = plan.Viewpoints[1];
        Assert.Equal("002 Good camera", good.Name);
        Assert.Equal("orthographic", good.Camera.Projection);
        Assert.Equal(1000, good.Camera.PositionX, 6);
        Assert.Equal(5000, good.Camera.HeightField.Value, 6);
        Assert.Null(good.SectionBox);
    }

    private static BcfDocument Document(BcfTopic topic)
    {
        return new BcfDocument { Topics = { topic } };
    }

    private static BcfViewpoint OrthogonalView()
    {
        return new BcfViewpoint
        {
            OrthogonalCamera = new BcfOrthogonalCamera
            {
                ViewPoint = new BcfVector(1, 2, 3),
                Direction = new BcfVector(0, 0, -1),
                UpVector = new BcfVector(0, 1, 0),
                ViewToWorldScale = 5,
            },
        };
    }
}
