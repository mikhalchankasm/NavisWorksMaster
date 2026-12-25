using System.Globalization;
using System.Text;
using NavisHelper.Agent.Contracts;
using Newtonsoft.Json;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class TimelinerQueryTests
{
    private static readonly string Digest = new('a', 64);

    [Fact]
    public void PageEditsCannotChangeTheOriginalSchedule()
    {
        var snapshot = Snapshot(1);
        var source = snapshot.Tasks[0];
        source.TotalCost = 123.45;
        source.ProgressPercent = 51;
        source.PlannedStart = source.PlannedEnd = source.ActualStart = source.ActualEnd = "2026-08-20T00:00:00";
        var request = new TimelinerListRequest { ExpectedSha256 = Digest, NameContains = "duplicate" };
        var copy = Assert.Single(TimelinerQuery.List(snapshot, request, Digest).Tasks);
        Assert.Equal(JsonConvert.SerializeObject(source), JsonConvert.SerializeObject(copy));
        copy.Name = "Changed";
        Assert.Equal("Duplicate", Assert.Single(TimelinerQuery.List(snapshot, request, Digest).Tasks).Name);
    }

    [Fact]
    public void DefaultsAndEmptyOptionalStringsDisableFilters()
    {
        var request = new TimelinerListRequest();
        Assert.Equal(0, request.Offset);
        Assert.Equal(100, request.Limit);
        request.NameContains = request.TaskType = request.Status = request.IndexPath = request.ExpectedSha256 = "";
        var result = TimelinerQuery.List(Snapshot(201), request, Digest);
        Assert.True(result.Available);
        Assert.Null(result.Reason);
        Assert.Equal(201, result.TotalTaskCount);
        Assert.Equal(201, result.MatchedTaskCount);
        Assert.Equal(100, result.ReturnedTaskCount);
        Assert.Equal(100, result.NextOffset);
        Assert.True(result.HasMore);
    }

    [Fact]
    public void PagingPreservesDuplicateNamesAndIdsWithoutGaps()
    {
        var snapshot = Snapshot(417);
        var paths = new List<string>();
        var request = new TimelinerListRequest { Limit = 200 };
        do
        {
            var page = TimelinerQuery.List(snapshot, request, Digest);
            Assert.Equal(Digest, page.ScheduleSha256);
            Assert.Equal(417, page.TotalTaskCount);
            Assert.Equal(417, page.MatchedTaskCount);
            Assert.Equal(request.Offset, page.Offset);
            Assert.Equal(page.Tasks.Count, page.ReturnedTaskCount);
            paths.AddRange(page.Tasks.Select(task => task.IndexPath));
            if (!page.HasMore)
            {
                Assert.Null(page.NextOffset);
                break;
            }
            Assert.Equal(request.Offset + page.ReturnedTaskCount, page.NextOffset);
            request.Offset = page.NextOffset.Value;
            request.ExpectedSha256 = Digest;
        } while (true);
        Assert.Equal(snapshot.Tasks.Select(task => task.IndexPath), paths);
        Assert.Equal(paths.Count, paths.Distinct().Count());
    }

    [Fact]
    public void CombinedFiltersUseOrdinalUnicodeSubstringAndExactTypeAndStatus()
    {
        var snapshot = Snapshot(6);
        snapshot.Tasks[0].Name = "Монтаж Étage 😀";
        snapshot.Tasks[1].Name = "монтаж étage 😀";
        snapshot.Tasks[2].Name = "Монтаж Étage 😀";
        snapshot.Tasks[2].Enabled = false;
        snapshot.Tasks[3].Name = null;
        snapshot.Tasks[4].Name = "Монтаж Étage 😀";
        snapshot.Tasks[4].TaskType = "build";
        snapshot.Tasks[5].Name = "Монтаж Étage 😀";
        snapshot.Tasks[5].Status = "ready";
        var request = new TimelinerListRequest
        {
            NameContains = "МОНТАЖ ÉTAGE 😀", TaskType = "Build", Status = "Ready", Enabled = true, Limit = 1
        };
        var page = TimelinerQuery.List(snapshot, request, Digest);
        Assert.Equal(2, page.MatchedTaskCount);
        Assert.Equal("0", Assert.Single(page.Tasks).IndexPath);
        request.Offset = page.NextOffset.Value;
        page = TimelinerQuery.List(snapshot, request, Digest);
        Assert.Equal("1", Assert.Single(page.Tasks).IndexPath);
        Assert.False(page.HasMore);
        request.Offset = 0;
        request.IndexPath = "1";
        Assert.Equal("1", Assert.Single(TimelinerQuery.List(snapshot, request, Digest).Tasks).IndexPath);
        request.IndexPath = "2";
        Assert.Empty(TimelinerQuery.List(snapshot, request, Digest).Tasks);
        request.Enabled = false;
        Assert.Equal("2", Assert.Single(TimelinerQuery.List(snapshot, request, Digest).Tasks).IndexPath);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("0/0/12")]
    [InlineData("2147483647/0")]
    public void CanonicalPathSelectsOnlyThatTask(string path)
    {
        var snapshot = Snapshot(2);
        snapshot.Tasks[0].IndexPath = path;
        snapshot.Tasks[1].IndexPath = path + "/0";
        var result = TimelinerQuery.List(snapshot, new TimelinerListRequest { IndexPath = path }, Digest);
        Assert.Equal(1, result.MatchedTaskCount);
        Assert.Equal(path, Assert.Single(result.Tasks).IndexPath);
    }

    [Theory]
    [InlineData("/0")]
    [InlineData("0/")]
    [InlineData("00")]
    [InlineData("0/01")]
    [InlineData("0//1")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData(" 0")]
    [InlineData("0 ")]
    [InlineData("0/a")]
    [InlineData("０")]
    [InlineData("2147483648")]
    public void MalformedPathsAreRejected(string path)
    {
        Assert.Throws<ArgumentException>(() => TimelinerQuery.List(Snapshot(1), new TimelinerListRequest { IndexPath = path }, Digest));
    }

    [Fact]
    public void StaleDigestThrowsAndMatchingDigestIsIndependentOfPageAndFilters()
    {
        var snapshot = Snapshot(3);
        var request = new TimelinerListRequest { ExpectedSha256 = new string('b', 64), NameContains = "missing" };
        Assert.Throws<InvalidOperationException>(() => TimelinerQuery.List(snapshot, request, Digest));
        request.ExpectedSha256 = Digest.ToUpperInvariant();
        request.Offset = 100;
        Assert.Equal(Digest, TimelinerQuery.List(snapshot, request, Digest).ScheduleSha256);
    }

    [Fact]
    public void EmptyAvailableAndUnavailableRemainDistinct()
    {
        var empty = TimelinerQuery.List(Snapshot(0), new TimelinerListRequest(), Digest);
        Assert.True(empty.Available);
        Assert.Equal(Digest, empty.ScheduleSha256);
        Assert.Equal(0, empty.TotalTaskCount);
        Assert.Equal(0, empty.MatchedTaskCount);
        Assert.Equal(0, empty.ReturnedTaskCount);
        Assert.Empty(empty.Tasks);
        Assert.False(empty.HasMore);
        Assert.Null(empty.NextOffset);
        var unavailable = new TimelinerSnapshot { Reason = "Unsupported native schedule" };
        var result = TimelinerQuery.List(unavailable, new TimelinerListRequest(), null);
        Assert.False(result.Available);
        Assert.Equal(unavailable.Reason, result.Reason);
        Assert.Null(result.ScheduleSha256);
        Assert.Empty(result.Tasks);
        Assert.False(result.HasMore);
        Assert.Null(result.NextOffset);
        result = TimelinerQuery.List(unavailable, new TimelinerListRequest { ExpectedSha256 = Digest }, null);
        Assert.False(result.Available);
        Assert.Null(result.ScheduleSha256);
    }

    [Theory]
    [InlineData(-1, 100)]
    [InlineData(0, 0)]
    [InlineData(0, -1)]
    [InlineData(0, 201)]
    public void InvalidPageBoundsThrow(int offset, int limit)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TimelinerQuery.List(Snapshot(0),
            new TimelinerListRequest { Offset = offset, Limit = limit }, Digest));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-digest")]
    [InlineData("gggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggg")]
    public void AvailableScheduleRequiresValidDigest(string? digest)
    {
        Assert.Throws<ArgumentException>(() => TimelinerQuery.List(Snapshot(0), new TimelinerListRequest(), digest));
    }

    [Fact]
    public void InvalidObjectsAndExpectedDigestThrow()
    {
        Assert.Throws<ArgumentNullException>(() => TimelinerQuery.List(null, new TimelinerListRequest(), Digest));
        Assert.Throws<ArgumentNullException>(() => TimelinerQuery.List(Snapshot(0), null, Digest));
        Assert.Throws<ArgumentException>(() => TimelinerQuery.List(Snapshot(0),
            new TimelinerListRequest { ExpectedSha256 = "bad" }, Digest));
        Assert.Throws<ArgumentException>(() => TimelinerQuery.List(
            new TimelinerSnapshot { Available = true, Tasks = null }, new TimelinerListRequest(), Digest));
        var snapshot = Snapshot(1);
        snapshot.Tasks[0] = null;
        Assert.Throws<ArgumentException>(() => TimelinerQuery.List(snapshot, new TimelinerListRequest(), Digest));
    }

    [Fact]
    public void OffsetPastEndReturnsAnHonestEmptyPage()
    {
        var result = TimelinerQuery.List(Snapshot(3), new TimelinerListRequest { Offset = int.MaxValue }, Digest);
        Assert.Equal(3, result.MatchedTaskCount);
        Assert.Empty(result.Tasks);
        Assert.False(result.HasMore);
        Assert.Null(result.NextOffset);
    }

    [Theory]
    [InlineData(200000, 0)]
    [InlineData(1030000, 4096)]
    [InlineData(1030000, 4097)]
    public void LongAsciiNamesFitAndDoNotBlockOtherPages(int nameLength, int idLength)
    {
        var snapshot = Snapshot(2);
        snapshot.Tasks[1].Name = new string('a', nameLength);
        snapshot.Tasks[1].DisplayId = new string('b', idLength);
        var first = TimelinerQuery.List(snapshot, new TimelinerListRequest { Limit = 1 }, Digest);
        Assert.Equal(1, first.NextOffset);
        var next = TimelinerQuery.List(snapshot, new TimelinerListRequest { Offset = 1 }, Digest);
        Assert.Equal(snapshot.Tasks[1].Name, Assert.Single(next.Tasks).Name);
        Assert.True(Encoding.UTF8.GetByteCount(JsonConvert.SerializeObject(next)) < 1024 * 1024);
    }

    [Fact]
    public void EscapedTextByteCapTruncatesPagesWithoutGaps()
    {
        var snapshot = Snapshot(40);
        foreach (var task in snapshot.Tasks)
        {
            task.Name = string.Concat(Enumerable.Repeat("\"\\\n\u0001Ж😀<>&'", 600));
            task.DisplayId = task.SynchronizationId = task.Name;
            task.ParentIndexPath = task.TaskType = task.Status = task.Name;
            task.PlannedStart = task.PlannedEnd = task.ActualStart = task.ActualEnd = task.Name;
            task.Depth = int.MaxValue;
            task.ProgressPercent = double.MaxValue;
            task.TotalCost = -double.MaxValue;
        }
        var request = new TimelinerListRequest { Limit = 200 };
        var paths = new List<string>();
        do
        {
            var page = TimelinerQuery.List(snapshot, request, Digest);
            Assert.InRange(page.ReturnedTaskCount, 1, 39);
            Assert.Equal(40, page.MatchedTaskCount);
            foreach (var escaping in new[] { StringEscapeHandling.Default, StringEscapeHandling.EscapeNonAscii, StringEscapeHandling.EscapeHtml })
            {
                var json = JsonConvert.SerializeObject(page, new JsonSerializerSettings { StringEscapeHandling = escaping });
                Assert.True(Encoding.UTF8.GetByteCount(json) < 1024 * 1024);
            }
            paths.AddRange(page.Tasks.Select(task => task.IndexPath));
            if (!page.HasMore) break;
            Assert.True(page.NextOffset > request.Offset);
            request.Offset = page.NextOffset.Value;
        } while (true);
        Assert.Equal(snapshot.Tasks.Select(task => task.IndexPath), paths);
    }

    [Fact]
    public void ByteTruncationDoesNotSkipAheadToASmallerRow()
    {
        var snapshot = Snapshot(3);
        snapshot.Tasks[0].Name = new string('Ж', 60000);
        snapshot.Tasks[1].Name = new string('Ж', 120000);
        var request = new TimelinerListRequest();
        var first = TimelinerQuery.List(snapshot, request, Digest);
        Assert.Equal("0", Assert.Single(first.Tasks).IndexPath);
        Assert.Equal(3, first.MatchedTaskCount);
        Assert.Equal(1, first.NextOffset);
        request.Offset = first.NextOffset.Value;
        var second = TimelinerQuery.List(snapshot, request, Digest);
        Assert.Equal(new[] { "1", "2" }, second.Tasks.Select(task => task.IndexPath));
        Assert.False(second.HasMore);
        Assert.Null(second.NextOffset);
    }

    [Fact]
    public void UnreturnableRowThrowsIncludingAfterAnEarlierRow()
    {
        var snapshot = Snapshot(2);
        snapshot.Tasks[1].Name = new string('\u0001', 200000);
        Assert.Throws<InvalidDataException>(() => TimelinerQuery.List(snapshot, new TimelinerListRequest(), Digest));
        Assert.Throws<InvalidDataException>(() => TimelinerQuery.List(snapshot, new TimelinerListRequest { Limit = 1 }, Digest));
        Assert.Throws<InvalidDataException>(() => TimelinerQuery.List(snapshot, new TimelinerListRequest { Offset = 1 }, Digest));
        snapshot.Tasks.Reverse();
        Assert.Throws<InvalidDataException>(() => TimelinerQuery.List(snapshot, new TimelinerListRequest { Offset = 1 }, Digest));
        Assert.Throws<InvalidDataException>(() => TimelinerQuery.List(new TimelinerSnapshot { Reason = snapshot.Tasks[0].Name },
            new TimelinerListRequest(), null));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void NonFiniteValuesCannotEscapeAsJson(double value)
    {
        var snapshot = Snapshot(1);
        snapshot.Tasks[0].TotalCost = value;
        Assert.Throws<InvalidDataException>(() => TimelinerQuery.List(snapshot, new TimelinerListRequest(), Digest));
    }

    [Fact]
    public void CancelledAndExpiredRequestsThrowEvenForEmptyOrUnavailableSnapshots()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using (HostRequestDeadline.Begin(1000, () => 0, cancellation.Token))
            Assert.Throws<OperationCanceledException>(() => TimelinerQuery.List(Snapshot(0), new TimelinerListRequest(), Digest));
        using (HostRequestDeadline.Begin(1, () => 1))
            Assert.Throws<OperationCanceledException>(() => TimelinerQuery.List(new TimelinerSnapshot(), new TimelinerListRequest(), null));
    }

    [Fact]
    public void DeadlineIsObservedWhileCountingAfterPageIsFull()
    {
        var clockReads = 0;
        using var deadline = HostRequestDeadline.Begin(20, () => ++clockReads);
        Assert.Throws<OperationCanceledException>(() => TimelinerQuery.List(Snapshot(100), new TimelinerListRequest { Limit = 1 }, Digest));
        Assert.Equal(20, clockReads);
    }

    [Fact]
    public void CancellationDuringCountingThrowsWithoutReturningAPartialPage()
    {
        using var cancellation = new CancellationTokenSource();
        var checks = 0;
        using var deadline = HostRequestDeadline.Begin(1000, () =>
        {
            if (++checks == 10) cancellation.Cancel();
            return 0;
        }, cancellation.Token);
        Assert.Throws<OperationCanceledException>(() => TimelinerQuery.List(Snapshot(100), new TimelinerListRequest(), Digest));
        Assert.Equal(10, checks);
    }

    private static TimelinerSnapshot Snapshot(int count)
    {
        return new TimelinerSnapshot
        {
            Available = true,
            Tasks = Enumerable.Range(0, count).Select(index => new TimelinerTaskInfo
            {
                IndexPath = index.ToString(CultureInfo.InvariantCulture), Name = "Duplicate", DisplayId = "same",
                SynchronizationId = "same", TaskType = "Build", Status = "Ready", Enabled = true
            }).ToList()
        };
    }
}
