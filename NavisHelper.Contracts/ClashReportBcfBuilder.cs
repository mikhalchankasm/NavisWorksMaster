using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace NavisHelper.Agent.Contracts
{
    public sealed class ClashReportBcfOptions
    {
        public double MetresPerModelUnit { get; set; }
        public string Author { get; set; }
        public DateTimeOffset GeneratedAt { get; set; }
        public Func<ClashReportItem, byte[]> LoadSnapshotPng { get; set; }
        public bool DeferSnapshots { get; set; }
    }

    public sealed class ClashReportBcfResult
    {
        public BcfDocument Document { get; set; } = new BcfDocument();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public static class ClashReportBcfBuilder
    {
        public static ClashReportBcfResult Build(IEnumerable<ClashReportItem> items, ClashReportBcfOptions options)
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            if (options == null) throw new ArgumentNullException(nameof(options));
            double factor = options.MetresPerModelUnit;
            if (double.IsNaN(factor) || double.IsInfinity(factor) || factor <= 0)
                throw new ArgumentOutOfRangeException(nameof(options.MetresPerModelUnit));

            var result = new ClashReportBcfResult();
            var seen = new HashSet<Guid>();
            foreach (var row in items)
            {
                if (row == null) continue;
                Guid guid;
                if (!Guid.TryParse(row.ResultGuid, out guid) || guid == Guid.Empty)
                {
                    var name = new StringBuilder("navishelper-clash|");
                    foreach (var part in new[] { row.TestName, row.ResultName, row.GroupPath, row.Item1Path, row.Item2Path })
                    {
                        var value = part ?? string.Empty;
                        name.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append('|').Append(value).Append('|');
                    }
                    guid = NameGuid(name.ToString());
                    if (seen.Contains(guid))
                    {
                        foreach (var value in new[] { row.TestIndex.ToString(CultureInfo.InvariantCulture),
                            row.ResultIndex.ToString(CultureInfo.InvariantCulture) })
                        {
                            name.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append('|').Append(value).Append('|');
                        }
                        guid = NameGuid(name.ToString());
                    }
                }
                if (!seen.Add(guid))
                {
                    result.Warnings.Add("Duplicate clash GUID: " + guid.ToString("D"));
                    continue;
                }

                var topic = new BcfTopic
                {
                    Guid = guid,
                    Title = row.TestName + ": " + row.ResultName,
                    TopicType = "Clash",
                    TopicStatus = row.Status,
                    AssignedTo = row.AssignedTo,
                    CreationAuthor = options.Author,
                    CreationDate = row.CreatedUtc.HasValue ? AsUtc(row.CreatedUtc.Value) : options.GeneratedAt,
                    Description = Describe(row, factor),
                };
                if (!string.IsNullOrEmpty(row.TestName)) topic.Labels.Add(row.TestName);
                result.Document.Topics.Add(topic);
                if (row.Camera == null) continue;

                try
                {
                    topic.Viewpoint = BcfViewpointConversion.ToBcf(row.Camera, row.ClashBox, factor);
                    topic.Viewpoint.Guid = NameGuid("navishelper-clash-viewpoint|" + guid.ToString("D"));
                }
                catch (ArgumentException ex)
                {
                    result.Warnings.Add(row.ResultName + ": " + ex.Message);
                    continue;
                }

                var snapshotLoader = options.LoadSnapshotPng;
                if (snapshotLoader == null) continue;
                Func<byte[]> loadSnapshot = () =>
                {
                    try
                    {
                        var png = snapshotLoader(row);
                        return png != null && png.Length > 0 ? png : null;
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException))
                    {
                        result.Warnings.Add(row.ResultName + ": " + ex.Message);
                        return null;
                    }
                };
                if (options.DeferSnapshots) topic.SnapshotPngLoader = loadSnapshot;
                else topic.SnapshotPng = loadSnapshot();
            }
            return result;
        }

        private static DateTimeOffset AsUtc(DateTime value)
        {
            return new DateTimeOffset(value.Kind == DateTimeKind.Local
                ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc));
        }

        private static string Describe(ClashReportItem row, double factor)
        {
            var lines = new List<string>();
            if (!string.IsNullOrEmpty(row.Description)) lines.Add(row.Description);
            AddItem(lines, "A", row.Item1Name, row.Item1Path);
            AddItem(lines, "B", row.Item2Name, row.Item2Path);
            if (row.Distance.HasValue)
                lines.Add("Distance: " + (row.Distance.Value * factor * 1000).ToString("0.##", CultureInfo.InvariantCulture) + " mm");
            return string.Join("\n", lines);
        }

        private static void AddItem(List<string> lines, string label, string name, string path)
        {
            if (!string.IsNullOrEmpty(name) || !string.IsNullOrEmpty(path))
                lines.Add(label + ": " + name + " (" + path + ")");
        }

        private static Guid NameGuid(string name)
        {
            using (var md5 = MD5.Create())
            {
                var bytes = md5.ComputeHash(Encoding.UTF8.GetBytes(name));
                bytes[7] = (byte)((bytes[7] & 0x0F) | 0x30);
                bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
                return new Guid(bytes);
            }
        }
    }
}
