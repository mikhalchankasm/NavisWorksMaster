using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NavisHelper.Core.Import;
using Xunit;

namespace NavisHelper.McpServer.Tests
{
    public sealed class CustomPropertyBatchPlannerTests
    {
        [Fact]
        public void MixedBatchGroupsTwoTabsTracesEveryConflictRecordAndBlocksApply()
        {
            var unique = new Candidate("001");
            var rows = new[]
            {
                Row(2, "001", "Identity", "Code", "001"),
                Row(3, "001", "Identity", "Code", "001"),
                Row(4, "001", "Details", "Note", " first\nline "),
                Row(5, "001", "Details", "Status", "new"),
                Row(6, "001", "Details", "Status", "old"),
                Row(7, "001", "Details", "Status", "new"),
                Row(8, "missing", "Identity", "Code", "x"),
                Row(9, "duplicate", "Identity", "Code", "x"),
                Row(10, "001", " ", "Code", "x"),
                Row(11, "missing", "Details", "Note", "x"),
                Row(12, "duplicate", "Details", "Note", "x")
            };

            var plan = CustomPropertyBatchPlanner.Plan(rows,
                new[] { unique, new Candidate("duplicate"), new Candidate("duplicate") }, item => item.Key);

            Assert.False(plan.CanApply);
            var item = Assert.Single(plan.Items);
            Assert.Same(unique, item.Item);
            Assert.Equal("001", item.Key);
            Assert.Equal(new[] { "Identity", "Details" }, item.Tabs.Select(tab => tab.Tab));
            var code = Assert.Single(item.Tabs[0].Properties);
            Assert.Equal("Code", code.Property);
            Assert.Equal("001", code.Value);
            Assert.Equal(new[] { 2, 3 }, code.RecordNumbers);
            var note = Assert.Single(item.Tabs[1].Properties);
            Assert.Equal("Note", note.Property);
            Assert.Equal(" first\nline ", note.Value);

            Assert.Equal(4, plan.Diagnostics.Count);
            var conflict = Assert.Single(plan.Diagnostics, d => d.Kind == CustomPropertyDiagnosticKind.ConflictingAssignment);
            Assert.Equal("001", conflict.Key);
            Assert.Equal("Details", conflict.Tab);
            Assert.Equal("Status", conflict.Property);
            Assert.Equal(new[] { 5, 6, 7 }, conflict.RecordNumbers);
            Assert.Equal(new[] { 8, 11 }, Assert.Single(plan.Diagnostics,
                d => d.Kind == CustomPropertyDiagnosticKind.MissingMatch).RecordNumbers);
            Assert.Equal(new[] { 9, 12 }, Assert.Single(plan.Diagnostics,
                d => d.Kind == CustomPropertyDiagnosticKind.AmbiguousMatch).RecordNumbers);
            Assert.Equal(new[] { 10 }, Assert.Single(plan.Diagnostics,
                d => d.Kind == CustomPropertyDiagnosticKind.InvalidRow).RecordNumbers);
        }

        [Fact]
        public void TenThousandKeysTraverseOnceReadEveryCandidateOnceAndDetectLateDuplicates()
        {
            const int count = 10000;
            var rows = Enumerable.Range(0, count).Select(i => Row(i + 1, i.ToString("D5"), "Tab", "P", "v"));
            var candidates = Enumerable.Range(0, count).Select(i => new Candidate(i.ToString("D5")))
                .Concat(new[] { new Candidate("unrequested"), new Candidate(null), new Candidate("00000"), new Candidate("09999") })
                .ToArray();
            var stream = new SingleTraversal<Candidate>(candidates);

            var plan = CustomPropertyBatchPlanner.Plan(rows, stream, candidate =>
            {
                candidate.Reads++;
                Assert.Equal(1, candidate.Reads);
                return candidate.Key;
            });

            Assert.Equal(1, stream.Traversals);
            Assert.Equal(10004, candidates.Sum(candidate => candidate.Reads));
            Assert.All(candidates, candidate => Assert.Equal(1, candidate.Reads));
            Assert.False(plan.CanApply);
            Assert.Equal(9998, plan.Items.Count);
            Assert.DoesNotContain(plan.Items, item => item.Key == "00000" || item.Key == "09999");
            Assert.Equal(2, plan.Diagnostics.Count);
            Assert.All(plan.Diagnostics, d => Assert.Equal(CustomPropertyDiagnosticKind.AmbiguousMatch, d.Kind));
            Assert.Equal(new[] { 1, 10000 }, plan.Diagnostics.SelectMany(d => d.RecordNumbers));
        }

        [Fact]
        public void ExactKeysTabsPropertiesAndValuesPreserveZerosCaseAndWhitespace()
        {
            var keys = new[] { "001", "1", "ID", "id", " ID " };
            var rows = keys.Select((key, i) => Row(i + 1, key, "Tab", "P", "")).ToList();
            rows.Add(Row(6, "001", "tab", "P", " "));
            rows.Add(Row(7, "001", "Tab", "p", "v"));
            var plan = CustomPropertyBatchPlanner.Plan(rows, keys, key => key);

            Assert.True(plan.CanApply);
            Assert.Empty(plan.Diagnostics);
            Assert.Equal(keys, plan.Items.Select(item => item.Item));
            var first = plan.Items[0];
            Assert.Equal(new[] { "Tab", "tab" }, first.Tabs.Select(tab => tab.Tab));
            Assert.Equal(new[] { "P", "p" }, first.Tabs[0].Properties.Select(property => property.Property));
            Assert.Equal("", first.Tabs[0].Properties[0].Value);
            Assert.Equal(" ", first.Tabs[1].Properties[0].Value);
        }

        [Theory]
        [InlineData(0, "key", "tab", "property", "value")]
        [InlineData(-1, "key", "tab", "property", "value")]
        [InlineData(1, null, "tab", "property", "value")]
        [InlineData(1, "", "tab", "property", "value")]
        [InlineData(1, " ", "tab", "property", "value")]
        [InlineData(1, "key", null, "property", "value")]
        [InlineData(1, "key", "", "property", "value")]
        [InlineData(1, "key", "\t", "property", "value")]
        [InlineData(1, "key", "tab", null, "value")]
        [InlineData(1, "key", "tab", "", "value")]
        [InlineData(1, "key", "tab", " ", "value")]
        [InlineData(1, "key", "tab", "property", null)]
        public void InvalidRowsReportSourceRecordAndBlockApply(int record, string key, string tab, string property, string value)
        {
            var plan = CustomPropertyBatchPlanner.Plan(new[] { Row(record, key, tab, property, value) }, new[] { "key" }, item => item);
            Assert.False(plan.CanApply);
            Assert.Empty(plan.Items);
            var diagnostic = Assert.Single(plan.Diagnostics);
            Assert.Equal(CustomPropertyDiagnosticKind.InvalidRow, diagnostic.Kind);
            Assert.Equal(new[] { record }, diagnostic.RecordNumbers);
        }

        [Fact]
        public void EmptyBatchAndNullRowCannotApplyOrScanModel()
        {
            var candidates = new SingleTraversal<string>(new[] { "key" });
            var empty = CustomPropertyBatchPlanner.Plan(Array.Empty<CustomPropertyRow>(), candidates, item => item);
            Assert.False(empty.CanApply);
            Assert.Empty(empty.Items);
            Assert.Empty(empty.Diagnostics);
            var invalid = CustomPropertyBatchPlanner.Plan(new CustomPropertyRow[] { null }, candidates, item => item);
            Assert.False(invalid.CanApply);
            Assert.Equal(CustomPropertyDiagnosticKind.InvalidRow, Assert.Single(invalid.Diagnostics).Kind);
            Assert.Equal(0, candidates.Traversals);
        }

        [Fact]
        public void ConflictingValuesAreOrdinalAndNeverPickAValue()
        {
            var plan = CustomPropertyBatchPlanner.Plan(new[]
            {
                Row(1, "k", "t", "p", "Value"), Row(2, "k", "t", "p", "value"), Row(3, "k", "t", "p", "Value")
            }, new[] { "k" }, item => item);
            Assert.False(plan.CanApply);
            Assert.Empty(plan.Items);
            Assert.Equal(new[] { 1, 2, 3 }, Assert.Single(plan.Diagnostics).RecordNumbers);
        }

        [Fact]
        public void MissingAndAmbiguousKeysStillReportConflicts()
        {
            var plan = CustomPropertyBatchPlanner.Plan(new[]
            {
                Row(1, "missing", "t", "p", "a"), Row(2, "missing", "t", "p", "b"),
                Row(3, "duplicate", "t", "p", "a"), Row(4, "duplicate", "t", "p", "b")
            }, new[] { "duplicate", "duplicate" }, item => item);
            Assert.False(plan.CanApply);
            Assert.Empty(plan.Items);
            Assert.Equal(4, plan.Diagnostics.Count);
            Assert.Equal(2, plan.Diagnostics.Count(d => d.Kind == CustomPropertyDiagnosticKind.ConflictingAssignment));
        }

        [Fact]
        public void ResultCollectionsAreReadOnlySnapshots()
        {
            var rows = new List<CustomPropertyRow> { Row(1, "k", "t", "p", "v"), Row(2, "k", "t", "p", "v") };
            var plan = CustomPropertyBatchPlanner.Plan(new SingleTraversal<CustomPropertyRow>(rows), new[] { "k" }, item => item);
            rows.Clear();
            Assert.True(plan.CanApply);
            var itemPlan = Assert.Single(plan.Items);
            var tab = Assert.Single(itemPlan.Tabs);
            var assignment = Assert.Single(tab.Properties);
            Assert.Equal(new[] { 1, 2 }, assignment.RecordNumbers);
            AssertReadOnly(plan.Items);
            AssertReadOnly(plan.Diagnostics);
            AssertReadOnly(itemPlan.Tabs);
            AssertReadOnly(tab.Properties);
            AssertReadOnly(assignment.RecordNumbers);
        }

        [Fact]
        public void NullArgumentsAreProgrammingErrorsAndReaderExceptionsPropagate()
        {
            var rows = new[] { Row(1, "k", "t", "p", "v") };
            Assert.Throws<ArgumentNullException>(() => CustomPropertyBatchPlanner.Plan(null, new[] { "k" }, item => item));
            Assert.Throws<ArgumentNullException>(() => CustomPropertyBatchPlanner.Plan(rows, (IEnumerable<string>)null, item => item));
            Assert.Throws<ArgumentNullException>(() => CustomPropertyBatchPlanner.Plan(rows, new[] { "k" }, (Func<string, string>)null));
            var expected = new InvalidOperationException("Reader failure");
            Assert.Same(expected, Assert.Throws<InvalidOperationException>(() =>
                CustomPropertyBatchPlanner.Plan(rows, new[] { "k" }, item => { throw expected; })));
        }

        private static CustomPropertyRow Row(int record, string key, string tab, string property, string value)
        {
            return new CustomPropertyRow(record, key, tab, property, value);
        }

        private static void AssertReadOnly<T>(IReadOnlyList<T> values)
        {
            var collection = Assert.IsAssignableFrom<IList<T>>(values);
            Assert.True(collection.IsReadOnly);
            Assert.Throws<NotSupportedException>(() => collection.Add(default(T)));
        }

        private sealed class Candidate
        {
            internal Candidate(string key) { Key = key; }
            internal string Key { get; }
            internal int Reads { get; set; }
        }

        private sealed class SingleTraversal<T> : IEnumerable<T>
        {
            private readonly IEnumerable<T> values;
            internal SingleTraversal(IEnumerable<T> values) { this.values = values; }
            internal int Traversals { get; private set; }
            public IEnumerator<T> GetEnumerator()
            {
                Assert.Equal(1, ++Traversals);
                return values.GetEnumerator();
            }
            IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
        }
    }
}
