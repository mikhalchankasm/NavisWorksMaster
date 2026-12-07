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

        private static List<(uint Crc, ulong Compressed, ulong Length)> CheckDirectory(Stream input)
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
                    if ((count == ushort.MaxValue || size == uint.MaxValue || offset == uint.MaxValue)
                        && start + end >= 20 && reader.ReadUInt32() == 0x07064b50)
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
                    if (count > BcfArchiveLimits.MaxEntries || size > 64 * 1024 * 1024) throw new InvalidDataException("BCF directory limit exceeded.");
                    if (offset > (ulong)input.Length || size > (ulong)input.Length - offset)
                        throw new InvalidDataException("Invalid ZIP directory bounds.");
                    // Crc32 is not exposed by ZipArchiveEntry on netstandard2.0; use its central directory field.
                    var checksums = new List<(uint Crc, ulong Compressed, ulong Length)>();
                    input.Position = (long)offset;
                    var directoryEnd = (long)(offset + size);
                    while (input.Position < directoryEnd)
                    {
                        if (input.Position > directoryEnd - 4) throw new InvalidDataException("Invalid ZIP directory entry.");
                        var signature = reader.ReadUInt32();
                        if (signature == 0x05054b50)
                        {
                            if (input.Position > directoryEnd - 2 || input.Position + 2 + reader.ReadUInt16() != directoryEnd)
                                throw new InvalidDataException("Invalid ZIP directory signature bounds.");
                            input.Position = directoryEnd;
                            break;
                        }
                        if (checksums.Count == BcfArchiveLimits.MaxEntries) throw new InvalidDataException("BCF directory limit exceeded.");
                        if (input.Position > directoryEnd - 42 || signature != 0x02014b50)
                            throw new InvalidDataException("Invalid ZIP directory entry.");
                        input.Position += 12;
                        var crc = reader.ReadUInt32();
                        ulong compressed = reader.ReadUInt32(), length = reader.ReadUInt32();
                        var nameSize = reader.ReadUInt16();
                        var extraSize = reader.ReadUInt16();
                        var commentSize = reader.ReadUInt16();
                        input.Position += 8;
                        var localOffset = reader.ReadUInt32();
                        var headerEnd = input.Position + nameSize + extraSize + commentSize;
                        if (headerEnd > directoryEnd) throw new InvalidDataException("Invalid ZIP directory entry bounds.");
                        if (compressed == uint.MaxValue || length == uint.MaxValue || localOffset == uint.MaxValue)
                        {
                            input.Position += nameSize;
                            var extraEnd = input.Position + extraSize;
                            var found = false;
                            while (input.Position <= extraEnd - 4)
                            {
                                var id = reader.ReadUInt16();
                                var fieldSize = reader.ReadUInt16();
                                var fieldEnd = input.Position + fieldSize;
                                if (fieldEnd > extraEnd) throw new InvalidDataException("Invalid ZIP64 extra field bounds.");
                                if (id == 1)
                                {
                                    var required = (length == uint.MaxValue ? 8 : 0) + (compressed == uint.MaxValue ? 8 : 0)
                                        + (localOffset == uint.MaxValue ? 8 : 0);
                                    if (fieldSize < required) throw new InvalidDataException("Truncated ZIP64 extra field.");
                                    if (length == uint.MaxValue) length = reader.ReadUInt64();
                                    if (compressed == uint.MaxValue) compressed = reader.ReadUInt64();
                                    if (localOffset == uint.MaxValue) reader.ReadUInt64();
                                    found = true;
                                    break;
                                }
                                input.Position = fieldEnd;
                            }
                            if (!found) throw new InvalidDataException("Missing ZIP64 extra field.");
                        }
                        checksums.Add((crc, compressed, length));
                        input.Position = headerEnd;
                    }
                    if (directoryEnd <= input.Length - 4 && reader.ReadUInt32() == 0x02014b50)
                        throw new InvalidDataException("ZIP directory continues past its declared size.");
                    input.Position = directoryEnd;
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
            private long bytesAllocated;

            public BcfReadResult Read(ZipArchive archive, List<(uint Crc, ulong Compressed, ulong Length)> expectedChecksums)
            {
                if (archive.Entries.Count > BcfArchiveLimits.MaxEntries) throw new InvalidDataException("BCF entry limit exceeded.");
                if (archive.Entries.Count != expectedChecksums.Count) throw new InvalidDataException("ZIP entry count mismatch.");
                for (var i = 0; i < archive.Entries.Count; i++)
                {
                    var entry = archive.Entries[i];
                    var header = expectedChecksums[i];
                    if ((ulong)entry.CompressedLength != header.Compressed || (ulong)entry.Length != header.Length)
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
                    result.Version = Attribute(versionXml, "VersionId");
                    if (string.IsNullOrWhiteSpace(result.Version)) throw new InvalidDataException("Unreadable bcf.version.");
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
                    var bytes = ReadEntry(snapshotEntry, SnapshotLimit, folder, out _);
                    if (bytes != null)
                    {
                        if (bytes.Take(PngSignature.Length).SequenceEqual(PngSignature)
                            || IsJpegSnapshot(bytes))
                            topic.SnapshotPng = bytes;
                        else Warn(folder, "Invalid snapshot.");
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
                            UpVector = Vector(camera, "CameraUpVector"), FieldOfView = Number(camera, "FieldOfView"),
                            AspectRatio = AspectRatio(camera, folder)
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
                            UpVector = Vector(camera, "CameraUpVector"), ViewToWorldScale = Number(camera, "ViewToWorldScale"),
                            AspectRatio = AspectRatio(camera, folder)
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

            private double? AspectRatio(XElement camera, string folder)
            {
                var text = Text(camera, "AspectRatio");
                if (text == null) return null;
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                    && value > 0 && !double.IsNaN(value) && !double.IsInfinity(value))
                    return value;
                Warn(folder, "Invalid AspectRatio.");
                return null;
            }

            private byte[] ReadEntry(ZipArchiveEntry entry, int limit, string owner, out int length, bool exactSize = true)
            {
                length = 0;
                try
                {
                    if (entry.Length > limit) { Warn(owner, "Entry exceeds size limit: " + entry.FullName); return null; }
                    using (var source = entry.Open())
                    {
                        var buffer = new byte[64 * 1024];
                        var crc = uint.MaxValue;
                        while (true)
                        {
                            int count;
                            if (length == buffer.Length)
                            {
                                var next = source.ReadByte();
                                if (next < 0) break;
                                bytesRead++;
                                if (bytesRead > 1024L * 1024 * 1024) throw new InvalidDataException("BCF total read limit exceeded.");
                                if (length >= entry.Length) throw new InvalidDataException("Invalid entry length.");
                                var expandedSize = (int)Math.Min(entry.Length, limit);
                                bytesAllocated += expandedSize;
                                if (bytesAllocated > 1024L * 1024 * 1024)
                                    throw new InvalidDataException("BCF allocation limit exceeded.");
                                var expanded = new byte[expandedSize];
                                Buffer.BlockCopy(buffer, 0, expanded, 0, length);
                                buffer = expanded;
                                buffer[length] = (byte)next;
                                count = 1;
                            }
                            else
                            {
                                count = source.Read(buffer, length, buffer.Length - length);
                                bytesRead += count;
                            }
                            if (count == 0) break;
                            if (bytesRead > 1024L * 1024 * 1024) throw new InvalidDataException("BCF total read limit exceeded.");
                            if (length + count > limit)
                            {
                                Warn(owner, "Entry exceeds size limit: " + entry.FullName);
                                return null;
                            }
                            if (length + count > entry.Length) throw new InvalidDataException("Invalid entry length.");
                            for (var i = 0; i < count; i++) crc = CrcTable[(crc ^ buffer[length + i]) & 255] ^ (crc >> 8);
                            length += count;
                        }
                        if (length != entry.Length || ~crc != checksums[entry]) throw new InvalidDataException("Invalid entry checksum or length.");
                        if (!exactSize || length == buffer.Length) return buffer;
                        var bytes = new byte[length];
                        Buffer.BlockCopy(buffer, 0, bytes, 0, length);
                        return bytes;
                    }
                }
                catch (InvalidDataException) when (bytesRead <= 1024L * 1024 * 1024
                    && bytesAllocated <= 1024L * 1024 * 1024)
                { Warn(owner, "Unreadable entry: " + entry.FullName); return null; }
            }

            private XElement Xml(ZipArchiveEntry entry, string owner)
            {
                try
                {
                    var bytes = ReadEntry(entry, XmlLimit, owner, out var length, false);
                    if (bytes == null) return null;
                    using (var stream = new MemoryStream(bytes, 0, length, false))
                    {
                        var settings = new XmlReaderSettings
                        {
                            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = XmlLimit
                        };
                        using (var reader = new DepthLimitedReader(XmlReader.Create(stream, settings))) return XDocument.Load(reader).Root;
                    }
                }
                catch (XmlException) { Warn(owner, "Invalid XML: " + entry.FullName); return null; }
            }

            private DateTimeOffset? Date(string text, string folder, string field)
            {
                var midnight = text != null && text.Length >= 19 && text.Substring(11, 8) == "24:00:00";
                if (midnight)
                {
                    var end = 20;
                    if (text.Length > 19 && text[19] == '.')
                        while (end < text.Length && text[end] >= '0' && text[end] <= '9')
                            if (text[end++] != '0') { Warn(folder, "Invalid " + field + "."); return null; }
                    if (!DateTime.TryParseExact(text.Substring(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var date) || date == DateTime.MaxValue.Date)
                    { Warn(folder, "Invalid " + field + "."); return null; }
                    text = date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        + text.Substring(10, 1) + "00" + text.Substring(13);
                }
                if (text != null && text.Length > 27 && text[19] == '.')
                {
                    var end = 20;
                    while (end < text.Length && text[end] >= '0' && text[end] <= '9') end++;
                    if (end > 27) text = text.Remove(27, end - 27);
                }
                if (DateTimeOffset.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var value))
                    return value;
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

        private sealed class DepthLimitedReader : XmlReader
        {
            private readonly XmlReader inner;
            public DepthLimitedReader(XmlReader inner) { this.inner = inner; }
            public override bool Read()
            {
                var read = inner.Read();
                if (inner.NodeType == XmlNodeType.Element && inner.Depth >= 32) throw new XmlException("XML depth limit exceeded.");
                return read;
            }
            public override int AttributeCount => inner.AttributeCount;
            public override string BaseURI => inner.BaseURI;
            public override int Depth => inner.Depth;
            public override bool EOF => inner.EOF;
            public override bool IsEmptyElement => inner.IsEmptyElement;
            public override string LocalName => inner.LocalName;
            public override string NamespaceURI => inner.NamespaceURI;
            public override XmlNameTable NameTable => inner.NameTable;
            public override XmlNodeType NodeType => inner.NodeType;
            public override string Prefix => inner.Prefix;
            public override ReadState ReadState => inner.ReadState;
            public override string Value => inner.Value;
            public override string GetAttribute(string name) => inner.GetAttribute(name);
            public override string GetAttribute(string name, string ns) => inner.GetAttribute(name, ns);
            public override string GetAttribute(int i) => inner.GetAttribute(i);
            public override string LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
            public override bool MoveToAttribute(string name) => inner.MoveToAttribute(name);
            public override bool MoveToAttribute(string name, string ns) => inner.MoveToAttribute(name, ns);
            public override bool MoveToElement() => inner.MoveToElement();
            public override bool MoveToFirstAttribute() => inner.MoveToFirstAttribute();
            public override bool MoveToNextAttribute() => inner.MoveToNextAttribute();
            public override bool ReadAttributeValue() => inner.ReadAttributeValue();
            public override void ResolveEntity() => inner.ResolveEntity();
            public override void Close() => inner.Close();
        }

        private static bool IsJpegSnapshot(byte[] bytes)
        {
            if (bytes.Length < 5 || bytes[0] != 0xFF || bytes[1] != 0xD8 || bytes[2] != 0xFF
                || bytes[bytes.Length - 2] != 0xFF || bytes[bytes.Length - 1] != 0xD9)
                return false;
            var hasFrame = false;
            var i = 2;
            while (i < bytes.Length - 2)
            {
                if (bytes[i++] != 0xFF) return false;
                while (i < bytes.Length - 2 && bytes[i] == 0xFF) i++;
                if (i >= bytes.Length - 2) return false;
                var marker = bytes[i++];
                if (marker == 0xDA) return hasFrame;
                if (marker == 0x00 || marker == 0xD8 || marker == 0xD9) return false;
                if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
                if (i > bytes.Length - 4) return false;
                var length = (bytes[i] << 8) | bytes[i + 1];
                if (length < 2 || length > bytes.Length - 2 - i) return false;
                if (marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC)
                {
                    if (length < 8) return false;
                    hasFrame = true;
                }
                i += length;
            }
            return false;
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
