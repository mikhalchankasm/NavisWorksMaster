using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class BcfReadResult
    {
        public string Version { get; set; }
        public BcfDocument Document { get; set; } = new BcfDocument();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public static class BcfArchiveReader
    {
        private const int XmlLimit = 16 * 1024 * 1024;
        private const int SnapshotLimit = 32 * 1024 * 1024;
        private static readonly byte[] PngSignature = { 137, 80, 78, 71, 13, 10, 26, 10 };

        /// <summary>Reads a BCF archive without closing the caller's stream.</summary>
        public static BcfReadResult Read(Stream input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (!input.CanSeek)
            {
                using (var buffer = new MemoryStream())
                {
                    var block = new byte[8192];
                    int count;
                    while ((count = input.Read(block, 0, (int)Math.Min(block.Length, 256 * 1024 * 1024 + 1L - buffer.Length))) > 0)
                    {
                        if (buffer.Length + count > 256 * 1024 * 1024) throw new InvalidDataException("BCF input limit exceeded.");
                        buffer.Write(block, 0, count);
                    }
                    buffer.Position = 0;
                    return Read(buffer);
                }
            }
            using (var archive = new ZipArchive(input, ZipArchiveMode.Read, true))
                return new Reader().Read(archive);
        }

        public static BcfReadResult Read(string path)
        {
            using (var input = File.OpenRead(path)) return Read(input);
        }

        private sealed class Reader
        {
            private readonly BcfReadResult result = new BcfReadResult();
            private long bytesRead;

            public BcfReadResult Read(ZipArchive archive)
            {
                if (archive.Entries.Count > 100000) throw new InvalidDataException("BCF entry limit exceeded.");
                var roots = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
                var folders = new Dictionary<string, Dictionary<string, ZipArchiveEntry>>(StringComparer.Ordinal);
                var order = new List<string>();
                foreach (var entry in archive.Entries)
                {
                    var name = entry.FullName.Replace('\\', '/');
                    var slash = name.IndexOf('/');
                    if (slash < 0)
                    {
                        if (!roots.ContainsKey(name)) roots.Add(name, entry);
                        continue;
                    }
                    var folder = name.Substring(0, slash);
                    if (!folders.TryGetValue(folder, out var files))
                    {
                        files = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
                        folders.Add(folder, files);
                        order.Add(folder);
                    }
                    var file = name.Substring(slash + 1);
                    if (file.Length > 0 && !files.ContainsKey(file)) files.Add(file, entry);
                }

                if (roots.TryGetValue("bcf.version", out var version))
                {
                    result.Version = Attribute(Xml(version, "bcf.version"), "VersionId");
                    if (result.Version != "2.0" && result.Version != "2.1" && result.Version != "3.0")
                        throw new NotSupportedException("Unsupported BCF version: " + result.Version);
                }
                else
                {
                    result.Version = "2.1";
                    Warn("bcf.version", "Missing version; using 2.1.");
                }
                if (roots.TryGetValue("project.bcfp", out var projectEntry))
                {
                    var project = Child(Xml(projectEntry, "project.bcfp"), "Project");
                    if (project != null)
                        result.Document.Project = new BcfProject { ProjectId = Attribute(project, "ProjectId"), Name = Text(project, "Name") };
                }
                var seen = new HashSet<Guid>();
                foreach (var folder in order)
                {
                    var files = folders[folder];
                    if (!files.TryGetValue("markup.bcf", out var markupEntry)) continue;
                    var markup = Xml(markupEntry, folder);
                    if (markup == null) continue;
                    var topicXml = Child(markup, "Topic");
                    if (topicXml == null || (!Guid.TryParse(Attribute(topicXml, "Guid"), out var id) && !Guid.TryParse(folder, out id)))
                    {
                        Warn(folder, "Missing Topic or invalid topic GUID.");
                        continue;
                    }
                    if (!seen.Add(id))
                    {
                        Warn(folder, "Duplicate topic GUID.");
                        continue;
                    }
                    result.Document.Topics.Add(Topic(markup, topicXml, id, folder, files));
                }
                return result;
            }

            private BcfTopic Topic(XElement markup, XElement node, Guid id, string folder, Dictionary<string, ZipArchiveEntry> files)
            {
                var topic = new BcfTopic
                {
                    Guid = id, TopicType = Attribute(node, "TopicType"), TopicStatus = Attribute(node, "TopicStatus"),
                    Title = Text(node, "Title"), Priority = Text(node, "Priority"),
                    CreationDate = Date(Text(node, "CreationDate"), folder, "CreationDate") ?? default(DateTimeOffset),
                    CreationAuthor = Text(node, "CreationAuthor"), ModifiedAuthor = Text(node, "ModifiedAuthor"),
                    AssignedTo = Text(node, "AssignedTo"), Description = Text(node, "Description")
                };
                if (Child(node, "ModifiedDate") != null) topic.ModifiedDate = Date(Text(node, "ModifiedDate"), folder, "ModifiedDate");
                var is30 = result.Version == "3.0";
                topic.Labels.AddRange((is30 ? Children(Child(node, "Labels"), "Label") : Children(node, "Labels")).Select(e => e.Value));
                var listed = is30 ? Children(Child(node, "Viewpoints"), "ViewPoint").FirstOrDefault() : Child(markup, "Viewpoints");
                var viewFile = listed == null ? "viewpoint.bcfv" : Text(listed, "Viewpoint");
                if (!string.IsNullOrWhiteSpace(viewFile) && files.TryGetValue(viewFile.Replace('\\', '/'), out var viewEntry))
                {
                    var visual = Xml(viewEntry, folder);
                    if (visual != null)
                    {
                        if (!Guid.TryParse(Attribute(listed, "Guid"), out var viewId))
                            Guid.TryParse(Attribute(visual, "Guid"), out viewId);
                        topic.Viewpoint = Viewpoint(visual, viewId, folder);
                    }
                }
                else if (listed != null && !string.IsNullOrWhiteSpace(viewFile)) Warn(folder, "Missing viewpoint file: " + viewFile);

                var snapshot = listed == null ? "snapshot.png" : Text(listed, "Snapshot");
                if (!string.IsNullOrWhiteSpace(snapshot) && files.TryGetValue(snapshot.Replace('\\', '/'), out var snapshotEntry))
                {
                    var bytes = ReadEntry(snapshotEntry, SnapshotLimit, folder, b => b.ToArray());
                    if (bytes != null)
                    {
                        if (bytes.Take(PngSignature.Length).SequenceEqual(PngSignature)) topic.SnapshotPng = bytes;
                        else Warn(folder, "Invalid PNG snapshot.");
                    }
                }
                else if (Child(listed, "Snapshot") != null) Warn(folder, "Missing snapshot file: " + snapshot);

                var comments = is30 ? Children(Child(node, "Comments"), "Comment") : Children(markup, "Comment");
                foreach (var comment in comments)
                {
                    Guid.TryParse(Attribute(comment, "Guid"), out var commentId);
                    var references = Guid.TryParse(Attribute(Child(comment, "Viewpoint"), "Guid"), out var reference);
                    topic.Comments.Add(new BcfComment
                    {
                        Guid = commentId, Date = Date(Text(comment, "Date"), folder, "Comment Date") ?? default(DateTimeOffset),
                        Author = Text(comment, "Author"), Text = Text(comment, "Comment"),
                        ReferencesViewpoint = references && topic.Viewpoint != null && reference == topic.Viewpoint.Guid
                    });
                }
                return topic;
            }

            private BcfViewpoint Viewpoint(XElement node, Guid id, string folder)
            {
                if (node.Name.LocalName != "VisualizationInfo") { Warn(folder, "Invalid viewpoint root."); return null; }
                var view = new BcfViewpoint { Guid = id };
                var components = Child(node, "Components");
                var visibility = Attribute(Child(components, "Visibility"), "DefaultVisibility");
                if (visibility != null)
                {
                    try { view.DefaultVisibility = XmlConvert.ToBoolean(visibility); }
                    catch (FormatException) { Warn(folder, "Invalid DefaultVisibility."); }
                }
                var selected = Children(Child(components, "Selection"), "Component");
                if (result.Version == "2.0") selected = selected.Concat(Children(components, "Component").Where(c => Attribute(c, "Selected") == "true"));
                foreach (var component in selected)
                    view.SelectedComponents.Add(new BcfComponent
                    {
                        IfcGuid = Attribute(component, "IfcGuid"), OriginatingSystem = Text(component, "OriginatingSystem"),
                        AuthoringToolId = Text(component, "AuthoringToolId")
                    });
                var camera = Child(node, "PerspectiveCamera");
                if (camera != null)
                {
                    try
                    {
                        view.PerspectiveCamera = new BcfPerspectiveCamera
                        {
                            ViewPoint = Vector(camera, "CameraViewPoint"), Direction = Vector(camera, "CameraDirection"),
                            UpVector = Vector(camera, "CameraUpVector"), FieldOfView = Number(camera, "FieldOfView")
                        };
                    }
                    catch (FormatException) { Warn(folder, "Invalid PerspectiveCamera."); }
                    catch (OverflowException) { Warn(folder, "Invalid PerspectiveCamera."); }
                }
                camera = Child(node, "OrthogonalCamera");
                if (camera != null)
                {
                    try
                    {
                        view.OrthogonalCamera = new BcfOrthogonalCamera
                        {
                            ViewPoint = Vector(camera, "CameraViewPoint"), Direction = Vector(camera, "CameraDirection"),
                            UpVector = Vector(camera, "CameraUpVector"), ViewToWorldScale = Number(camera, "ViewToWorldScale")
                        };
                    }
                    catch (FormatException) { Warn(folder, "Invalid OrthogonalCamera."); }
                    catch (OverflowException) { Warn(folder, "Invalid OrthogonalCamera."); }
                }
                foreach (var plane in Children(Child(node, "ClippingPlanes"), "ClippingPlane"))
                {
                    try
                    {
                        view.ClippingPlanes.Add(new BcfClippingPlane { Location = Vector(plane, "Location"), Direction = Vector(plane, "Direction") });
                    }
                    catch (FormatException) { Warn(folder, "Invalid clipping plane."); }
                    catch (OverflowException) { Warn(folder, "Invalid clipping plane."); }
                }
                return view;
            }

            private T ReadEntry<T>(ZipArchiveEntry entry, int limit, string owner, Func<MemoryStream, T> read) where T : class
            {
                try
                {
                    using (var source = entry.Open())
                    using (var buffer = new MemoryStream())
                    {
                        var block = new byte[8192];
                        int count;
                        while ((count = source.Read(block, 0, (int)Math.Min(block.Length, limit + 1L - buffer.Length))) > 0)
                        {
                            bytesRead += count;
                            if (bytesRead > 1024L * 1024 * 1024) throw new InvalidDataException("BCF total read limit exceeded.");
                            if (buffer.Length + count > limit)
                            {
                                Warn(owner, "Entry exceeds size limit: " + entry.FullName);
                                return null;
                            }
                            buffer.Write(block, 0, count);
                        }
                        buffer.Position = 0;
                        return read(buffer);
                    }
                }
                catch (InvalidDataException) when (bytesRead <= 1024L * 1024 * 1024)
                { Warn(owner, "Unreadable entry: " + entry.FullName); return null; }
            }

            private XElement Xml(ZipArchiveEntry entry, string owner)
            {
                try
                {
                    return ReadEntry(entry, XmlLimit, owner, stream =>
                    {
                        using (var reader = XmlReader.Create(stream, new XmlReaderSettings
                        {
                            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = XmlLimit
                        })) return XDocument.Load(reader).Root;
                    });
                }
                catch (XmlException) { Warn(owner, "Invalid XML: " + entry.FullName); return null; }
            }

            private DateTimeOffset? Date(string text, string folder, string field)
            {
                // DateTimeOffset rejects NoCurrentDateDefault; compare DateTime parses to detect an implied calendar date.
                if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out var date)
                    && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dated) && date.Date == dated.Date
                    && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value)) return value;
                Warn(folder, "Invalid " + field + ".");
                return null;
            }

            private void Warn(string owner, string message) { result.Warnings.Add(owner + ": " + message); }
        }

        private static IEnumerable<XElement> Children(XElement node, string name)
        {
            return node == null ? Enumerable.Empty<XElement>() : node.Elements().Where(e => e.Name.LocalName == name);
        }

        private static XElement Child(XElement node, string name) { return Children(node, name).FirstOrDefault(); }
        private static string Text(XElement node, string name) { return Child(node, name)?.Value; }
        private static string Attribute(XElement node, string name)
        {
            return node?.Attributes().FirstOrDefault(a => !a.IsNamespaceDeclaration
                && a.Name.NamespaceName != "http://www.w3.org/2001/XMLSchema-instance" && a.Name.LocalName == name)?.Value;
        }

        private static double Number(XElement node, string name)
        {
            var text = Text(node, name);
            if (text == null) throw new FormatException("Missing number.");
            var value = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            if (double.IsNaN(value) || double.IsInfinity(value)) throw new FormatException("Non-finite number.");
            return value;
        }

        private static BcfVector Vector(XElement node, string name)
        {
            var vector = Child(node, name);
            return new BcfVector(Number(vector, "X"), Number(vector, "Y"), Number(vector, "Z"));
        }
    }
}
