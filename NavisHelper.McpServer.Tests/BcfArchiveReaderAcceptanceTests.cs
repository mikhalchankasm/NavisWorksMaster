using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #755 (slice beta of #747): read BCF 2.1 and 3.0 archives.
public sealed class BcfArchiveReaderAcceptanceTests
{
    private static readonly Guid TopicA = new Guid("c1000000-0000-4000-8000-000000000001");
    private static readonly Guid TopicB = new Guid("c1000000-0000-4000-8000-000000000002");
    private static readonly Guid ViewA = new Guid("c1000000-0000-4000-8000-0000000000a1");
    private static readonly Guid ViewB = new Guid("c1000000-0000-4000-8000-0000000000b2");
    private static readonly Guid CommentA = new Guid("c1000000-0000-4000-8000-0000000000c1");
    private static readonly Guid CommentB = new Guid("c1000000-0000-4000-8000-0000000000c2");
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 7, 7, 7 };

    [Fact]
    public void Read_RestoresEverythingTheWriterWrote()
    {
        var written = new BcfDocument
        {
            Project = new BcfProject { ProjectId = "p-1", Name = "Plant" },
            Topics =
            {
                new BcfTopic
                {
                    Guid = TopicA, TopicType = "Clash", TopicStatus = "Open", Title = "Duct vs beam", Priority = "High",
                    Labels = { "MEP", "Structure" }, CreationDate = new DateTimeOffset(2026, 12, 1, 10, 0, 0, 123, TimeSpan.FromHours(3)),
                    CreationAuthor = "author@example.com", ModifiedDate = new DateTimeOffset(2026, 12, 2, 11, 0, 0, TimeSpan.Zero),
                    ModifiedAuthor = "editor@example.com", AssignedTo = "mep@example.com", Description = "Move the duct",
                    Comments =
                    {
                        new BcfComment { Guid = CommentA, Date = new DateTimeOffset(2026, 12, 1, 10, 5, 0, TimeSpan.Zero), Author = "a", Text = "See view", ReferencesViewpoint = true },
                        new BcfComment { Guid = CommentB, Date = new DateTimeOffset(2026, 12, 1, 10, 6, 0, TimeSpan.Zero), Author = "b", Text = "Agreed" },
                    },
                    Viewpoint = new BcfViewpoint
                    {
                        Guid = ViewA, DefaultVisibility = false,
                        SelectedComponents = { new BcfComponent { IfcGuid = "2O2Fr$t4X7Zf8NOew3FLOH", OriginatingSystem = "Revit", AuthoringToolId = "12345" } },
                        PerspectiveCamera = new BcfPerspectiveCamera
                        {
                            ViewPoint = new BcfVector(1.25, -2.5, 3), Direction = new BcfVector(0, 1, 0), UpVector = new BcfVector(0, 0, 1), FieldOfView = 47.5,
                        },
                        ClippingPlanes = { new BcfClippingPlane { Location = new BcfVector(0, 0, 4.5), Direction = new BcfVector(0, 0, 1) } },
                    },
                    SnapshotPng = Png,
                },
                new BcfTopic
                {
                    Guid = TopicB, Title = "Ortho", CreationDate = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero), CreationAuthor = "c",
                    Viewpoint = new BcfViewpoint
                    {
                        Guid = ViewB,
                        OrthogonalCamera = new BcfOrthogonalCamera
                        {
                            ViewPoint = new BcfVector(0, 0, 10), Direction = new BcfVector(0, 0, -1), UpVector = new BcfVector(0, 1, 0), ViewToWorldScale = 12.5,
                        },
                    },
                },
            },
        };
        var stream = new MemoryStream();
        BcfArchiveWriter.Write(written, stream);
        stream.Position = 0;

        var result = BcfArchiveReader.Read(stream);

        Assert.Equal("2.1", result.Version);
        Assert.Empty(result.Warnings);
        Assert.Equal("p-1", result.Document.Project.ProjectId);
        Assert.Equal("Plant", result.Document.Project.Name);
        Assert.Equal(2, result.Document.Topics.Count);
        var a = result.Document.Topics.Single(t => t.Guid == TopicA);
        AssertTopicA(a, written.Topics[0].CreationDate, written.Topics[0].ModifiedDate);
        Assert.Equal(Png, a.SnapshotPng);
        Assert.Equal(ViewA, a.Viewpoint.Guid);
        Assert.Equal(47.5, a.Viewpoint.PerspectiveCamera.FieldOfView);
        Assert.Equal(4.5, a.Viewpoint.ClippingPlanes.Single().Location.Z);
        Assert.Equal(new[] { true, false }, a.Comments.Select(c => c.ReferencesViewpoint));
        var b = result.Document.Topics.Single(t => t.Guid == TopicB);
        Assert.Null(b.SnapshotPng);
        Assert.Null(b.Viewpoint.PerspectiveCamera);
        Assert.Equal(12.5, b.Viewpoint.OrthogonalCamera.ViewToWorldScale);
        Assert.True(b.Viewpoint.DefaultVisibility);
        Assert.Empty(b.Comments);
        Assert.Empty(b.Labels);
    }

    [Fact]
    public void Read_ReadsTheBcf30LayoutUnderARussianCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("ru-RU");
        try
        {
            var result = BcfArchiveReader.Read(Zip(Bcf30Entries()));

            Assert.Equal("3.0", result.Version);
            Assert.Empty(result.Warnings);
            Assert.Equal("p-1", result.Document.Project.ProjectId);
            Assert.Equal("Plant", result.Document.Project.Name);
            var topic = result.Document.Topics.Single();
            AssertTopicA(topic, new DateTimeOffset(2026, 12, 1, 10, 0, 0, 123, TimeSpan.FromHours(3)),
                new DateTimeOffset(2026, 12, 2, 11, 0, 0, TimeSpan.Zero));
            Assert.Equal(ViewA, topic.Viewpoint.Guid);
            Assert.Equal(Png, topic.SnapshotPng);
            Assert.Null(topic.Viewpoint.OrthogonalCamera);
            Assert.Equal(47.5, topic.Viewpoint.PerspectiveCamera.FieldOfView);
            Assert.Equal(1.25, topic.Viewpoint.PerspectiveCamera.ViewPoint.X);
            Assert.Equal(4.5, topic.Viewpoint.ClippingPlanes.Single().Location.Z);
            Assert.Equal(new[] { true, false }, topic.Comments.Select(c => c.ReferencesViewpoint));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Read_SkipsBrokenTopicsWithAWarningAndKeepsTheRest()
    {
        var entries = Bcf21Entries();
        entries["broken/markup.bcf"] = "<Markup><Topic Guid=";
        entries["dup-b/markup.bcf"] = Markup21(TopicA, "Duplicate");
        entries["dtd/markup.bcf"] = "<?xml version=\"1.0\"?><!DOCTYPE Markup [<!ENTITY x \"boom\">]>" +
            "<Markup><Topic Guid=\"c1000000-0000-4000-8000-0000000000d1\"><Title>&x;</Title>" +
            "<CreationDate>2026-12-01T00:00:00Z</CreationDate><CreationAuthor>x</CreationAuthor></Topic></Markup>";
        entries["huge/markup.bcf"] = "<Markup>" + new string(' ', 17 * 1024 * 1024) + "</Markup>";

        var result = BcfArchiveReader.Read(Zip(entries));

        Assert.Equal("Duct vs beam", result.Document.Topics.Single().Title);
        foreach (var folder in new[] { "broken", "dup-b", "dtd", "huge" })
            Assert.Contains(result.Warnings, w => w.Contains(folder));
    }

    [Fact]
    public void Read_DropsABadCameraOrSnapshotButKeepsTheTopic()
    {
        var entries = Bcf21Entries();
        entries[Folder(TopicA) + "viewpoint.bcfv"] = Visinfo(ViewA, "<PerspectiveCamera>" + Vector("CameraViewPoint", "abc", "2", "3") +
            Vector("CameraDirection", "0", "1", "0") + Vector("CameraUpVector", "0", "0", "1") + "<FieldOfView>60</FieldOfView></PerspectiveCamera>");
        entries[Folder(TopicA) + "snapshot.png"] = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 };

        var result = BcfArchiveReader.Read(Zip(entries));

        var topic = result.Document.Topics.Single();
        Assert.NotNull(topic.Viewpoint);
        Assert.Null(topic.Viewpoint.PerspectiveCamera);
        Assert.Null(topic.SnapshotPng);
        Assert.True(result.Warnings.Count(w => w.Contains(Folder(TopicA).TrimEnd('/'))) >= 2);
    }

    [Fact]
    public void Read_TreatsAMissingVersionFileAs21AndRejectsAnUnknownVersion()
    {
        var entries = Bcf21Entries();
        entries.Remove("bcf.version");
        var result = BcfArchiveReader.Read(Zip(entries));
        Assert.Equal("2.1", result.Version);
        Assert.Contains(result.Warnings, w => w.Contains("bcf.version"));
        Assert.Single(result.Document.Topics);

        entries["bcf.version"] = "<Version VersionId=\"4.0\"/>";
        Assert.Throws<NotSupportedException>(() => BcfArchiveReader.Read(Zip(entries)));
    }

    [Fact]
    public void Read_RejectsAnInputThatIsNotAZip()
    {
        Assert.Throws<InvalidDataException>(() => BcfArchiveReader.Read(new MemoryStream(Encoding.UTF8.GetBytes("not a zip"))));
    }

    [Fact]
    public void Read_AcceptsBackslashEntryNames()
    {
        var entries = Bcf21Entries().ToDictionary(e => e.Key.Replace('/', '\\'), e => e.Value);

        var topic = BcfArchiveReader.Read(Zip(entries)).Document.Topics.Single();

        Assert.Equal(TopicA, topic.Guid);
        Assert.NotNull(topic.Viewpoint.PerspectiveCamera);
    }

    [Fact]
    public void Read_FromAPathLeavesTheFileUnlocked()
    {
        var path = Path.Combine(Path.GetTempPath(), "bcf-reader-" + Guid.NewGuid().ToString("N") + ".bcf");
        try
        {
            using (var file = File.Create(path))
                Zip(Bcf21Entries()).CopyTo(file);

            Assert.Single(BcfArchiveReader.Read(path).Document.Topics);
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Pre-PR review of #755.
    [Fact]
    public void Read_ACorruptEntryCostsOnlyItsTopic()
    {
        var entries = Bcf21Entries();
        entries["corrupt/markup.bcf"] = Markup21(TopicB, "Corrupt");
        var bytes = Zip(entries).ToArray();
        var name = Encoding.ASCII.GetBytes("corrupt/markup.bcf");
        var at = Enumerable.Range(0, bytes.Length - name.Length).First(i => bytes.Skip(i).Take(name.Length).SequenceEqual(name));
        bytes[at + name.Length + BitConverter.ToUInt16(bytes, at - 2)] = 0xFF;

        var result = BcfArchiveReader.Read(new MemoryStream(bytes));

        Assert.Equal(TopicA, result.Document.Topics.Single().Guid);
        Assert.Contains(result.Warnings, w => w.Contains("corrupt"));
    }

    [Fact]
    public void Read_ListedViewpointUsesOnlyTheFilesItNames()
    {
        var entries = Bcf30Entries();
        var f = Folder(TopicA);
        entries[f + "markup.bcf"] = ((string)entries[f + "markup.bcf"]).Replace("<Viewpoint>first.bcfv</Viewpoint>", "")
            .Replace("<Viewpoint>second.bcfv</Viewpoint>", "<Viewpoint>viewpoint.bcfv</Viewpoint>");
        entries[f + "viewpoint.bcfv"] = entries[f + "second.bcfv"];
        entries[f + "snapshot.png"] = Png;
        var withoutView = BcfArchiveReader.Read(Zip(entries)).Document.Topics.Single();
        entries[f + "markup.bcf"] = ((string)Bcf30Entries()[f + "markup.bcf"]).Replace("<Snapshot>first.png</Snapshot>", "");
        var withoutSnapshot = BcfArchiveReader.Read(Zip(entries)).Document.Topics.Single();

        Assert.Null(withoutView.Viewpoint);
        Assert.Equal(Png, withoutView.SnapshotPng);
        Assert.NotNull(withoutSnapshot.Viewpoint.PerspectiveCamera);
        Assert.Null(withoutSnapshot.SnapshotPng);
    }

    [Fact]
    public void Read_Bcf20SelectionAndInvalidViewpointRootsAndTimeOnlyDates()
    {
        var entries = Bcf21Entries();
        entries["bcf.version"] = "<Version VersionId=\"2.0\"/>";
        entries[Folder(TopicA) + "viewpoint.bcfv"] = $"<VisualizationInfo Guid=\"{ViewA}\"><Components>" +
            "<Component IfcGuid=\"sel\" Selected=\"true\"/><Component IfcGuid=\"other\" Selected=\"false\"/></Components></VisualizationInfo>";
        var bcf20 = BcfArchiveReader.Read(Zip(entries));
        entries[Folder(TopicA) + "viewpoint.bcfv"] = "<Unrelated/>";
        entries[Folder(TopicA) + "markup.bcf"] = Markup21(TopicA, "x").Replace("2026-12-01T10:00:00.123+03:00", "10:15:00");
        var odd = BcfArchiveReader.Read(Zip(entries));

        Assert.Equal("2.0", bcf20.Version);
        Assert.Equal(new[] { "sel" }, bcf20.Document.Topics.Single().Viewpoint.SelectedComponents.Select(c => c.IfcGuid));
        var topic = odd.Document.Topics.Single();
        Assert.Null(topic.Viewpoint);
        Assert.False(topic.Comments[0].ReferencesViewpoint);
        Assert.Equal(default(DateTimeOffset), topic.CreationDate);
        Assert.Contains(odd.Warnings, w => w.Contains("CreationDate"));
    }

    private static void AssertTopicA(BcfTopic topic, DateTimeOffset created, DateTimeOffset? modified)
    {
        Assert.Equal(TopicA, topic.Guid);
        Assert.Equal("Clash", topic.TopicType);
        Assert.Equal("Open", topic.TopicStatus);
        Assert.Equal("Duct vs beam", topic.Title);
        Assert.Equal("High", topic.Priority);
        Assert.Equal(new[] { "MEP", "Structure" }, topic.Labels);
        Assert.Equal(created, topic.CreationDate);
        Assert.Equal(created.Offset, topic.CreationDate.Offset);
        Assert.Equal("author@example.com", topic.CreationAuthor);
        Assert.Equal(modified, topic.ModifiedDate);
        Assert.Equal("editor@example.com", topic.ModifiedAuthor);
        Assert.Equal("mep@example.com", topic.AssignedTo);
        Assert.Equal("Move the duct", topic.Description);
        Assert.Equal(new[] { CommentA, CommentB }, topic.Comments.Select(c => c.Guid));
        Assert.Equal(new[] { "See view", "Agreed" }, topic.Comments.Select(c => c.Text));
        Assert.Equal(new[] { "a", "b" }, topic.Comments.Select(c => c.Author));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 5, 0, TimeSpan.Zero), topic.Comments[0].Date);
        Assert.False(topic.Viewpoint.DefaultVisibility);
        var component = topic.Viewpoint.SelectedComponents.Single();
        Assert.Equal("2O2Fr$t4X7Zf8NOew3FLOH", component.IfcGuid);
        Assert.Equal("Revit", component.OriginatingSystem);
        Assert.Equal("12345", component.AuthoringToolId);
    }

    private static Dictionary<string, object> Bcf21Entries()
    {
        return new Dictionary<string, object>
        {
            ["bcf.version"] = "<Version VersionId=\"2.1\"><DetailedVersion>2.1</DetailedVersion></Version>",
            [Folder(TopicA) + "markup.bcf"] = Markup21(TopicA, "Duct vs beam"),
            [Folder(TopicA) + "viewpoint.bcfv"] = Visinfo(ViewA, PerspectiveA()),
            [Folder(TopicA) + "snapshot.png"] = Png,
        };
    }

    private static Dictionary<string, object> Bcf30Entries()
    {
        var f = Folder(TopicA);
        return new Dictionary<string, object>
        {
            ["bcf.version"] = "<Version VersionId=\"3.0\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"/>",
            ["project.bcfp"] = "<ProjectInfo><Project ProjectId=\"p-1\"><Name>Plant</Name></Project></ProjectInfo>",
            ["extensions.xml"] = "<Extensions><TopicTypes><TopicType>Clash</TopicType></TopicTypes></Extensions>",
            [f + "markup.bcf"] =
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Markup xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
                $"<Topic Guid=\"{TopicA}\" TopicType=\"Clash\" TopicStatus=\"Open\"><Title>Duct vs beam</Title><Priority>High</Priority>" +
                "<Labels><Label>MEP</Label><Label>Structure</Label></Labels>" +
                "<CreationDate>2026-12-01T10:00:00.123+03:00</CreationDate><CreationAuthor>author@example.com</CreationAuthor>" +
                "<ModifiedDate>2026-12-02T11:00:00Z</ModifiedDate><ModifiedAuthor>editor@example.com</ModifiedAuthor>" +
                "<AssignedTo>mep@example.com</AssignedTo><Description>Move the duct</Description>" +
                $"<Comments><Comment Guid=\"{CommentA}\"><Date>2026-12-01T10:05:00Z</Date><Author>a</Author><Comment>See view</Comment>" +
                $"<Viewpoint Guid=\"{ViewA}\"/></Comment><Comment Guid=\"{CommentB}\"><Date>2026-12-01T10:06:00Z</Date><Author>b</Author>" +
                "<Comment>Agreed</Comment></Comment></Comments>" +
                $"<Viewpoints><ViewPoint Guid=\"{ViewA}\"><Viewpoint>first.bcfv</Viewpoint><Snapshot>first.png</Snapshot></ViewPoint>" +
                $"<ViewPoint Guid=\"{ViewB}\"><Viewpoint>second.bcfv</Viewpoint><Snapshot>second.png</Snapshot></ViewPoint></Viewpoints>" +
                "</Topic></Markup>",
            [f + "first.bcfv"] = Visinfo(ViewA, PerspectiveA().Replace("</PerspectiveCamera>", "<AspectRatio>1.78</AspectRatio></PerspectiveCamera>")),
            [f + "first.png"] = Png,
            [f + "second.bcfv"] = Visinfo(ViewB, "<OrthogonalCamera>" + Vector("CameraViewPoint", "0", "0", "9") +
                Vector("CameraDirection", "0", "0", "-1") + Vector("CameraUpVector", "0", "1", "0") + "<ViewToWorldScale>3</ViewToWorldScale></OrthogonalCamera>"),
            [f + "second.png"] = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 9 },
        };
    }

    private static string Markup21(Guid topic, string title)
    {
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Markup>" +
            $"<Topic Guid=\"{topic}\" TopicType=\"Clash\" TopicStatus=\"Open\"><Title>{title}</Title><Priority>High</Priority>" +
            "<Labels>MEP</Labels><Labels>Structure</Labels>" +
            "<CreationDate>2026-12-01T10:00:00.123+03:00</CreationDate><CreationAuthor>author@example.com</CreationAuthor>" +
            "<ModifiedDate>2026-12-02T11:00:00Z</ModifiedDate><ModifiedAuthor>editor@example.com</ModifiedAuthor>" +
            "<AssignedTo>mep@example.com</AssignedTo><Description>Move the duct</Description></Topic>" +
            $"<Comment Guid=\"{CommentA}\"><Date>2026-12-01T10:05:00Z</Date><Author>a</Author><Comment>See view</Comment>" +
            $"<Viewpoint Guid=\"{ViewA}\"/></Comment><Comment Guid=\"{CommentB}\"><Date>2026-12-01T10:06:00Z</Date><Author>b</Author>" +
            "<Comment>Agreed</Comment></Comment>" +
            $"<Viewpoints Guid=\"{ViewA}\"><Viewpoint>viewpoint.bcfv</Viewpoint><Snapshot>snapshot.png</Snapshot></Viewpoints></Markup>";
    }

    private static string Visinfo(Guid guid, string camera)
    {
        return $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><VisualizationInfo Guid=\"{guid}\"><Components><Selection>" +
            "<Component IfcGuid=\"2O2Fr$t4X7Zf8NOew3FLOH\"><OriginatingSystem>Revit</OriginatingSystem><AuthoringToolId>12345</AuthoringToolId></Component>" +
            "</Selection><Visibility DefaultVisibility=\"false\"/></Components>" + camera +
            "<ClippingPlanes><ClippingPlane>" + Vector("Location", "0", "0", "4.5") + Vector("Direction", "0", "0", "1") +
            "</ClippingPlane></ClippingPlanes></VisualizationInfo>";
    }

    private static string PerspectiveA()
    {
        return "<PerspectiveCamera>" + Vector("CameraViewPoint", "1.25", "-2.5", "3") + Vector("CameraDirection", "0", "1", "0") +
            Vector("CameraUpVector", "0", "0", "1") + "<FieldOfView>47.5</FieldOfView></PerspectiveCamera>";
    }

    private static string Vector(string name, string x, string y, string z) => $"<{name}><X>{x}</X><Y>{y}</Y><Z>{z}</Z></{name}>";

    private static string Folder(Guid topic) => topic.ToString("D") + "/";

    private static MemoryStream Zip(Dictionary<string, object> entries)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (var pair in entries)
            {
                var bytes = pair.Value as byte[] ?? new UTF8Encoding(false).GetBytes((string)pair.Value);
                using (var entry = archive.CreateEntry(pair.Key, CompressionLevel.Fastest).Open())
                    entry.Write(bytes, 0, bytes.Length);
            }
        }
        stream.Position = 0;
        return stream;
    }
}
