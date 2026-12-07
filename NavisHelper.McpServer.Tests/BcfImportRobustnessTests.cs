using System.IO.Compression;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class BcfImportRobustnessTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("2", 2.0)]
    [InlineData("1.25e0", 1.25)]
    [InlineData("0", null)]
    [InlineData("-2", null)]
    [InlineData("NaN", null)]
    [InlineData("Infinity", null)]
    [InlineData("-Infinity", null)]
    [InlineData("1e999", null)]
    [InlineData("broken", null)]
    [InlineData("", null)]
    public void ReaderAndPlanner_KeepOnlyPositiveFiniteAspectRatios(string? aspectRatio, double? expected)
    {
        foreach (bool perspective in new[] { true, false })
        {
            using var input = new MemoryStream();
            using (var zip = new ZipArchive(input, ZipArchiveMode.Create, true))
            {
                Write(zip, "bcf.version", "<Version VersionId=\"3.0\"/>");
                Write(zip, "topic/markup.bcf", "<Markup><Topic Guid=\"c1000000-0000-4000-8000-000000000001\">"
                    + "<Title>Camera</Title><CreationDate>2026-12-01T00:00:00Z</CreationDate></Topic></Markup>");
                var camera = perspective ? "PerspectiveCamera" : "OrthogonalCamera";
                Write(zip, "topic/viewpoint.bcfv", "<VisualizationInfo><" + camera + ">"
                    + "<CameraViewPoint><X>0</X><Y>0</Y><Z>10</Z></CameraViewPoint>"
                    + "<CameraDirection><X>0</X><Y>0</Y><Z>-1</Z></CameraDirection>"
                    + "<CameraUpVector><X>0</X><Y>1</Y><Z>0</Z></CameraUpVector>"
                    + (perspective ? "<FieldOfView>60</FieldOfView>" : "<ViewToWorldScale>10</ViewToWorldScale>")
                    + (aspectRatio == null ? "" : "<AspectRatio>" + aspectRatio + "</AspectRatio>")
                    + "</" + camera + "></VisualizationInfo>");
            }
            input.Position = 0;

            var read = BcfArchiveReader.Read(input);
            var viewpoint = Assert.Single(read.Document.Topics).Viewpoint;
            Assert.NotNull(viewpoint);
            Assert.Equal(expected, perspective ? viewpoint.PerspectiveCamera.AspectRatio : viewpoint.OrthogonalCamera.AspectRatio);
            var planned = Assert.Single(BcfImportPlanner.Plan(read.Document, 1.0).Viewpoints);
            Assert.NotNull(planned.Camera);
            Assert.Equal(expected, planned.Camera.AspectRatio);
            Assert.Equal(aspectRatio != null && expected == null, read.Warnings.Any(warning => warning.Contains("Invalid AspectRatio")));
        }
    }

    private static void Write(ZipArchive zip, string path, string xml)
    {
        using var writer = new StreamWriter(zip.CreateEntry(path).Open());
        writer.Write(xml);
    }
}
