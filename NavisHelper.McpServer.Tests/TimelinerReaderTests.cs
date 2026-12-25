using System.Collections;
using System.Globalization;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class TimelinerReaderTests
{
    [Fact]
    public void NestedTreePreservesPreOrderAndRepeatedNamesIdsAndReferences()
    {
        var shared = new FakeTask { DisplayName = "duplicate", DisplayId = "same", SynchronizationId = "same" };
        var root = new FakeTask { Children = new[] { new FakeTask { Children = new[] { shared } }, shared } };
        var snapshot = Read(root, shared, root);
        Assert.True(snapshot.Available);
        Assert.Null(snapshot.Reason);
        Assert.Equal(new[] { "0", "0/0", "0/0/0", "0/1", "1", "2", "2/0", "2/0/0", "2/1" },
            snapshot.Tasks.Select(t => t.IndexPath));
        Assert.Equal(new string?[] { null, "0", "0/0", "0", null, null, "2", "2/0", "2" },
            snapshot.Tasks.Select(t => t.ParentIndexPath));
        Assert.Equal(new[] { 0, 1, 2, 1, 0, 0, 1, 2, 1 }, snapshot.Tasks.Select(t => t.Depth));
        Assert.All(snapshot.Tasks.Where(t => t.Name == "duplicate"), t =>
        {
            Assert.Equal("same", t.DisplayId);
            Assert.Equal("same", t.SynchronizationId);
        });
    }

    [Fact]
    public void AllValuesAndRoundTripDatesPreserveCultureKindOffsetAndPrecision()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var id = Guid.Parse("57ef4dd7-743e-457e-8c5b-7c80d47ef2b8");
            var snapshot = Read(new FakeTask
            {
                DisplayName = "Construction", DisplayId = "001", SynchronizationId = id,
                SimulationTaskTypeName = "Construct", TaskStatus = FakeStatus.Completed, IsEnabled = false,
                PlannedStartDate = new DateTime(2026, 12, 25, 1, 2, 3, DateTimeKind.Utc).AddTicks(1234567),
                PlannedEndDate = new DateTime(2026, 12, 26, 4, 5, 6, DateTimeKind.Unspecified),
                ActualStartDate = new DateTimeOffset(2026, 12, 25, 7, 8, 9, TimeSpan.FromHours(3)),
                ActualEndDate = new DateTime(2026, 12, 26, 10, 11, 12, DateTimeKind.Local),
                ProgressPercent = 12.5, TotalCost = 1234.75
            });
            Assert.True(snapshot.Available);
            var row = Assert.Single(snapshot.Tasks);
            Assert.Equal("Construction", row.Name);
            Assert.Equal("001", row.DisplayId);
            Assert.Equal(id.ToString(), row.SynchronizationId);
            Assert.Equal("Construct", row.TaskType);
            Assert.Equal("Completed", row.Status);
            Assert.False(row.Enabled);
            Assert.Equal("2026-12-25T01:02:03.1234567Z", row.PlannedStart);
            Assert.Equal("2026-12-26T04:05:06.0000000", row.PlannedEnd);
            Assert.Equal("2026-12-25T07:08:09.0000000+03:00", row.ActualStart);
            Assert.Equal(new DateTime(2026, 12, 26, 10, 11, 12, DateTimeKind.Local)
                .ToString("o", CultureInfo.InvariantCulture), row.ActualEnd);
            Assert.Equal(12.5, row.ProgressPercent);
            Assert.Equal(1234.75, row.TotalCost);
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
    }

    [Fact]
    public void NullScalarFieldsRemainNullAndEmptyScheduleIsAvailable()
    {
        var row = Assert.Single(Read(new FakeTask()).Tasks);
        Assert.Null(row.Name);
        Assert.Null(row.DisplayId);
        Assert.Null(row.SynchronizationId);
        Assert.Null(row.TaskType);
        Assert.Null(row.Status);
        Assert.Null(row.PlannedStart);
        Assert.Null(row.PlannedEnd);
        Assert.Null(row.ActualStart);
        Assert.Null(row.ActualEnd);
        Assert.Null(row.ProgressPercent);
        Assert.Null(row.TotalCost);
        Assert.True(row.Enabled);
        var empty = Read();
        Assert.True(empty.Available);
        Assert.Null(empty.Reason);
        Assert.Empty(empty.Tasks);
    }

    [Fact]
    public void PublicContractsHaveIndependentMutableListsAndProperties()
    {
        var first = new TimelinerSnapshot { Available = true, Reason = "test" };
        var second = new TimelinerSnapshot();
        first.Tasks.Add(new TimelinerTaskInfo { IndexPath = "0", ParentIndexPath = null, Depth = 0 });
        Assert.Empty(second.Tasks);
        Assert.All(new[] { typeof(TimelinerTaskInfo), typeof(TimelinerSnapshot) }, type =>
        {
            Assert.True(type.IsPublic && type.IsSealed);
            Assert.All(type.GetProperties(), p =>
            {
                Assert.True(p.GetMethod!.IsPublic);
                Assert.True(p.SetMethod!.IsPublic);
            });
        });
    }

    [Fact]
    public void StringStatusAndZeroNumbersAreValuesRatherThanNulls()
    {
        var row = Assert.Single(Read(new FakeTask { TaskStatus = "Ready", ProgressPercent = 0, TotalCost = 0m }).Tasks);
        Assert.Equal("Ready", row.Status);
        Assert.Equal(0.0, row.ProgressPercent);
        Assert.Equal(0.0, row.TotalCost);
    }

    [Fact]
    public void MissingPartsAndNonPublicOrStaticGettersAreUnavailable()
    {
        object?[] documents =
        {
            null, new object(), new FakeDocument(), new FakeDocument { Timeliner = new object() },
            new FakeDocument { Timeliner = new FakeTimeliner { Tasks = null } },
            new SetterDocument(), new StaticDocument(), new FieldDocument()
        };
        foreach (var document in documents) AssertUnavailable(TimelinerReader.Read(document));
        AssertUnavailable(Read(new FakeTask(), new object()));
        AssertUnavailable(Read(new FakeTask(), new FakeTask { Children = null }));
        AssertUnavailable(ReadCollection("not a task collection"));
        AssertUnavailable(ReadCollection(42));
        Assert.True(Read().Available);
    }

    [Theory]
    [InlineData("DisplayName", 42)]
    [InlineData("DisplayId", 42)]
    [InlineData("SynchronizationId", 42)]
    [InlineData("SimulationTaskTypeName", 42)]
    [InlineData("TaskStatus", 42)]
    [InlineData("IsEnabled", null)]
    [InlineData("IsEnabled", "true")]
    [InlineData("PlannedStartDate", "2026-12-25")]
    [InlineData("PlannedEndDate", false)]
    [InlineData("ActualStartDate", 1)]
    [InlineData("ActualEndDate", "bad")]
    [InlineData("ProgressPercent", "12.5")]
    [InlineData("TotalCost", true)]
    [InlineData("Children", "not a task collection")]
    [InlineData("Children", 42)]
    public void UnsupportedMemberTypesDiscardEarlierRows(string property, object? value)
    {
        var task = new FakeTask();
        typeof(FakeTask).GetProperty(property)!.SetValue(task, value);
        AssertUnavailable(Read(new FakeTask(), task));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void MissingDependenciesAndUnsupportedGettersDiscardEarlierRows(int kind)
    {
        Exception[] failures =
        {
            new FileNotFoundException("SDK"), new FileLoadException("SDK"), new TypeLoadException("SDK"),
            new DllNotFoundException("SDK"), new MissingMemberException("SDK"), new NotSupportedException("SDK"),
            new TypeInitializationException("SDK", new FileNotFoundException("SDK"))
        };
        var broken = new FakeTask { BeforeNameRead = () => throw failures[kind] };
        AssertUnavailable(Read(new FakeTask(), broken));
    }

    [Fact]
    public void MixedLoaderFailuresPropagateWhileMissingLibrariesReturnSafeDiagnostics()
    {
        var missing = new FileNotFoundException("local library path");
        var unavailable = Read(new FakeTask { BeforeNameRead = () => throw missing });
        AssertUnavailable(unavailable);
        Assert.DoesNotContain("local library path", unavailable.Reason);
        var dependency = new System.Reflection.ReflectionTypeLoadException(Array.Empty<Type>(), new Exception[] { missing });
        AssertUnavailable(Read(new FakeTask { BeforeNameRead = () => throw dependency }));
        var mixed = new System.Reflection.ReflectionTypeLoadException(Array.Empty<Type>(), new Exception[] { missing, new InvalidOperationException() });
        Assert.Same(mixed, Assert.Throws<System.Reflection.ReflectionTypeLoadException>(() =>
            Read(new FakeTask(), new FakeTask { BeforeNameRead = () => throw mixed })));
    }

    [Fact]
    public void UnexpectedGetterAndEnumerationFailuresPropagateAndDisposeWithoutPoisoningNextRead()
    {
        var failure = new InvalidOperationException("SDK read failed");
        var task = new FakeTask { BeforeNameRead = () => throw failure };
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => Read(new FakeTask(), task)));
        var disposed = false;
        IEnumerable Broken()
        {
            try { yield return new FakeTask(); throw failure; }
            finally { disposed = true; }
        }
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => ReadCollection(Broken())));
        Assert.True(disposed);
        var unexpectedInitialization = new TypeInitializationException("SDK", failure);
        Assert.Same(unexpectedInitialization, Assert.Throws<TypeInitializationException>(() => Read(
            new FakeTask { BeforeNameRead = () => throw unexpectedInitialization })));
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => ReadCollection(
            new DisposalCallbackEnumerable(() => throw new NotSupportedException(), failure))));
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => ReadCollection(
            new DisposalCallbackEnumerable(() => throw failure, new NotSupportedException()))));
        Assert.Single(Read(new FakeTask()).Tasks);
    }

    [Fact]
    public void NullTasksCyclesAndNonFiniteNumbersFailWithoutReturningEmptySchedules()
    {
        Assert.Throws<InvalidDataException>(() => Read(new FakeTask(), null!));
        var cyclic = new FakeTask();
        cyclic.Children = new[] { cyclic };
        Assert.Throws<InvalidDataException>(() => Read(cyclic));
        foreach (var value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Assert.Throws<InvalidDataException>(() => Read(new FakeTask { ProgressPercent = value }));
            Assert.Throws<InvalidDataException>(() => Read(new FakeTask { TotalCost = value }));
        }
        Assert.True(Read().Available);
    }

    [Fact]
    public void DepthLimitAcceptsBoundaryAndRejectsOneMoreLevel()
    {
        var root = new FakeTask();
        var leaf = root;
        for (var i = 0; i < TimelinerReader.MaximumDepth; i++)
        {
            var child = new FakeTask();
            leaf.Children = new[] { child };
            leaf = child;
        }
        Assert.Equal(TimelinerReader.MaximumDepth + 1, Read(root).Tasks.Count);
        leaf.Children = new[] { new FakeTask() };
        Assert.Throws<InvalidDataException>(() => Read(root));
    }

    [Fact]
    public void TaskLimitAcceptsBoundaryAndRejectsAnUnboundedSource()
    {
        var shared = new FakeTask();
        Assert.Equal(TimelinerReader.MaximumTaskCount,
            ReadCollection(Enumerable.Repeat(shared, TimelinerReader.MaximumTaskCount)).Tasks.Count);
        var visited = 0;
        IEnumerable Infinite()
        {
            while (true) { visited++; yield return shared; }
        }
        Assert.Throws<InvalidDataException>(() => ReadCollection(Infinite()));
        Assert.Equal(TimelinerReader.MaximumTaskCount + 1, visited);
    }

    [Fact]
    public void TotalTextLimitCountsAllFieldsAcrossRowsWithoutTruncation()
    {
        var half = new string('x', TimelinerReader.MaximumTextCharacters / 2 - 1);
        var exact = Read(new FakeTask { DisplayName = half }, new FakeTask { DisplayId = half });
        Assert.Equal(half, exact.Tasks[0].Name);
        Assert.Equal(half, exact.Tasks[1].DisplayId);
        Assert.Throws<InvalidDataException>(() => Read(new FakeTask { DisplayName = half },
            new FakeTask { DisplayId = half, SynchronizationId = "x" }));
        Assert.Throws<InvalidDataException>(() => Read(new FakeTask
            { DisplayName = new string('x', TimelinerReader.MaximumTextCharacters) }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreexistingCancellationAndExpiredDeadlineFailEvenForMissingDocument(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        if (cancel) cancellation.Cancel();
        using var deadline = HostRequestDeadline.Begin(cancel ? 100 : 0, () => 0, cancellation.Token);
        Assert.Throws<OperationCanceledException>(() => TimelinerReader.Read(null));
    }

    [Fact]
    public void CancellationAndExpiryInsideGettersCannotPublishRows()
    {
        using var cancellation = new CancellationTokenSource();
        using (HostRequestDeadline.Begin(100, () => 0, cancellation.Token))
        {
            Assert.Throws<OperationCanceledException>(() => Read(new FakeTask(),
                new FakeTask { BeforeNameRead = cancellation.Cancel }));
        }
        using (var unavailableCancellation = new CancellationTokenSource())
        using (HostRequestDeadline.Begin(100, () => 0, unavailableCancellation.Token))
        {
            Assert.Throws<OperationCanceledException>(() => Read(new FakeTask { BeforeNameRead = () =>
                { unavailableCancellation.Cancel(); throw new NotSupportedException(); } }));
        }
        long elapsed = 0;
        using (HostRequestDeadline.Begin(10, () => elapsed))
            Assert.Throws<OperationCanceledException>(() => Read(new FakeTask { BeforeNameRead = () => elapsed = 10 }));
        Assert.True(Read().Available);
    }

    [Theory]
    [InlineData(0)] // Cancellation before yielding a task.
    [InlineData(1)] // Cancellation when MoveNext returns false.
    [InlineData(2)] // Cancellation during enumerator disposal.
    [InlineData(3)] // Cancellation while an empty enumerator finishes.
    public void EnumerationCancellationAlwaysThrowsAndDisposes(int phase)
    {
        using var cancellation = new CancellationTokenSource();
        using var deadline = HostRequestDeadline.Begin(100, () => 0, cancellation.Token);
        var disposed = false;
        IEnumerable Source()
        {
            try
            {
                if (phase == 0) cancellation.Cancel();
                if (phase != 3) yield return new FakeTask();
                if (phase == 1 || phase == 3) cancellation.Cancel();
            }
            finally
            {
                disposed = true;
            }
        }
        var source = phase == 2
            ? new DisposalCallbackEnumerable(() => { disposed = true; cancellation.Cancel(); })
            : Source();
        Assert.Throws<OperationCanceledException>(() => ReadCollection(source));
        Assert.True(disposed);
    }

    private static TimelinerSnapshot Read(params object[] tasks) => ReadCollection(tasks);
    private static TimelinerSnapshot ReadCollection(object? tasks) => TimelinerReader.Read(
        new FakeDocument { Timeliner = new FakeTimeliner { Tasks = tasks } });

    private static void AssertUnavailable(TimelinerSnapshot snapshot)
    {
        Assert.False(snapshot.Available);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.Reason));
        Assert.Empty(snapshot.Tasks);
    }

    private sealed class FakeDocument { public object? Timeliner { get; set; } }
    private sealed class FakeTimeliner { public object? Tasks { get; set; } }
    private sealed class SetterDocument { public object? Timeliner { private get; set; } }
    private sealed class StaticDocument { public static object? Timeliner { get; set; } }
    private sealed class FieldDocument { public readonly object Timeliner = new object(); }
    private enum FakeStatus { Completed }

    private sealed class DisposalCallbackEnumerable(Action onDispose, Exception? readFailure = null) : IEnumerable
    {
        public IEnumerator GetEnumerator() => new Cursor(onDispose, readFailure);
        private sealed class Cursor(Action onDispose, Exception? readFailure) : IEnumerator, IDisposable
        {
            public bool MoveNext() => readFailure == null ? false : throw readFailure;
            public object Current => throw new InvalidOperationException();
            public void Reset() => throw new NotSupportedException();
            public void Dispose() => onDispose();
        }
    }

    private sealed class FakeTask
    {
        private object? _name;
        public Action? BeforeNameRead { get; set; }
        public object? DisplayName { get { BeforeNameRead?.Invoke(); return _name; } set { _name = value; } }
        public object? DisplayId { get; set; }
        public object? SynchronizationId { get; set; }
        public object? SimulationTaskTypeName { get; set; }
        public object? TaskStatus { get; set; }
        public object? IsEnabled { get; set; } = true;
        public object? PlannedStartDate { get; set; }
        public object? PlannedEndDate { get; set; }
        public object? ActualStartDate { get; set; }
        public object? ActualEndDate { get; set; }
        public object? ProgressPercent { get; set; }
        public object? TotalCost { get; set; }
        public object? Children { get; set; } = Array.Empty<object>();
        // Deliberately equal instances must still be distinguished when detecting cycles.
        public override bool Equals(object? obj) => obj is FakeTask;
        public override int GetHashCode() => 0;
    }
}
