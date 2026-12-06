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
        private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
        {
            var crc = (uint)n;
            for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xEDB88320u);
            return crc;
        }).ToArray();
        private static readonly string[] DateFormats = Enumerable.Range(0, 8).SelectMany(digits =>
            new[] { "", "'Z'", "zzz" }.Select(zone => "yyyy-MM-dd'T'HH:mm:ss" +
                (digits == 0 ? "" : "." + new string('f', digits)) + zone)).ToArray();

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
            var checksums = CheckDirectory(input);
            using (var archive = new ZipArchive(input, ZipArchiveMode.Read, true))
                return new Reader().Read(archive, checksums);
        }

        public static BcfReadResult Read(string path)
        {
            using (var input = File.OpenRead(path)) return Read(input);
        }

        private static List<(uint Crc, uint Compressed, uint Length)> CheckDirectory(Stream input)
        {
            var position = input.Position;
            try
            {
                using (var reader = new BinaryReader(input, System.Text.Encoding.UTF8, true))
                {
                    var start = Math.Max(0, input.Length - 65557);
                    input.Position = start;
                    var tail = reader.ReadBytes((int)(input.Length - start));
                    var end = tail.Length - 4;
                    while (end >= 0 && BitConverter.ToUInt32(tail, end) != 0x06054b50) end--;
                    if (end < 0) throw new InvalidDataException("Missing ZIP directory.");
                    if (end + 22 > tail.Length || end + 22 + BitConverter.ToUInt16(tail, end + 20) != tail.Length)
                        throw new InvalidDataException("Invalid ZIP comment length.");
                    ulong count = BitConverter.ToUInt16(tail, end + 10);
                    ulong size = BitConverter.ToUInt32(tail, end + 12);
                    ulong offset = BitConverter.ToUInt32(tail, end + 16);
                    input.Position = Math.Max(0, start + end - 20);
                    if (start + end >= 20 && reader.ReadUInt32() == 0x07064b50)
                    {
                        reader.ReadUInt32();
                        var zip64 = reader.ReadUInt64();
                        if (zip64 > (ulong)Math.Max(0, input.Length - 56)) throw new InvalidDataException("Invalid ZIP64 offset.");
                        input.Position = (long)zip64;
                        if (reader.ReadUInt32() != 0x06064b50) throw new InvalidDataException("Missing ZIP64 directory.");
                        input.Position += 28;
                        count = reader.ReadUInt64();
                        size = reader.ReadUInt64();
                        offset = reader.ReadUInt64();
                    }
                    if (count > 100000 || size > 64 * 1024 * 1024) throw new InvalidDataException("BCF directory limit exceeded.");
                    if (offset > (ulong)input.Length || size > (ulong)input.Length - offset)
                        throw new InvalidDataException("Invalid ZIP directory bounds.");
                    // Crc32 is not exposed by ZipArchiveEntry on netstandard2.0; use its central directory field.
                    var checksums = new List<(uint Crc, uint Compressed, uint Length)>();
                    input.Position = (long)offset;
                    var directoryEnd = (long)(offset + size);
                    while (input.Position < directoryEnd)
                    {
                        if (checksums.Count == 100000) throw new InvalidDataException("BCF directory limit exceeded.");
                        if (input.Position > directoryEnd - 46 || reader.ReadUInt32() != 0x02014b50)
                            throw new InvalidDataException("Invalid ZIP directory entry.");
                        input.Position += 12;
                        checksums.Add((reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32()));
                        var lengths = reader.ReadUInt16() + reader.ReadUInt16() + reader.ReadUInt16();
                        input.Position += 12 + lengths;
                        if (input.Position > directoryEnd) throw new InvalidDataException("Invalid ZIP directory entry bounds.");
                    }
                    if ((ulong)checksums.Count != count) throw new InvalidDataException("ZIP entry count mismatch.");
                    return checksums;
                }
            }
            catch (EndOfStreamException ex) { throw new InvalidDataException("Truncated ZIP directory.", ex); }
            finally { input.Position = position; }
        }

        private sealed class Reader
        {
            private readonly BcfReadResult result = new BcfReadResult();
            private readonly Dictionary<string, int> warningCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly Dictionary<ZipArchiveEntry, uint> checksums = new Dictionary<ZipArchiveEntry, uint>();
            private long bytesRead;

            public BcfReadResult Read(ZipArchive archive, List<(uint Crc, uint Compressed, uint Length)> expectedChecksums)
            {
                if (archive.Entries.Count > 100000) throw new InvalidDataException("BCF entry limit exceeded.");
                if (archive.Entries.Count != expectedChecksums.Count) throw new InvalidDataException("ZIP entry count mismatch.");
                for (var i = 0; i < archive.Entries.Count; i++)
                {
                    var entry = archive.Entries[i];
                    var header = expectedChecksums[i];
                    if (entry.CompressedLength != header.Compressed || entry.Length != header.Length)
                        throw new InvalidDataException("ZIP entry size mismatch.");
                    checksums.Add(entry, header.Crc);
                }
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
                    var versionXml = Xml(version, "bcf.version");
                    result.Version = versionXml == null ? "2.1" : Attribute(versionXml, "VersionId");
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
                    if (markup.Name.LocalName != "Markup") { Warn(folder, "Invalid markup root."); continue; }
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
                    var bytes = ReadEntry(snapshotEntry, SnapshotLimit, folder, b => b.Length == b.Capacity ? b.GetBuffer() : b.ToArray());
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
                selected = selected.Concat(Children(components, "Component").Where(c => IsSelected(c)));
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
                    if (entry.Length > limit) { Warn(owner, "Entry exceeds size limit: " + entry.FullName); return null; }
                    using (var source = entry.Open())
                    using (var buffer = new MemoryStream(64 * 1024))
                    {
                        var block = new byte[8192];
                        var crc = uint.MaxValue;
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
                            if (buffer.Length + count > entry.Length) throw new InvalidDataException("Invalid entry length.");
                            for (var i = 0; i < count; i++) crc = CrcTable[(crc ^ block[i]) & 255] ^ (crc >> 8);
                            // Grow from observed bytes in bounded batches, preserving the snapshot allocation budget.
                            if (buffer.Length + count > buffer.Capacity)
                                buffer.Capacity = Math.Min(limit, Math.Max(2 * 1024 * 1024, buffer.Capacity * 2));
                            buffer.Write(block, 0, count);
                        }
                        if (buffer.Length != entry.Length || ~crc != checksums[entry]) throw new InvalidDataException("Invalid entry checksum or length.");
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
                        var settings = new XmlReaderSettings
                        {
                            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = XmlLimit
                        };
                        using (var reader = XmlReader.Create(stream, settings))
                            while (reader.Read())
                                if (reader.NodeType == XmlNodeType.Element && reader.Depth >= 32) throw new XmlException("XML depth limit exceeded.");
                        stream.Position = 0;
                        using (var reader = XmlReader.Create(stream, settings)) return XDocument.Load(reader).Root;
                    });
                }
                catch (XmlException) { Warn(owner, "Invalid XML: " + entry.FullName); return null; }
            }

            private DateTimeOffset? Date(string text, string folder, string field)
            {
                if (text != null && text.Length > 27 && text[19] == '.')
                {
                    var end = 20;
                    while (end < text.Length && text[end] >= '0' && text[end] <= '9') end++;
                    if (end > 27) text = text.Remove(27, end - 27);
                }
                if (DateTimeOffset.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var value)) return value;
                Warn(folder, "Invalid " + field + ".");
                return null;
            }

            private void Warn(string owner, string message)
            {
                if (result.Warnings.Count > 1000) return;
                if (result.Warnings.Count == 1000) { result.Warnings.Add("further warnings suppressed"); return; }
                warningCounts.TryGetValue(owner, out var count);
                if (count > 20) return;
                warningCounts[owner] = count + 1;
                result.Warnings.Add(owner + ": " + (count == 20 ? "further warnings suppressed." : message));
            }
        }

        private static bool IsSelected(XElement component)
        {
            var selected = Attribute(component, "Selected")?.Trim();
            if (string.IsNullOrEmpty(selected)) return false;
            try { return XmlConvert.ToBoolean(selected); }
            catch (FormatException) { return false; }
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
