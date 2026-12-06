using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace NavisHelper.Agent.Contracts
{
    public static class BcfArchiveWriter
    {
        private static readonly DateTimeOffset EntryTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

        /// <summary>Writes a BCF 2.1 archive, leaving the caller's stream open.</summary>
        public static void Write(BcfDocument document, Stream output)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            if (output == null) throw new ArgumentNullException(nameof(output));

            using (var archive = new ZipArchive(output, ZipArchiveMode.Create, true))
            {
                WriteXml(archive, "bcf.version", new XElement("Version", new XAttribute("VersionId", "2.1"),
                    new XElement("DetailedVersion", "2.1")));
                if (document.Project != null)
                {
                    var project = document.Project;
                    WriteXml(archive, "project.bcfp", new XElement("ProjectExtension",
                        new XElement("Project", OptionalAttribute("ProjectId", project.ProjectId),
                            new XElement("Name", project.Name ?? string.Empty)),
                        new XElement("ExtensionSchema", string.Empty)));
                }

                foreach (var topic in Items(document.Topics))
                {
                    var folder = Id(topic.Guid) + "/";
                    CreateEntry(archive, folder);
                    WriteXml(archive, folder + "markup.bcf", Markup(topic));
                    if (topic.Viewpoint != null)
                        WriteXml(archive, folder + "viewpoint.bcfv", Visualization(topic.Viewpoint));
                    if (HasSnapshot(topic))
                    {
                        using (var stream = CreateEntry(archive, folder + "snapshot.png").Open())
                            stream.Write(topic.SnapshotPng, 0, topic.SnapshotPng.Length);
                    }
                }
            }
        }

        public static void Write(BcfDocument document, string path)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            if (path == null) throw new ArgumentNullException(nameof(path));
            using (var stream = File.Create(path))
                Write(document, stream);
        }

        private static XElement Markup(BcfTopic topic)
        {
            var root = new XElement("Markup",
                new XElement("Topic", new XAttribute("Guid", Id(topic.Guid)),
                    OptionalAttribute("TopicType", topic.TopicType), OptionalAttribute("TopicStatus", topic.TopicStatus),
                    new XElement("Title", topic.Title ?? string.Empty), OptionalElement("Priority", topic.Priority),
                    Items(topic.Labels).Select(label => new XElement("Labels", label ?? string.Empty)),
                    new XElement("CreationDate", Date(topic.CreationDate)),
                    new XElement("CreationAuthor", topic.CreationAuthor ?? string.Empty),
                    topic.ModifiedDate.HasValue ? new XElement("ModifiedDate", Date(topic.ModifiedDate.Value)) : null,
                    OptionalElement("ModifiedAuthor", topic.ModifiedAuthor), OptionalElement("AssignedTo", topic.AssignedTo),
                    OptionalElement("Description", topic.Description)));
            foreach (var comment in Items(topic.Comments))
            {
                root.Add(new XElement("Comment", new XAttribute("Guid", Id(comment.Guid)),
                    new XElement("Date", Date(comment.Date)), new XElement("Author", comment.Author ?? string.Empty),
                    new XElement("Comment", comment.Text ?? string.Empty),
                    comment.ReferencesViewpoint && topic.Viewpoint != null
                        ? new XElement("Viewpoint", new XAttribute("Guid", Id(topic.Viewpoint.Guid))) : null));
            }
            if (topic.Viewpoint != null)
            {
                root.Add(new XElement("Viewpoints", new XAttribute("Guid", Id(topic.Viewpoint.Guid)),
                    new XElement("Viewpoint", "viewpoint.bcfv"),
                    HasSnapshot(topic) ? new XElement("Snapshot", "snapshot.png") : null));
            }
            return root;
        }

        private static XElement Visualization(BcfViewpoint viewpoint)
        {
            var components = new XElement("Components");
            if (viewpoint.SelectedComponents != null && viewpoint.SelectedComponents.Count > 0)
            {
                components.Add(new XElement("Selection", viewpoint.SelectedComponents.Select(component =>
                    new XElement("Component", OptionalAttribute("IfcGuid", component.IfcGuid),
                        OptionalElement("OriginatingSystem", component.OriginatingSystem),
                        OptionalElement("AuthoringToolId", component.AuthoringToolId)))));
            }
            components.Add(new XElement("Visibility",
                new XAttribute("DefaultVisibility", viewpoint.DefaultVisibility ? "true" : "false")));
            var root = new XElement("VisualizationInfo", new XAttribute("Guid", Id(viewpoint.Guid)), components);
            if (viewpoint.OrthogonalCamera != null)
            {
                var camera = viewpoint.OrthogonalCamera;
                root.Add(Camera("OrthogonalCamera", camera.ViewPoint, camera.Direction, camera.UpVector,
                    "ViewToWorldScale", camera.ViewToWorldScale));
            }
            if (viewpoint.PerspectiveCamera != null)
            {
                var camera = viewpoint.PerspectiveCamera;
                root.Add(Camera("PerspectiveCamera", camera.ViewPoint, camera.Direction, camera.UpVector,
                    "FieldOfView", camera.FieldOfView));
            }
            if (viewpoint.ClippingPlanes != null && viewpoint.ClippingPlanes.Count > 0)
            {
                root.Add(new XElement("ClippingPlanes", viewpoint.ClippingPlanes.Select(plane =>
                    new XElement("ClippingPlane", Vector("Location", plane.Location), Vector("Direction", plane.Direction)))));
            }
            return root;
        }

        private static XElement Camera(string name, BcfVector position, BcfVector direction, BcfVector up,
            string measureName, double measure)
        {
            return new XElement(name, Vector("CameraViewPoint", position), Vector("CameraDirection", direction),
                Vector("CameraUpVector", up), new XElement(measureName, Number(measure)));
        }

        private static XElement Vector(string name, BcfVector vector)
        {
            return new XElement(name, new XElement("X", Number(vector.X)), new XElement("Y", Number(vector.Y)),
                new XElement("Z", Number(vector.Z)));
        }

        private static XElement OptionalElement(string name, string value)
        {
            return string.IsNullOrEmpty(value) ? null : new XElement(name, value);
        }

        private static XAttribute OptionalAttribute(string name, string value)
        {
            return string.IsNullOrEmpty(value) ? null : new XAttribute(name, value);
        }

        private static IEnumerable<T> Items<T>(List<T> items)
        {
            return items ?? Enumerable.Empty<T>();
        }

        private static bool HasSnapshot(BcfTopic topic)
        {
            return topic.SnapshotPng != null && topic.SnapshotPng.Length > 0;
        }

        private static string Id(Guid guid)
        {
            return guid.ToString("D").ToLowerInvariant();
        }

        private static string Date(DateTimeOffset date)
        {
            return date.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
        }

        private static string Number(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static ZipArchiveEntry CreateEntry(ZipArchive archive, string path)
        {
            var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
            entry.LastWriteTime = EntryTime;
            return entry;
        }

        private static void WriteXml(ZipArchive archive, string path, XElement root)
        {
            using (var stream = CreateEntry(archive, path).Open())
            using (var writer = XmlWriter.Create(stream, new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(false),
                NewLineHandling = NewLineHandling.Entitize
            }))
            {
                writer.WriteStartDocument(true);
                root.WriteTo(writer);
                writer.WriteEndDocument();
            }
        }
    }
}
