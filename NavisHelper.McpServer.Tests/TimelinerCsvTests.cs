using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class TimelinerCsvTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("nh-timeliner-");
    private string Target => Path.Combine(_folder.FullName, "График.csv");
    private TimelinerExportRequest Request(bool apply = false, string? digest = null, bool overwrite = false) =>
        new() { OutputPath = Target, Apply = apply, ExpectedSha256 = digest, Overwrite = overwrite };

    [Fact]
    public void IndependentParserRoundTripsEveryNestedTaskFieldWithInvariantNumbers()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var baseline = TimelinerCsv.Fingerprint(Snapshot());
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var snapshot = Snapshot();
            Assert.True(snapshot.Available);
            Assert.Equal(new[] { "0", "0/0", "0/0/0", "0/1", "1" }, snapshot.Tasks.Select(t => t.IndexPath));
            var preview = TimelinerCsv.Export(snapshot, Request());
            Assert.Empty(_folder.GetFiles());
            Assert.False(preview.Applied);
            Assert.False(preview.Verified);
            Assert.Equal(baseline, preview.Sha256);
            Assert.Equal(TimelinerCsv.Fingerprint(snapshot), preview.Sha256);
            var applied = TimelinerCsv.Export(snapshot, Request(true, preview.Sha256));
            var bytes = File.ReadAllBytes(Target);
            Assert.Equal(new byte[] { 0xef, 0xbb, 0xbf }, bytes[..3]);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), applied.Sha256);
            Assert.Equal(preview.Sha256, applied.Sha256);
            Assert.Equal(bytes.LongLength, applied.FileSizeBytes);
            Assert.Equal(preview.FileSizeBytes, applied.FileSizeBytes);
            Assert.Equal(5, applied.TaskCount);
            Assert.True(applied.Available && applied.Applied && applied.Verified);
            Assert.Equal(Target, applied.OutputPath);
            var text = new UTF8Encoding(false, true).GetString(bytes, 3, bytes.Length - 3);
            Assert.EndsWith("\r\n", text);
            var records = Parse(text);
            var headers = records[0];
            var properties = typeof(TimelinerTaskInfo).GetProperties(BindingFlags.Public | BindingFlags.Instance);
            Assert.Equal(properties.Select(p => p.Name).OrderBy(n => n), headers.Select(n => n!).OrderBy(n => n));
            Assert.Equal(snapshot.Tasks.Count + 1, records.Count);
            for (var r = 0; r < snapshot.Tasks.Count; r++)
            {
                Assert.Equal(headers.Count, records[r + 1].Count);
                for (var c = 0; c < headers.Count; c++)
                {
                    var property = properties.Single(p => p.Name == headers[c]);
                    var expected = property.GetValue(snapshot.Tasks[r]);
                    var actual = records[r + 1][c];
                    if (property.PropertyType == typeof(string))
                        Assert.Equal(expected, actual?.StartsWith('\'') == true ? actual[1..] : actual);
                    else if (expected == null) Assert.Null(actual);
                    else if (expected is bool boolean) Assert.Equal(boolean, bool.Parse(actual!));
                    else if (expected is int integer) Assert.Equal(integer, int.Parse(actual!, CultureInfo.InvariantCulture));
                    else Assert.Equal((double)expected, double.Parse(actual!, CultureInfo.InvariantCulture));
                }
            }
            Assert.Single(_folder.GetFiles());
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    [Theory]
    [InlineData("=1+1", true)]
    [InlineData("+cmd", true)]
    [InlineData("-formula", true)]
    [InlineData("@SUM(1)", true)]
    [InlineData("  =1", true)]
    [InlineData("\u00a0+1", true)]
    [InlineData("\ttext", true)]
    [InlineData("\rtext", true)]
    [InlineData("\ntext", true)]
    [InlineData("'literal", true)]
    [InlineData("''literal", true)]
    [InlineData("plain", false)]
    [InlineData("", false)]
    [InlineData("inside\r\nline", false)]
    public void SpreadsheetEscapingIsSafeAndReversible(string value, bool escaped)
    {
        var snapshot = Snapshot();
        snapshot.Tasks[0].Name = value;
        var result = TimelinerCsv.Export(snapshot, Request());
        TimelinerCsv.Export(snapshot, Request(true, result.Sha256));
        var records = Parse(File.ReadAllText(Target));
        var cell = records[1][records[0].IndexOf("Name")];
        Assert.Equal((escaped ? "'" : "") + value, cell);
    }

    [Fact]
    public void EmptySnapshotProducesOnlyHeadersAndPreviewPreservesExistingFile()
    {
        File.WriteAllText(Target, "previous");
        var snapshot = new TimelinerSnapshot { Available = true };
        var preview = TimelinerCsv.Export(snapshot, Request(overwrite: true));
        Assert.Equal("previous", File.ReadAllText(Target));
        Assert.False(preview.Applied || preview.Verified);
        var result = TimelinerCsv.Export(snapshot, Request(true, preview.Sha256, true));
        Assert.Equal(0, result.TaskCount);
        Assert.Equal("\"IndexPath\",\"ParentIndexPath\",\"Depth\",\"Name\",\"DisplayId\",\"SynchronizationId\"," +
            "\"TaskType\",\"Status\",\"Enabled\",\"PlannedStart\",\"PlannedEnd\",\"ActualStart\",\"ActualEnd\"," +
            "\"ProgressPercent\",\"TotalCost\"\r\n", File.ReadAllText(Target));
        Assert.Single(Parse(File.ReadAllText(Target)));
        Assert.Single(_folder.GetFiles());
    }

    [Fact]
    public void UnavailableSnapshotNeverWritesEvenWithInvalidApplyRequest()
    {
        var snapshot = new TimelinerSnapshot { Reason = "not supported", Tasks = null! };
        var result = TimelinerCsv.Export(snapshot, new TimelinerExportRequest { Apply = true });
        Assert.False(result.Available || result.Applied || result.Verified);
        Assert.Equal("not supported", result.Reason);
        Assert.Null(result.Sha256);
        Assert.Empty(_folder.GetFiles());
        Assert.Throws<NotSupportedException>(() => TimelinerCsv.Fingerprint(snapshot));
    }

    [Fact]
    public void OverwriteMustBeExplicitAndSuccessfulReplacementLeavesNoStagingFiles()
    {
        var snapshot = Snapshot();
        File.WriteAllText(Target, "previous");
        var digest = TimelinerCsv.Fingerprint(snapshot);
        Assert.Throws<IOException>(() => TimelinerCsv.Export(snapshot, Request(true, digest)));
        Assert.Equal("previous", File.ReadAllText(Target));
        Assert.Single(_folder.GetFiles());
        Assert.True(TimelinerCsv.Export(snapshot, Request(true, digest, true)).Verified);
        Assert.NotEqual("previous", File.ReadAllText(Target));
        Assert.Single(_folder.GetFiles());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("invalid")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void ApplyRequiresExactLowercaseDigest(string? digest)
    {
        Assert.Throws<ArgumentException>(() => TimelinerCsv.Export(Snapshot(), Request(true, digest)));
        Assert.Empty(_folder.GetFiles());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MismatchingOrStaleDigestPreservesDestination(bool stale)
    {
        var snapshot = Snapshot();
        var digest = stale ? TimelinerCsv.Fingerprint(snapshot) : new string('0', 64);
        snapshot.Tasks[0].Name = "changed after preview";
        File.WriteAllText(Target, "previous");
        Assert.Throws<InvalidDataException>(() => TimelinerCsv.Export(snapshot, Request(true, digest, true)));
        Assert.Equal("previous", File.ReadAllText(Target));
        Assert.Single(_folder.GetFiles());
    }

    [Theory]
    [InlineData("relative.csv", true)]
    [InlineData("wrong.txt", false)]
    [InlineData("NUL.csv", false)]
    [InlineData("COM1.csv", false)]
    [InlineData("bad?.csv", false)]
    [InlineData("file.csv:stream", false)]
    [InlineData("file.csv ", false)]
    [InlineData("../outside.csv", false)]
    [InlineData("missing/report.csv", false)]
    public void InvalidPathsNeverCreateFiles(string path, bool relative)
    {
        var request = Request(true, TimelinerCsv.Fingerprint(Snapshot()));
        request.OutputPath = relative ? path : Path.Combine(_folder.FullName, path);
        Assert.Throws<ArgumentException>(() => TimelinerCsv.Export(Snapshot(), request));
        Assert.Empty(_folder.GetFiles());
    }

    [Theory]
    [InlineData(@"C:relative.csv")]
    [InlineData(@"\root-relative.csv")]
    [InlineData(@"\\?\C:\report.csv")]
    [InlineData(@"\\.\C:\report.csv")]
    public void WindowsPartialOrDevicePathsAreRejected(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        var request = Request();
        request.OutputPath = path;
        Assert.Throws<ArgumentException>(() => TimelinerCsv.Export(Snapshot(), request));
        Assert.Empty(_folder.GetFiles());
    }

    [Fact]
    public void UncPathNormalizationIsLexicalAndPreservesTheShareRoot()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string path = @"\\server\share\reports\schedule.csv";
        Assert.Equal(path, TimelinerCsv.NormalizePath(path));
        Assert.Throws<ArgumentException>(() => TimelinerCsv.NormalizePath(@"\\server\share\..\schedule.csv"));
        Assert.Throws<ArgumentException>(() => TimelinerCsv.NormalizePath(@"\\server\share.\report.csv"));
        Assert.Throws<ArgumentException>(() => TimelinerCsv.NormalizePath(@"\\server \share\report.csv"));
        Assert.Throws<ArgumentException>(() => TimelinerCsv.NormalizePath(@"\\server\share.csv"));
    }

    [Fact]
    public void DirectoryCannotBeUsedAsCsvDestination()
    {
        Directory.CreateDirectory(Target);
        Assert.Throws<ArgumentException>(() => TimelinerCsv.Export(Snapshot(), Request()));
        Assert.Empty(_folder.GetFiles());
        Assert.Empty(Directory.GetFileSystemEntries(Target));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
    [InlineData(5)] [InlineData(6)] [InlineData(7)] [InlineData(8)] [InlineData(9)]
    [InlineData(10)] [InlineData(11)] [InlineData(12)] [InlineData(13)]
    public void InvalidOrIncompleteSnapshotCannotReplaceDestination(int defect)
    {
        var snapshot = Snapshot();
        var request = Request(true, TimelinerCsv.Fingerprint(snapshot), true);
        switch (defect)
        {
            case 0: snapshot.Tasks[0].Name = "\ud800"; break;
            case 1: snapshot.Tasks[0].Name = "\udc00"; break;
            case 2: snapshot.Tasks[0].Name = "nul\0"; break;
            case 3: snapshot.Tasks[0].Status = "bad\u0001"; break;
            case 4: snapshot.Tasks[0].TotalCost = double.NaN; break;
            case 5: snapshot.Tasks[0].ProgressPercent = double.PositiveInfinity; break;
            case 6: snapshot.Tasks[0].IndexPath = "1"; break;
            case 7: snapshot.Tasks[1].ParentIndexPath = "1"; break;
            case 8: snapshot.Tasks[1].Depth = 3; break;
            case 9: snapshot.Tasks.RemoveAt(1); break;
            case 10: snapshot.Tasks[0] = null!; break;
            case 11: snapshot.Tasks = null!; break;
            case 12: snapshot.Tasks[0].Name = new string('x', 4 * 1024 * 1024); break;
            case 13:
                snapshot.Tasks = Enumerable.Range(0, 100001)
                    .Select(i => new TimelinerTaskInfo { IndexPath = i.ToString(CultureInfo.InvariantCulture) }).ToList();
                break;
        }
        Assert.Throws<InvalidDataException>(() => TimelinerCsv.Fingerprint(snapshot));
        File.WriteAllText(Target, "previous");
        Assert.Throws<InvalidDataException>(() => TimelinerCsv.Export(snapshot, request));
        Assert.Equal("previous", File.ReadAllText(Target));
        Assert.Single(_folder.GetFiles());
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public void CancellationOrDeadlineBeforeExportNeverWrites(bool apply, bool cancelled)
    {
        var snapshot = Snapshot();
        var request = Request(apply, TimelinerCsv.Fingerprint(snapshot));
        using var cancellation = new CancellationTokenSource();
        if (cancelled) cancellation.Cancel();
        using var deadline = HostRequestDeadline.Begin(cancelled ? 100 : 0, () => 0, cancellation.Token);
        Assert.Throws<OperationCanceledException>(() => TimelinerCsv.Export(snapshot, request));
        Assert.Throws<OperationCanceledException>(() => TimelinerCsv.Fingerprint(snapshot));
        Assert.Empty(_folder.GetFiles());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationOrDeadlineDuringReadbackPreservesDestination(bool cancelled)
    {
        var snapshot = Snapshot();
        var request = Request(true, TimelinerCsv.Fingerprint(snapshot), true);
        File.WriteAllText(Target, "previous");
        using var cancellation = new CancellationTokenSource();
        // Windows directory listings can report zero length until the staging handle closes.
        // This fixture fits in one write. The next poll after writing starts the readback.
        var stagedChecks = 0;
        using var deadline = HostRequestDeadline.Begin(100, () =>
        {
            if (!_folder.GetFiles().Any(f => f.FullName != Target) || ++stagedChecks < 2) return 0;
            if (cancelled) cancellation.Cancel();
            return cancelled ? 0 : 100;
        }, cancellation.Token);
        Assert.Throws<OperationCanceledException>(() => TimelinerCsv.Export(snapshot, request));
        Assert.Equal("previous", File.ReadAllText(Target));
        Assert.Single(_folder.GetFiles());
    }

    [Fact]
    public void DeadlineCallbackCannotTurnPreviewIntoOverwrite()
    {
        var snapshot = Snapshot();
        var request = Request(false, TimelinerCsv.Fingerprint(snapshot), false);
        File.WriteAllText(Target, "previous");
        using var deadline = HostRequestDeadline.Begin(100, () =>
        {
            request.Apply = request.Overwrite = true;
            return 0;
        });
        Assert.False(TimelinerCsv.Export(snapshot, request).Applied);
        Assert.True(request.Apply);
        Assert.Equal("previous", File.ReadAllText(Target));
    }

    [Fact]
    public void SourceMutationAfterStagingIsRejectedBeforePublication()
    {
        var snapshot = Snapshot();
        var request = Request(true, TimelinerCsv.Fingerprint(snapshot), true);
        File.WriteAllText(Target, "previous");
        var mutated = false;
        using var deadline = HostRequestDeadline.Begin(100, () =>
        {
            if (_folder.GetFiles().Any(f => f.FullName != Target))
            {
                snapshot.Tasks[0].Name = "changed during export";
                mutated = true;
            }
            return 0;
        });
        Assert.Throws<InvalidDataException>(() => TimelinerCsv.Export(snapshot, request));
        Assert.True(mutated);
        Assert.Equal("previous", File.ReadAllText(Target));
        Assert.Single(_folder.GetFiles());
    }

    private static TimelinerSnapshot Snapshot() => TimelinerReader.Read(new Document
    {
        Timeliner = new Timeline
        {
            Tasks = new[]
            {
                new Node { DisplayName = "Корень, \"quoted\"\r\n😀", Children = new[]
                {
                    new Node { DisplayName = "", ActualEndDate = null, TotalCost = null,
                        Children = new[] { new Node { DisplayName = null, ProgressPercent = null } } },
                    new Node { DisplayName = "\rCR\nLF", IsEnabled = false, TotalCost = -0.125 }
                } },
                new Node { DisplayName = "'=literal", TotalCost = 1.2345678901234567e100, ProgressPercent = 1e-120 }
            }
        }
    });

    // Independent RFC 4180 state machine, retaining whether empty fields were quoted.
    // It deliberately does not call production serialization, escaping or parsing helpers.
    private static List<List<string?>> Parse(string text)
    {
        var rows = new List<List<string?>>();
        var row = new List<string?>();
        var i = 0;
        while (i < text.Length)
        {
            var quoted = text[i] == '"';
            var value = new StringBuilder();
            if (quoted)
            {
                i++;
                while (true)
                {
                    Assert.True(i < text.Length, "Unterminated quoted field");
                    var ch = text[i++];
                    if (ch != '"') { value.Append(ch); continue; }
                    if (i < text.Length && text[i] == '"') { value.Append('"'); i++; continue; }
                    break;
                }
            }
            else
                while (i < text.Length && text[i] != ',' && text[i] != '\r' && text[i] != '\n') value.Append(text[i++]);
            row.Add(!quoted && value.Length == 0 ? null : value.ToString());
            Assert.True(i < text.Length, "Missing final CRLF");
            if (text[i] == ',') { i++; continue; }
            Assert.Equal('\r', text[i++]);
            Assert.True(i < text.Length);
            Assert.Equal('\n', text[i++]);
            rows.Add(row);
            row = new List<string?>();
        }
        Assert.Empty(row);
        return rows;
    }

    public sealed class Document { public Timeline Timeliner { get; set; } = new(); }
    public sealed class Timeline { public Node[] Tasks { get; set; } = Array.Empty<Node>(); }
    public sealed class Node
    {
        public string? DisplayName { get; set; } = "task";
        public string? DisplayId { get; set; } = "  +identifier";
        public Guid? SynchronizationId { get; set; } = Guid.Parse("3e7c5b6d-1c48-4fb9-abce-2baf29f03d98");
        public string SimulationTaskTypeName { get; set; } = "Build, \"type\"";
        public string TaskStatus { get; set; } = "'status";
        public bool IsEnabled { get; set; } = true;
        public DateTime? PlannedStartDate { get; set; } = new DateTime(2026, 12, 25, 1, 2, 3, DateTimeKind.Utc);
        public DateTimeOffset? PlannedEndDate { get; set; } = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(3));
        public DateTime? ActualStartDate { get; set; }
        public DateTime? ActualEndDate { get; set; } = new DateTime(2027, 1, 2);
        public double? ProgressPercent { get; set; } = 12.345678901234567;
        public double? TotalCost { get; set; } = 1234.5;
        public Node[] Children { get; set; } = Array.Empty<Node>();
    }

    public void Dispose() => _folder.Delete(true);
}
