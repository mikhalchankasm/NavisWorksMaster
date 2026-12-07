using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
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
            Write(document, output, Preflight(document));
        }

        private static Dictionary<Guid, XElement> Preflight(BcfDocument document)
        {
            // Build viewpoints before opening the archive so invalid numbers cannot leave partial output.
            var viewpoints = new Dictionary<Guid, XElement>();
            foreach (var topic in Items(document.Topics))
            {
                if (topic.Guid == Guid.Empty || viewpoints.ContainsKey(topic.Guid))
                    throw new ArgumentException("Empty or duplicate topic GUID: " + Id(topic.Guid), nameof(document));
                HashSet<Guid> commentIds = null;
                foreach (var comment in Items(topic.Comments))
                {
                    if (commentIds == null) commentIds = new HashSet<Guid>();
                    if (comment == null || comment.Guid == Guid.Empty || !commentIds.Add(comment.Guid))
                        throw new ArgumentException("Invalid comment in topic: " + Id(topic.Guid), nameof(document));
                }
                viewpoints.Add(topic.Guid, topic.Viewpoint == null ? null : Visualization(topic.Viewpoint));
            }
            return viewpoints;
        }

        private static void Write(BcfDocument document, Stream output, Dictionary<Guid, XElement> viewpoints)
        {
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create, true))
            {
                WriteXml(archive, "bcf.version", new XElement("Version", new XAttribute("VersionId", "2.1"),
                    new XElement("DetailedVersion", "2.1")));
                if (document.Project != null)
                {
                    var project = document.Project;
                    WriteXml(archive, "project.bcfp", new XElement("ProjectExtension",
                        new XElement("Project", new XAttribute("ProjectId", ProjectId(project)),
                            new XElement("Name", project.Name ?? string.Empty)),
                        new XElement("ExtensionSchema", string.Empty)));
                }

                foreach (var topic in Items(document.Topics))
                {
                    var folder = Id(topic.Guid) + "/";
                    CreateEntry(archive, folder);
                    var snapshot = topic.Viewpoint == null ? null : topic.SnapshotPng;
                    if (topic.Viewpoint != null && (snapshot == null || snapshot.Length == 0))
                        snapshot = topic.SnapshotPngLoader?.Invoke();
                    var hasSnapshot = HasSnapshot(topic, snapshot);
                    var snapshotName = hasSnapshot
                        ? (snapshot.Length >= 3 && snapshot[0] == 0xFF && snapshot[1] == 0xD8 && snapshot[2] == 0xFF
                            ? "snapshot.jpg" : "snapshot.png") : null;
                    WriteXml(archive, folder + "markup.bcf", Markup(topic, snapshotName));
                    if (topic.Viewpoint != null)
                        WriteXml(archive, folder + "viewpoint.bcfv", viewpoints[topic.Guid]);
                    if (hasSnapshot)
                    {
                        using (var stream = CreateEntry(archive, folder + snapshotName).Open())
                            stream.Write(snapshot, 0, snapshot.Length);
                    }
                }
            }
            if (output.CanSeek)
            {
                long length;
                try { length = output.Length; }
                catch (NotSupportedException)
                {
                    try { output.SetLength(output.Position); }
                    catch (NotSupportedException) { }
                    return;
                }
                if (length > output.Position) output.SetLength(output.Position);
            }
        }

        public static void Write(BcfDocument document, string path)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            if (path == null) throw new ArgumentNullException(nameof(path));
            var viewpoints = Preflight(document);
            var target = Path.GetFullPath(path);
            var name = "~" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var temporary = Path.Combine(Path.GetDirectoryName(target), name + ".tmp");
            var backup = Path.Combine(Path.GetDirectoryName(target), name + ".bak");
            var temporaryCreated = false;
            var backupCreated = false;
            var replaceAttempted = false;
            var preserveTemporary = false;
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                {
                    temporaryCreated = true;
                    Write(document, stream, viewpoints);
                }
                if (File.Exists(target))
                {
                    if (File.Exists(backup)) throw new IOException("BCF backup path already exists.");
                    replaceAttempted = true;
                    try
                    {
                        File.Replace(temporary, target, backup);
                        backupCreated = true;
                    }
                    catch
                    {
                        if (File.Exists(target)) throw;
                        try
                        {
                            File.Move(temporary, target);
                            backupCreated = File.Exists(backup);
                        }
                        catch (Exception error)
                        {
                            preserveTemporary = true;
                            try { if (File.Exists(backup)) File.Move(backup, target); }
                            catch (Exception restoreError)
                            {
                                throw new IOException("BCF export and backup could not be moved to the destination. Saved at: "
                                    + temporary + "; backup: " + backup, new AggregateException(error, restoreError));
                            }
                            throw new IOException("BCF export could not be moved to the destination. Saved at: " + temporary, error);
                        }
                    }
                }
                else File.Move(temporary, target);
            }
            finally
            {
                // Backup cleanup must not turn a successful replacement into a failed export.
                try { if (backupCreated && File.Exists(target)) File.Delete(backup); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                if (temporaryCreated && !preserveTemporary && (File.Exists(target) || !replaceAttempted)) File.Delete(temporary);
            }
        }

        private static string ProjectId(BcfProject project)
        {
            if (!string.IsNullOrEmpty(project.ProjectId)) return project.ProjectId;
            byte[] bytes;
            using (var md5 = MD5.Create())
                bytes = md5.ComputeHash(Encoding.UTF8.GetBytes("navishelper-bcf-project|" + (project.Name ?? string.Empty)));
            bytes[7] = (byte)((bytes[7] & 0x0F) | 0x30);
            bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
            return Id(new Guid(bytes));
        }

        private static XElement Markup(BcfTopic topic, string snapshotName)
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
                    snapshotName != null ? new XElement("Snapshot", snapshotName) : null));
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

        private static bool HasSnapshot(BcfTopic topic, byte[] snapshot)
        {
            return topic.Viewpoint != null && snapshot != null && snapshot.Length > 0;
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
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new ArgumentException("BCF numbers must be finite.", nameof(value));
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static string XmlText(string value)
        {
            var text = new StringBuilder(value.Length);
            for (var i = 0; i < value.Length; i++)
            {
                if (char.IsSurrogatePair(value, i))
                {
                    text.Append(value[i]);
                    text.Append(value[++i]);
                }
                else if (XmlConvert.IsXmlChar(value[i])) text.Append(value[i]);
            }
            return text.ToString();
        }

        private static ZipArchiveEntry CreateEntry(ZipArchive archive, string path)
        {
            var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
            entry.LastWriteTime = EntryTime;
            return entry;
        }

        private static void WriteXml(ZipArchive archive, string path, XElement root)
        {
            foreach (var attribute in root.DescendantsAndSelf().Attributes())
                attribute.Value = XmlText(attribute.Value);
            foreach (var text in root.DescendantNodes().OfType<XText>())
                text.Value = XmlText(text.Value);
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
