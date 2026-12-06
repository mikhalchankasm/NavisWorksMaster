using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for BCF 2.1 export (issue #748, slice alpha-1 of #747).
// Element order follows the buildingSMART BCF 2.1 markup.xsd / visinfo.xsd sequences.
public sealed class BcfArchiveWriterAcceptanceTests
{
    private static readonly Guid FullTopic = new Guid("A1B2C3D4-0000-4000-8000-000000000001");
    private static readonly Guid FullViewpoint = new Guid("A1B2C3D4-0000-4000-8000-0000000000F1");
    private static readonly Guid FullComment = new Guid("A1B2C3D4-0000-4000-8000-0000000000C1");
    private static readonly Guid OrthoTopic = new Guid("B1B2C3D4-0000-4000-8000-000000000002");
    private static readonly Guid OrthoViewpoint = new Guid("B1B2C3D4-0000-4000-8000-0000000000F2");
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3 };

    [Fact]
    public void Write_ProducesTheBcf21LayoutWithLowercaseTopicFolders()
    {
        var parts = WriteParts(Document());
        var a = Lower(FullTopic);
        var b = Lower(OrthoTopic);

        var expected = new[]
        {
            "bcf.version", "project.bcfp",
            a + "/", a + "/markup.bcf", a + "/viewpoint.bcfv", a + "/snapshot.png",
            b + "/", b + "/markup.bcf", b + "/viewpoint.bcfv",
        };
        Assert.Equal(expected.OrderBy(x => x, StringComparer.Ordinal), parts.Keys.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(Png, parts[a + "/snapshot.png"]);

        var version = Xml(parts["bcf.version"]);
        Assert.Equal("Version", version.Name.LocalName);
        Assert.Equal("2.1", (string)version.Attribute("VersionId"));

        var project = Xml(parts["project.bcfp"]);
        Assert.Equal("ProjectExtension", project.Name.LocalName);
        Assert.Equal("Port", (string)project.Element("Project").Element("Name"));
    }

    [Fact]
    public void Write_WritesMarkupInSchemaOrder()
    {
        var parts = WriteParts(Document());
        var markup = Xml(parts[Lower(FullTopic) + "/markup.bcf"]);

        Assert.Equal("Markup", markup.Name.LocalName);
        Assert.Equal(new[] { "Topic", "Comment", "Viewpoints" }, Names(markup));

        var topic = markup.Element("Topic");
        Assert.Equal(Lower(FullTopic), (string)topic.Attribute("Guid"));
        Assert.Equal("Clash", (string)topic.Attribute("TopicType"));
        Assert.Equal("Active", (string)topic.Attribute("TopicStatus"));
        Assert.Equal(
            new[]
            {
                "Title", "Priority", "Labels", "Labels", "CreationDate", "CreationAuthor",
                "ModifiedDate", "ModifiedAuthor", "AssignedTo", "Description",
            },
            Names(topic));
        Assert.Equal("Pipe <A> & duct \"B\"", (string)topic.Element("Title"));
        Assert.Equal(new[] { "Clash", "MEP" }, topic.Elements("Labels").Select(x => x.Value));
        Assert.Equal("2026-12-06T10:15:30.000+03:00", (string)topic.Element("CreationDate"));
        Assert.Equal("2026-12-06T11:00:00.250+03:00", (string)topic.Element("ModifiedDate"));

        var comment = markup.Element("Comment");
        Assert.Equal(Lower(FullComment), (string)comment.Attribute("Guid"));
        Assert.Equal(new[] { "Date", "Author", "Comment", "Viewpoint" }, Names(comment));
        Assert.Equal("Move the duct up 200 mm.", (string)comment.Element("Comment"));
        Assert.Equal(Lower(FullViewpoint), (string)comment.Element("Viewpoint").Attribute("Guid"));

        var viewpoints = markup.Element("Viewpoints");
        Assert.Equal(Lower(FullViewpoint), (string)viewpoints.Attribute("Guid"));
        Assert.Equal(new[] { "Viewpoint", "Snapshot" }, Names(viewpoints));
        Assert.Equal("viewpoint.bcfv", (string)viewpoints.Element("Viewpoint"));
        Assert.Equal("snapshot.png", (string)viewpoints.Element("Snapshot"));
    }

    [Fact]
    public void Write_OmitsOptionalMarkupThatIsNotSet()
    {
        var parts = WriteParts(Document());
        var markup = Xml(parts[Lower(OrthoTopic) + "/markup.bcf"]);

        Assert.Equal(new[] { "Topic", "Viewpoints" }, Names(markup));
        Assert.Equal(new[] { "Title", "CreationDate", "CreationAuthor" }, Names(markup.Element("Topic")));
        Assert.Null(markup.Element("Topic").Attribute("TopicStatus"));
        Assert.Equal(new[] { "Viewpoint" }, Names(markup.Element("Viewpoints")));
    }

    [Fact]
    public void Write_WritesVisualizationInfoInSchemaOrder()
    {
        var parts = WriteParts(Document());
        var info = Xml(parts[Lower(FullTopic) + "/viewpoint.bcfv"]);

        Assert.Equal("VisualizationInfo", info.Name.LocalName);
        Assert.Equal(Lower(FullViewpoint), (string)info.Attribute("Guid"));
        Assert.Equal(new[] { "Components", "PerspectiveCamera", "ClippingPlanes" }, Names(info));

        var components = info.Element("Components");
        Assert.Equal(new[] { "Selection", "Visibility" }, Names(components));
        Assert.Equal("true", (string)components.Element("Visibility").Attribute("DefaultVisibility"));
        var component = components.Element("Selection").Element("Component");
        Assert.Equal("2O2Fr$t4X7Zf8NOew3FLOH", (string)component.Attribute("IfcGuid"));
        Assert.Equal(new[] { "OriginatingSystem", "AuthoringToolId" }, Names(component));
        Assert.Equal("Revit", (string)component.Element("OriginatingSystem"));
        Assert.Equal("123456", (string)component.Element("AuthoringToolId"));

        var camera = info.Element("PerspectiveCamera");
        Assert.Equal(new[] { "CameraViewPoint", "CameraDirection", "CameraUpVector", "FieldOfView" }, Names(camera));
        AssertVector(camera.Element("CameraViewPoint"), 12.5, -3.25, 4.0);
        AssertVector(camera.Element("CameraDirection"), 0.0, 1.0, 0.0);
        AssertVector(camera.Element("CameraUpVector"), 0.0, 0.0, 1.0);
        Assert.Equal(48.5, D(camera.Element("FieldOfView")));

        var planes = info.Element("ClippingPlanes").Elements("ClippingPlane").ToList();
        Assert.Equal(2, planes.Count);
        Assert.Equal(new[] { "Location", "Direction" }, Names(planes[0]));
        AssertVector(planes[0].Element("Location"), 11.0, 0.0, 0.0);
        AssertVector(planes[0].Element("Direction"), -1.0, 0.0, 0.0);
        AssertVector(planes[1].Element("Direction"), 1.0, 0.0, 0.0);
    }

    [Fact]
    public void Write_WritesAnOrthogonalCameraAndAVisibilityWithoutSelection()
    {
        var parts = WriteParts(Document());
        var info = Xml(parts[Lower(OrthoTopic) + "/viewpoint.bcfv"]);

        Assert.Equal(new[] { "Components", "OrthogonalCamera" }, Names(info));
        Assert.Equal(new[] { "Visibility" }, Names(info.Element("Components")));
        var camera = info.Element("OrthogonalCamera");
        Assert.Equal(new[] { "CameraViewPoint", "CameraDirection", "CameraUpVector", "ViewToWorldScale" }, Names(camera));
        AssertVector(camera.Element("CameraDirection"), 0.0, 0.0, -1.0);
        Assert.Equal(7.125, D(camera.Element("ViewToWorldScale")));
    }

    [Fact]
    public void Write_UsesNoNamespaceNoBomAndInvariantNumbersUnderRussianCulture()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        Dictionary<string, byte[]> parts;
        try
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("ru-RU");
            parts = WriteParts(Document());
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }

        foreach (var name in parts.Keys.Where(n => !n.EndsWith("/", StringComparison.Ordinal) && !n.EndsWith(".png", StringComparison.Ordinal)))
        {
            var bytes = parts[name];
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, name + " has a BOM");
            Assert.Equal(string.Empty, Xml(bytes).Name.NamespaceName);
        }

        var camera = Xml(parts[Lower(FullTopic) + "/viewpoint.bcfv"]).Element("PerspectiveCamera");
        Assert.Equal("-3.25", (string)camera.Element("CameraViewPoint").Element("Y"));
    }

    [Fact]
    public void Write_ToPathCreatesTheSameArchive()
    {
        var path = Path.Combine(Path.GetTempPath(), "bcf-acceptance-" + Guid.NewGuid().ToString("N") + ".bcf");
        try
        {
            BcfArchiveWriter.Write(Document(), path);
            using (var archive = ZipFile.OpenRead(path))
            {
                Assert.Contains(archive.Entries, e => e.FullName == Lower(FullTopic) + "/markup.bcf");
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Pre-PR review of #748 (codex-review.ps1): the findings below are part of the acceptance.
    [Fact]
    public void Write_DropsCharactersXmlCannotCarry()
    {
        var document = Document();
        document.Topics[0].Title = "Pipe\u0001 A\u0008";
        document.Topics[0].Description = "line 1\nline 2\u000B";

        var topic = Xml(WriteParts(document)[Lower(FullTopic) + "/markup.bcf"]).Element("Topic");

        Assert.Equal("Pipe A", (string)topic.Element("Title"));
        Assert.Equal("line 1\nline 2", (string)topic.Element("Description"));
    }

    [Fact]
    public void Write_ToPathKeepsTheExistingFileWhenTheExportFails()
    {
        var path = Path.Combine(Path.GetTempPath(), "bcf-acceptance-" + Guid.NewGuid().ToString("N") + ".bcf");
        try
        {
            File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4 });
            var document = Document();
            document.Topics[0].Viewpoint.PerspectiveCamera.FieldOfView = double.NaN;

            Assert.Throws<ArgumentException>(() => BcfArchiveWriter.Write(document, path));

            Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(path));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path), Path.GetFileName(path) + "*"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Write_RejectsNonFiniteNumbers()
    {
        var document = Document();
        document.Topics[0].Viewpoint.ClippingPlanes[0].Location = new BcfVector(double.PositiveInfinity, 0.0, 0.0);

        var error = Assert.Throws<ArgumentException>(() => WriteParts(document));
        Assert.Contains("finite", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_RejectsDuplicateAndEmptyTopicGuids()
    {
        var duplicate = Document();
        duplicate.Topics[1].Guid = FullTopic;
        Assert.Contains(Lower(FullTopic), Assert.Throws<ArgumentException>(() => WriteParts(duplicate)).Message, StringComparison.Ordinal);

        var empty = Document();
        empty.Topics[1].Guid = Guid.Empty;
        Assert.Throws<ArgumentException>(() => WriteParts(empty));
    }

    [Fact]
    public void Write_ToAReusedStreamLeavesNoStaleArchiveBehind()
    {
        using (var stream = new MemoryStream())
        {
            var big = Document();
            big.Topics[0].SnapshotPng = Enumerable.Range(0, 64 * 1024).Select(i => (byte)(i * 7)).ToArray();
            BcfArchiveWriter.Write(big, stream);
            stream.Position = 0;
            var small = Document();
            small.Topics.RemoveAt(0);
            BcfArchiveWriter.Write(small, stream);

            stream.Position = 0;
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, true))
            {
                Assert.DoesNotContain(archive.Entries, e => e.FullName.StartsWith(Lower(FullTopic), StringComparison.Ordinal));
                Assert.Contains(archive.Entries, e => e.FullName == Lower(OrthoTopic) + "/markup.bcf");
            }
        }
    }

    [Fact]
    public void Write_SkipsASnapshotThatNoViewpointReferences()
    {
        var document = Document();
        document.Topics[1].SnapshotPng = Png;
        document.Topics[1].Viewpoint = null;

        var parts = WriteParts(document);

        Assert.DoesNotContain(Lower(OrthoTopic) + "/snapshot.png", parts.Keys);
        Assert.Null(Xml(parts[Lower(OrthoTopic) + "/markup.bcf"]).Element("Viewpoints"));
    }

    private static BcfDocument Document()
    {
        var offset = TimeSpan.FromHours(3);
        var full = new BcfTopic
        {
            Guid = FullTopic,
            TopicType = "Clash",
            TopicStatus = "Active",
            Title = "Pipe <A> & duct \"B\"",
            Priority = "Major",
            Labels = new List<string> { "Clash", "MEP" },
            CreationDate = new DateTimeOffset(2026, 12, 6, 10, 15, 30, offset),
            CreationAuthor = "navishelper",
            ModifiedDate = new DateTimeOffset(2026, 12, 6, 11, 0, 0, 250, offset),
            ModifiedAuthor = "reviewer",
            AssignedTo = "mep@example.com",
            Description = "Distance -0.120 m",
            Comments = new List<BcfComment>
            {
                new BcfComment
                {
                    Guid = FullComment,
                    Date = new DateTimeOffset(2026, 12, 6, 10, 20, 0, offset),
                    Author = "reviewer",
                    Text = "Move the duct up 200 mm.",
                    ReferencesViewpoint = true,
                },
            },
            Viewpoint = new BcfViewpoint
            {
                Guid = FullViewpoint,
                DefaultVisibility = true,
                SelectedComponents = new List<BcfComponent>
                {
                    new BcfComponent { IfcGuid = "2O2Fr$t4X7Zf8NOew3FLOH", OriginatingSystem = "Revit", AuthoringToolId = "123456" },
                },
                PerspectiveCamera = new BcfPerspectiveCamera
                {
                    ViewPoint = new BcfVector(12.5, -3.25, 4.0),
                    Direction = new BcfVector(0.0, 1.0, 0.0),
                    UpVector = new BcfVector(0.0, 0.0, 1.0),
                    FieldOfView = 48.5,
                },
                ClippingPlanes = new List<BcfClippingPlane>
                {
                    new BcfClippingPlane { Location = new BcfVector(11.0, 0.0, 0.0), Direction = new BcfVector(-1.0, 0.0, 0.0) },
                    new BcfClippingPlane { Location = new BcfVector(14.0, 0.0, 0.0), Direction = new BcfVector(1.0, 0.0, 0.0) },
                },
            },
            SnapshotPng = Png,
        };
        var ortho = new BcfTopic
        {
            Guid = OrthoTopic,
            Title = "Plan view",
            CreationDate = new DateTimeOffset(2026, 12, 6, 12, 0, 0, offset),
            CreationAuthor = "navishelper",
            Viewpoint = new BcfViewpoint
            {
                Guid = OrthoViewpoint,
                DefaultVisibility = true,
                OrthogonalCamera = new BcfOrthogonalCamera
                {
                    ViewPoint = new BcfVector(0.0, 0.0, 50.0),
                    Direction = new BcfVector(0.0, 0.0, -1.0),
                    UpVector = new BcfVector(0.0, 1.0, 0.0),
                    ViewToWorldScale = 7.125,
                },
            },
        };
        return new BcfDocument
        {
            Project = new BcfProject { ProjectId = "c0ffee00-0000-4000-8000-000000000000", Name = "Port" },
            Topics = new List<BcfTopic> { full, ortho },
        };
    }

    private static Dictionary<string, byte[]> WriteParts(BcfDocument document)
    {
        using (var stream = new MemoryStream())
        {
            BcfArchiveWriter.Write(document, stream);
            stream.Position = 0;
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                var parts = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                foreach (var entry in archive.Entries)
                {
                    using (var entryStream = entry.Open())
                    using (var copy = new MemoryStream())
                    {
                        entryStream.CopyTo(copy);
                        parts.Add(entry.FullName, copy.ToArray());
                    }
                }

                return parts;
            }
        }
    }

    private static XElement Xml(byte[] bytes)
    {
        using (var stream = new MemoryStream(bytes))
        {
            return XDocument.Load(stream).Root;
        }
    }

    private static string[] Names(XElement element) => element.Elements().Select(x => x.Name.LocalName).ToArray();

    private static string Lower(Guid guid) => guid.ToString("D").ToLowerInvariant();

    private static double D(XElement element) => double.Parse(element.Value, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static void AssertVector(XElement element, double x, double y, double z)
    {
        Assert.Equal(new[] { "X", "Y", "Z" }, Names(element));
        Assert.Equal(x, D(element.Element("X")));
        Assert.Equal(y, D(element.Element("Y")));
        Assert.Equal(z, D(element.Element("Z")));
    }
}
