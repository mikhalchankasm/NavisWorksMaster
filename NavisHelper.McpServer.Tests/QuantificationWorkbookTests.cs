using System.Collections;
using System.Data;
using System.Data.Common;
using NavisHelper.Agent.Contracts;
using Newtonsoft.Json;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class QuantificationWorkbookTests
{
    [Fact]
    public void MissingModuleAndUninitializedWorkbookDifferFromAvailableEmptyWorkbook()
    {
        foreach (var document in new object?[]
        {
            null, new object(), new Document { Takeoff = null }, new FieldDocument(), new StaticDocument(), new SetterDocument(),
            new { Takeoff = new object() }, new { Takeoff = new { HasDatabaseInitialized = "true" } },
            new { Takeoff = new { HasDatabaseInitialized = true, Items = new object() } },
            new { Takeoff = new { HasDatabaseInitialized = true, Items = new Items(), Database = new { Value = new object() } } }
        })
            Unavailable(QuantificationWorkbook.List(document, new()));
        var doc = new Document();
        doc.Takeoff!.HasDatabaseInitialized = false;
        var uninitialized = QuantificationWorkbook.List(doc, new());
        Unavailable(uninitialized);
        Assert.Contains("not initialized", uninitialized.Reason);
        Assert.Equal(0, doc.Connection.Commands);
        doc.Takeoff.HasDatabaseInitialized = true;
        var empty = QuantificationWorkbook.List(doc, new());
        Assert.True(empty.Available);
        Assert.Null(empty.Reason);
        Assert.Empty(empty.Items);
        Assert.Equal(0, empty.TotalItemCount);
        Assert.Equal(0, empty.MatchedItemCount);
        Assert.Equal(0, empty.ReturnedItemCount);
        Assert.False(empty.HasMore);
        Assert.Null(empty.NextAfterRowId);
        AssertOwnership(doc.Connection, 1);
    }

    [Fact]
    public void OneOrderedSelectUsesOnlySdkIdentifiersAndKeepsDuplicatesGapsAndLongIds()
    {
        var doc = Rows(Row(2, "same"), Row(9, "same", 2), Row(long.MaxValue, "same", 9));
        var first = QuantificationWorkbook.List(doc, new() { Limit = 2 });
        Assert.True(first.Available);
        Assert.Equal(new long[] { 2, 9 }, first.Items.Select(x => x.RowId));
        Assert.Equal(3, first.TotalItemCount);
        Assert.Equal(3, first.MatchedItemCount);
        Assert.Equal(2, first.ReturnedItemCount);
        Assert.True(first.HasMore);
        Assert.Equal(9, first.NextAfterRowId);
        Assert.Null(first.Items[0].ParentId);
        Assert.Equal(2, first.Items[1].ParentId);
        Assert.All(first.Items, item => Assert.Null(item.Variables));
        Assert.Empty(doc.Takeoff!.Items.VariableIds);
        AssertOwnership(doc.Connection, 1);
        Assert.Equal("SELECT [key_id], [parent_key], [wbs_code], [item_title] FROM [native_items] ORDER BY [key_id]", doc.Connection.Sql);
        var last = QuantificationWorkbook.List(doc, new() { AfterRowId = first.NextAfterRowId!.Value, Limit = 2 });
        Assert.Equal(long.MaxValue, Assert.Single(last.Items).RowId);
        Assert.False(last.HasMore);
        Assert.Null(last.NextAfterRowId);
        Assert.Equal(3, last.TotalItemCount);
        var beyond = QuantificationWorkbook.List(doc, new() { AfterRowId = long.MaxValue });
        Assert.Empty(beyond.Items);
        Assert.Equal(3, beyond.MatchedItemCount);
        Assert.False(beyond.HasMore);
    }

    [Fact]
    public void FiltersAreLiteralAndCountsAreIndependentOfCursor()
    {
        var doc = Rows(Row(1, "PIPE [A]", wbs: "W1"), Row(7, "pipe [a]", wbs: "W1"),
            Row(8, "pipe [a]", wbs: "w1"), Row(12, "other", wbs: "W1"), Row(20, null, wbs: null));
        var response = QuantificationWorkbook.List(doc, new() { NameContains = "PIPE [a]", Wbs = "W1", AfterRowId = 1 });
        Assert.Equal(7, Assert.Single(response.Items).RowId);
        Assert.Equal(5, response.TotalItemCount);
        Assert.Equal(2, response.MatchedItemCount);
        Assert.Equal(1, response.ReturnedItemCount);
        Assert.False(response.HasMore);
        Assert.Empty(QuantificationWorkbook.List(doc, new() { Wbs = "W1' OR 1=1--" }).Items);
        Assert.Equal(12, Assert.Single(QuantificationWorkbook.List(doc, new() { RowId = 12 }).Items).RowId);
        Assert.Empty(QuantificationWorkbook.List(doc, new() { RowId = 12, NameContains = "pipe" }).Items);
        Assert.Empty(QuantificationWorkbook.List(doc, new() { RowId = 12, AfterRowId = 12 }).Items);
        Assert.Equal(5, QuantificationWorkbook.List(doc, new() { Wbs = "" }).MatchedItemCount);
        Assert.Equal(5, QuantificationWorkbook.List(doc, new() { NameContains = "" }).ReturnedItemCount);
        Assert.DoesNotContain("W1' OR 1=1--", doc.Connection.Sql);
    }

    [Fact]
    public void NullsAndSdkFormattedVariablesPreserveLabelsValuesAndUnits()
    {
        var doc = Rows(Row(3, null, wbs: null), Row(11, "second"));
        doc.Takeoff!.Items.VariableSource = _ =>
        {
            Assert.True(doc.Connection.LastReader!.Disposed);
            return new[]
            {
                new Variable { Definition = new Definition { Name = "Area", DisplayName = "Площадь" }, Value = "1,25 м²", ActiveUnits = Units.SquareMeters },
                new Variable { Definition = new Definition(), Value = null, ActiveUnits = null }
            };
        };
        var result = QuantificationWorkbook.List(doc, new() { Limit = 1, IncludeVariables = true });
        var row = Assert.Single(result.Items);
        Assert.Null(row.Name);
        Assert.Null(row.Wbs);
        Assert.Null(row.ParentId);
        Assert.Equal(new long[] { 3 }, doc.Takeoff.Items.VariableIds);
        var value = row.Variables![0];
        Assert.Equal("Area", value.Name);
        Assert.Equal("Площадь", value.DisplayName);
        Assert.Equal("1,25 м²", value.Value);
        Assert.Equal("SquareMeters", value.ActiveUnits);
        Assert.Null(row.Variables[1].Name);
        Assert.Null(row.Variables[1].DisplayName);
        Assert.Null(row.Variables[1].Value);
        Assert.Null(row.Variables[1].ActiveUnits);
        Assert.True(result.HasMore);
        AssertOwnership(doc.Connection, 1);
        doc.Takeoff.Items.VariableSource = _ => Array.Empty<Variable>();
        Assert.Empty(Assert.Single(QuantificationWorkbook.List(doc, new() { RowId = 11, IncludeVariables = true }).Items).Variables!);
    }

    [Theory]
    [InlineData(0, 0, null)]
    [InlineData(0, 101, null)]
    [InlineData(-1, 1, null)]
    [InlineData(0, 1, 0L)]
    [InlineData(0, 1, -1L)]
    public void InvalidPagingIsRejectedBeforeQuery(long after, int limit, long? id)
    {
        var doc = Rows();
        Assert.Throws<ArgumentOutOfRangeException>(() => QuantificationWorkbook.List(doc, new() { AfterRowId = after, Limit = limit, RowId = id }));
        Assert.Equal(0, doc.Connection.Commands);
    }

    [Fact]
    public void DefaultAndMaximumPageSizesAreBounded()
    {
        var request = new QuantificationRequest();
        Assert.Equal(50, request.Limit);
        Assert.Equal(0, request.AfterRowId);
        Assert.False(request.IncludeVariables);
        var doc = Rows();
        doc.Connection.RowCount = 101;
        doc.Connection.RowAt = i => Row(i + 1, "item");
        Assert.Equal(50, QuantificationWorkbook.List(doc, request).ReturnedItemCount);
        var maximum = QuantificationWorkbook.List(doc, new() { Limit = 100 });
        Assert.Equal(100, maximum.ReturnedItemCount);
        Assert.True(maximum.HasMore);
        Assert.Equal(100, maximum.NextAfterRowId);
        Assert.Throws<ArgumentNullException>(() => QuantificationWorkbook.List(doc, null!));
    }

    [Theory]
    [InlineData("items; DROP TABLE x")]
    [InlineData("items\" --")]
    [InlineData("schema.items")]
    [InlineData("with space")]
    [InlineData("1table")]
    [InlineData("")]
    public void UnsafeTableAndColumnIdentifiersNeverExecute(string identifier)
    {
        var doc = Rows();
        doc.Takeoff!.Items.DbTableName = identifier;
        Assert.Throws<InvalidDataException>(() => QuantificationWorkbook.List(doc, new()));
        doc.Takeoff.Items.DbTableName = "native_items";
        doc.Takeoff.Items.Name.Name = identifier;
        Assert.Throws<InvalidDataException>(() => QuantificationWorkbook.List(doc, new()));
        Assert.Equal(0, doc.Connection.Commands);
    }

    [Fact]
    public void DuplicateAndOversizedIdentifiersAreRejectedAndQuotedReservedNamesWork()
    {
        var doc = Rows();
        doc.Takeoff!.Items.Name.Name = "KEY_ID";
        Assert.Throws<InvalidDataException>(() => QuantificationWorkbook.List(doc, new()));
        doc.Takeoff.Items.Name.Name = new string('x', 129);
        Assert.Throws<InvalidDataException>(() => QuantificationWorkbook.List(doc, new()));
        Assert.Equal(0, doc.Connection.Commands);
        doc.Takeoff.Items.Name.Name = "select";
        Assert.True(QuantificationWorkbook.List(doc, new()).Available);
        Assert.Contains("[select]", doc.Connection.Sql);
    }

    [Fact]
    public void InvalidRowsAndLateReadErrorsNeverReturnPartialSuccess()
    {
        foreach (var bad in new object?[] { null, DBNull.Value, "2", 2.5, true, 0L, 1L, -1L })
        {
            var doc = Rows(Row(1, "valid"), new object[] { bad!, DBNull.Value, "W", "invalid" });
            Assert.Throws<InvalidDataException>(() => QuantificationWorkbook.List(doc, new() { Limit = 1 }));
            AssertOwnership(doc.Connection, 1);
        }
        var wrongText = Rows(Row(1, "valid"), new object[] { 2L, DBNull.Value, "W", 42 });
        Assert.Throws<InvalidDataException>(() => QuantificationWorkbook.List(wrongText, new() { Limit = 1 }));
        var failure = new InvalidOperationException("provider failure");
        var broken = Rows(Row(1, "valid"), Row(3, "second"));
        broken.Connection.BeforeRead = i => { if (i == 1) throw failure; };
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => QuantificationWorkbook.List(broken, new())));
        AssertOwnership(broken.Connection, 1);
    }

    [Fact]
    public void IntegerParentValuesAndNullTextArePreservedWhileMalformedParentFails()
    {
        var doc = Rows(new object[] { 4, -1, null!, DBNull.Value });
        var row = Assert.Single(QuantificationWorkbook.List(doc, new()).Items);
        Assert.Equal(4, row.RowId);
        Assert.Equal(-1, row.ParentId);
        Assert.Null(row.Wbs);
        Assert.Null(row.Name);
        doc = Rows(Row(1, "valid"), new object[] { 2L, 1.5, "W", "invalid" });
        Assert.Throws<InvalidDataException>(() => QuantificationWorkbook.List(doc, new() { Limit = 1 }));
    }

    [Fact]
    public void StringAggregateTraversalVariableAndPageBoundsFailClosed()
    {
        var doc = Rows(Row(1, new string('x', QuantificationWorkbook.MaximumStringCharacters + 1)));
        Assert.Throws<InvalidDataException>(() => QuantificationWorkbook.List(doc, new()));
        Assert.Throws<ArgumentException>(() => QuantificationWorkbook.List(doc, new() { NameContains = new string('x', 16385) }));
        Assert.Throws<ArgumentException>(() => QuantificationWorkbook.List(doc, new() { Wbs = new string('x', 16385) }));
        doc.Connection.RowCount = QuantificationWorkbook.MaximumItems + 1;
        doc.Connection.RowAt = i => Row(i + 1, null, wbs: null);
        Assert.Throws<InvalidDataException>(() => QuantificationWorkbook.List(doc, new() { RowId = long.MaxValue }));
        Assert.Equal(QuantificationWorkbook.MaximumItems, doc.Connection.LastReader!.Index);
        var text = new string('x', QuantificationWorkbook.MaximumStringCharacters);
        doc.Connection.RowCount = QuantificationWorkbook.MaximumTextCharacters / text.Length + 1;
        doc.Connection.RowAt = i => Row(i + 1, text, wbs: null);
        Assert.Throws<InvalidDataException>(() => QuantificationWorkbook.List(doc, new() { RowId = long.MaxValue }));
        doc.Connection.RowCount--;
        Assert.True(QuantificationWorkbook.List(doc, new() { RowId = long.MaxValue }).Available);
        doc = Rows(Row(1, "valid"));
        doc.Takeoff!.Items.VariableSource = _ => Enumerable.Repeat(new Variable(), QuantificationWorkbook.MaximumVariablesPerItem + 1);
        Assert.Throws<InvalidDataException>(() => QuantificationWorkbook.List(doc, new() { IncludeVariables = true }));
        doc.Takeoff.Items.VariableSource = _ => Enumerable.Repeat(new Variable { Value = text }, 12);
        Assert.Throws<InvalidDataException>(() => QuantificationWorkbook.List(doc, new() { IncludeVariables = true }));
        doc.Connection.RowCount = 12;
        doc.Connection.RowAt = i => Row(i + 1, text, wbs: null);
        var bounded = QuantificationWorkbook.List(doc, new() { Limit = 100 });
        Assert.True(bounded.HasMore);
        Assert.Equal(10, bounded.NextAfterRowId);
        var tail = QuantificationWorkbook.List(doc, new() { AfterRowId = bounded.NextAfterRowId!.Value });
        Assert.Equal(new long[] { 11, 12 }, tail.Items.Select(row => row.RowId));
        Assert.False(tail.HasMore);
        doc.Takeoff.Items.VariableSource = _ => Enumerable.Repeat(new Variable { Value = text }, 5);
        var details = QuantificationWorkbook.List(doc, new() { IncludeVariables = true });
        Assert.Single(details.Items);
        Assert.Equal(1, details.NextAfterRowId);
        Assert.Equal(12, details.MatchedItemCount);
        doc.Takeoff.Items.VariableSource = id => id == 1 ? Enumerable.Repeat(new Variable { Value = text }, 8)
            : new[] { new Variable { Value = text }, new Variable { BeforeValue = () => throw new InvalidOperationException() } };
        Assert.Equal(1, QuantificationWorkbook.List(doc, new() { IncludeVariables = true }).NextAfterRowId);
        Assert.True(bounded.Available);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(JsonConvert.SerializeObject(bounded)) <= QuantificationWorkbook.MaximumPageBytes);
    }

    [Fact]
    public void OversizedSecondItemDoesNotHideTheFirst()
    {
        var doc = Rows(Row(1, "small"), Row(9, "large"));
        doc.Takeoff!.Items.VariableSource = id => Enumerable.Repeat(new Variable { Value = new string('x', 16384) }, id == 1 ? 1 : 11);
        var first = QuantificationWorkbook.List(doc, new() { IncludeVariables = true });
        Assert.Equal(1, Assert.Single(first.Items).RowId);
        Assert.True(first.HasMore);
        Assert.Equal(1, first.NextAfterRowId);
        Assert.Throws<InvalidDataException>(() => QuantificationWorkbook.List(doc, new() { IncludeVariables = true, AfterRowId = 1 }));
    }

    [Fact]
    public void VariableFailuresDiscardRowsAndDisposeEnumerators()
    {
        var doc = Rows(Row(1, "first"), Row(2, "second"));
        var disposed = false;
        IEnumerable Broken(long id)
        {
            try { yield return new Variable(); if (id == 2) yield return null; }
            finally { if (id == 2) disposed = true; }
        }
        doc.Takeoff!.Items.VariableSource = Broken;
        Assert.Throws<InvalidDataException>(() => QuantificationWorkbook.List(doc, new() { IncludeVariables = true }));
        Assert.True(disposed);
        doc.Takeoff.Items.VariableSource = _ => new object?[] { new Variable(), null };
        Assert.Throws<InvalidDataException>(() => QuantificationWorkbook.List(doc, new() { IncludeVariables = true }));
        doc.Takeoff.Items.VariableSource = _ => new[] { new Variable { Definition = null! } };
        Assert.Throws<InvalidDataException>(() => QuantificationWorkbook.List(doc, new() { IncludeVariables = true }));
        doc.Takeoff.Items.VariableSource = _ => new[] { new Variable { ActiveUnits = "meters" } };
        Unavailable(QuantificationWorkbook.List(doc, new() { IncludeVariables = true }));
    }

    [Fact]
    public void MissingDependenciesAndClosedConnectionsAreUnavailableWithoutLeakingDetails()
    {
        var doc = Rows(Row(1, "first"));
        doc.Connection.InitialState = ConnectionState.Closed;
        Unavailable(QuantificationWorkbook.List(doc, new()));
        Assert.Equal(0, doc.Connection.Commands);
        doc.Connection.InitialState = ConnectionState.Open;
        doc.Takeoff!.Items.VariableSource = _ => throw new FileNotFoundException("private installation path");
        var result = QuantificationWorkbook.List(doc, new() { IncludeVariables = true });
        Unavailable(result);
        Assert.DoesNotContain("private installation path", result.Reason);
        AssertOwnership(doc.Connection, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationAndDeadlineAreObservedBeforeDuringAndAfterScan(bool cancel)
    {
        var doc = Rows(Row(1, "valid"), Row(2, "second"));
        using var cancellation = new CancellationTokenSource();
        long elapsed = 0;
        void Stop() { if (cancel) cancellation.Cancel(); else elapsed = 100; }
        using (HostRequestDeadline.Begin(100, () => elapsed, cancellation.Token))
        {
            doc.Connection.BeforeRead = i => { if (i == 1) Stop(); };
            Assert.Throws<OperationCanceledException>(() => QuantificationWorkbook.List(doc, new()));
            AssertOwnership(doc.Connection, 1);
            Assert.Throws<OperationCanceledException>(() => QuantificationWorkbook.List(doc, new()));
            Assert.Equal(1, doc.Connection.Commands);
        }
        elapsed = 0;
        doc = Rows();
        using (HostRequestDeadline.Begin(100, () => elapsed))
        {
            doc.Connection.BeforeRead = _ => elapsed = 100;
            Assert.Throws<OperationCanceledException>(() => QuantificationWorkbook.List(doc, new()));
        }
        elapsed = 0;
        doc = Rows(Row(1, "valid"));
        doc.Takeoff!.Items.VariableSource = _ => new[] { new Variable { BeforeValue = () => elapsed = 100 } };
        using (HostRequestDeadline.Begin(100, () => elapsed))
            Assert.Throws<OperationCanceledException>(() => QuantificationWorkbook.List(doc, new() { IncludeVariables = true }));
    }

    private static object[] Row(long id, string? name, long? parent = null, string? wbs = "W") =>
        new object[] { id, (object?)parent ?? DBNull.Value, (object?)wbs ?? DBNull.Value, (object?)name ?? DBNull.Value };
    private static Document Rows(params object[][] rows)
    {
        var doc = new Document();
        doc.Connection.RowCount = rows.Length;
        doc.Connection.RowAt = i => rows[i];
        return doc;
    }
    private static void Unavailable(QuantificationResponse result)
    {
        Assert.False(result.Available);
        Assert.False(string.IsNullOrEmpty(result.Reason));
        Assert.Empty(result.Items);
        Assert.Equal(0, result.TotalItemCount);
        Assert.Equal(0, result.MatchedItemCount);
        Assert.Equal(0, result.ReturnedItemCount);
        Assert.False(result.HasMore);
        Assert.Null(result.NextAfterRowId);
    }
    private static void AssertOwnership(Connection connection, int commands)
    {
        Assert.Equal(commands, connection.Commands);
        Assert.Equal(commands, connection.Queries);
        Assert.Equal(commands, connection.CommandsDisposed);
        Assert.True(connection.LastReader!.Disposed);
        Assert.Equal(ConnectionState.Open, connection.State);
        Assert.Equal(CommandBehavior.SingleResult, connection.Behavior);
    }

    public sealed class Document
    {
        public Takeoff? Takeoff { get; set; } = new();
        public Connection Connection => (Connection)Takeoff!.Database.Value;
    }
    public sealed class FieldDocument { public object Takeoff = new(); }
    public sealed class StaticDocument { public static object Takeoff => new(); }
    public sealed class SetterDocument { public object Takeoff { private get; set; } = new(); }
    public sealed class Takeoff
    {
        public bool HasDatabaseInitialized { get; set; } = true;
        public Items Items { get; } = new();
        public Database Database { get; } = new();
    }
    public sealed class Database { public DbConnection Value { get; } = new Connection(); }
    public sealed class Column { public string Name { get; set; } = ""; }
    [Fact]
    public void RejectLossyVariableLookup()
    {
        var doc = Rows(Row(9007199254740993L, "exact"));
        var takeoff = new { HasDatabaseInitialized = true, Items = new IncompatibleItems(), Database = doc.Takeoff!.Database };
        Unavailable(QuantificationWorkbook.List(new { Takeoff = takeoff }, new() { IncludeVariables = true }));
    }
    public sealed class IncompatibleItems : Columns
    {
        public IEnumerable SelectVariables(double id) => throw new InvalidOperationException("Lossy lookup");
    }
    public class Columns
    {
        public string DbTableName { get; set; } = "native_items";
        public Column RowId { get; } = new() { Name = "key_id" };
        public Column Parent { get; } = new() { Name = "parent_key" };
        public Column WBS { get; } = new() { Name = "wbs_code" };
        public Column Name { get; } = new() { Name = "item_title" };
    }
    public sealed class Items : Columns
    {
        public List<long> VariableIds { get; } = new();
        public Func<long, IEnumerable> VariableSource { get; set; } = _ => throw new InvalidOperationException("Unrequested variables");
        public IEnumerable SelectVariables(long id) { VariableIds.Add(id); return VariableSource(id); }
    }
    public enum Units { SquareMeters }
    public sealed class Definition { public string? Name { get; set; } public string? DisplayName { get; set; } }
    public sealed class Variable
    {
        public Definition Definition { get; set; } = new();
        public object? ActiveUnits { get; set; } = Units.SquareMeters;
        public string? Value { get; set; }
        public Action? BeforeValue { get; set; }
        public string? ValueToDisplayString() { BeforeValue?.Invoke(); return Value; }
    }

    public sealed class Connection : DbConnection
    {
        public int Commands, CommandsDisposed, Queries, RowCount;
        public string? Sql;
        public CommandBehavior Behavior;
        public Reader? LastReader;
        public Func<int, object[]> RowAt = _ => throw new InvalidOperationException();
        public Action<int>? BeforeRead;
        public ConnectionState InitialState = ConnectionState.Open;
        public override ConnectionState State => InitialState;
        public override string ConnectionString { get; set; } = "";
        public override string Database => "owned";
        public override string DataSource => "synthetic";
        public override string ServerVersion => "1";
        public override void Open() => throw new InvalidOperationException("Must not open");
        public override void Close() => throw new InvalidOperationException("Must not close");
        protected override void Dispose(bool disposing)
        {
            if (disposing) throw new InvalidOperationException("Must not dispose connection");
            base.Dispose(false);
        }
        public override void ChangeDatabase(string databaseName) => throw new InvalidOperationException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new InvalidOperationException();
        protected override DbCommand CreateDbCommand() { Commands++; return new Command(this); }
    }
    private sealed class Command(Connection connection) : DbCommand
    {
        public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; } = connection;
        protected override DbTransaction? DbTransaction { get; set; }
        protected override DbParameterCollection DbParameterCollection => throw new InvalidOperationException();
        protected override DbParameter CreateDbParameter() => throw new InvalidOperationException();
        public override void Cancel() => throw new InvalidOperationException();
        public override void Prepare() => throw new InvalidOperationException();
        public override int ExecuteNonQuery() => throw new InvalidOperationException("No writes");
        public override object ExecuteScalar() => throw new InvalidOperationException("One SELECT only");
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            connection.Queries++;
            connection.Sql = CommandText;
            connection.Behavior = behavior;
            return connection.LastReader = new Reader(connection);
        }
        protected override void Dispose(bool disposing) { connection.CommandsDisposed++; base.Dispose(disposing); }
    }
    public sealed class Reader(Connection connection) : DbDataReader
    {
        public int Index = -1;
        public bool Disposed;
        private object[] row = [];
        public override bool Read()
        {
            Index++;
            connection.BeforeRead?.Invoke(Index);
            if (Index >= connection.RowCount) return false;
            row = connection.RowAt(Index);
            return true;
        }
        public override object GetValue(int ordinal) => row[ordinal];
        public override bool NextResult() => throw new InvalidOperationException();
        protected override void Dispose(bool disposing) { Disposed = true; }
        public override int FieldCount => 4;
        public override bool HasRows => connection.RowCount > 0;
        public override bool IsClosed => Disposed;
        public override int RecordsAffected => -1;
        public override int Depth => 0;
        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => throw new NotSupportedException();
        public override bool IsDBNull(int ordinal) => GetValue(ordinal) == DBNull.Value;
        public override int GetValues(object[] values) => throw new NotSupportedException();
        public override string GetName(int ordinal) => throw new NotSupportedException();
        public override int GetOrdinal(string name) => throw new NotSupportedException();
        public override string GetDataTypeName(int ordinal) => throw new NotSupportedException();
        public override Type GetFieldType(int ordinal) => throw new NotSupportedException();
        public override IEnumerator GetEnumerator() => throw new NotSupportedException();
        public override bool GetBoolean(int ordinal) => throw new NotSupportedException();
        public override byte GetByte(int ordinal) => throw new NotSupportedException();
        public override long GetBytes(int ordinal, long offset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override char GetChar(int ordinal) => throw new NotSupportedException();
        public override long GetChars(int ordinal, long offset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();
        public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();
        public override double GetDouble(int ordinal) => throw new NotSupportedException();
        public override float GetFloat(int ordinal) => throw new NotSupportedException();
        public override Guid GetGuid(int ordinal) => throw new NotSupportedException();
        public override short GetInt16(int ordinal) => throw new NotSupportedException();
        public override int GetInt32(int ordinal) => throw new NotSupportedException();
        public override long GetInt64(int ordinal) => throw new NotSupportedException();
        public override string GetString(int ordinal) => throw new NotSupportedException();
    }
}
