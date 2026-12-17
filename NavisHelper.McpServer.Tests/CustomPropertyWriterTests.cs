using System;
using System.Collections.Generic;
using System.Linq;
using NavisHelper.Core.Import;
using Xunit;

namespace NavisHelper.McpServer.Tests
{
    public sealed class CustomPropertyWriterTests
    {
        [Fact]
        public void LocalizedLabelsHaveStableAsciiNamesAndCannotAliasUserSuppliedNames()
        {
            var store = new FakeStore();
            var writer = new CustomPropertyWriter<string>(store);
            var plan = Plan(Row("a", "Монтаж", "Статус", "001"), Row("a", "Монтаж", "Номер", "007"));
            Assert.True(writer.Apply(writer.Preview(plan)).Completed);
            var values = store.Values["a"]["Монтаж"];
            Assert.Equal("Статус", values[0].DisplayName);
            Assert.NotEqual(values[0].InternalName, values[1].InternalName);
            Assert.All(values, p => Assert.Matches("^NH_[0-9A-F]{64}$", p.InternalName));
            Assert.Equal(1, writer.Preview(plan).UnchangedTabs);
            foreach (var rows in new[] { new[] { "Статус", values[0].InternalName }, new[] { values[0].InternalName, "Статус" } })
                Assert.False(writer.Preview(Plan(Row("a", "QA", rows[0], "x"), Row("a", "QA", rows[1], "y"))).CanApply);
        }

        [Fact]
        public void PreviewThenApplyPreservesOtherTabsInternalNamesOrderAndTypedValuesAndRepeatWritesNothing()
        {
            var store = new FakeStore();
            var writer = new CustomPropertyWriter<string>(store);
            var originalTabs = store.Tabs["a"].ToArray();
            var plan = Plan(Row("a", "Second", "Code", "new"), Row("a", "Second", "Added", ""),
                Row("a", "Created", "Text", " 001\nline "));
            var preview = writer.Preview(plan);
            Assert.True(preview.CanApply);
            Assert.Equal((1, 1, 0), (preview.CreatedTabs, preview.UpdatedTabs, preview.UnchangedTabs));
            Assert.Empty(store.Writes);
            Assert.Equal("old", store.Values["a"]["Second"][0].Value);
            var result = writer.Apply(preview);
            Assert.True(result.Completed);
            Assert.Equal((2, 2, 2), (result.AttemptedTabs, result.WrittenTabs, result.VerifiedTabs));
            Assert.Equal(new[] { "a:Second:2", "a:Created:0" }, store.Writes);
            Assert.Equal(originalTabs, store.Tabs["a"].Take(originalTabs.Length));
            Assert.Equal("tab_second", store.Tabs["a"].Single(t => t.DisplayName == "Second").InternalName);
            Assert.Equal(new[] { "code_internal", "typed_internal", "Added" },
                store.Values["a"]["Second"].Select(p => p.InternalName));
            Assert.Equal(new[] { "Code", "Typed", "Added" }, store.Values["a"]["Second"].Select(p => p.DisplayName));
            Assert.Equal(42, Assert.IsType<int>(store.Values["a"]["Second"][1].Value));
            Assert.Equal(" 001\nline ", store.Values["a"]["Created"][0].Value);
            Assert.DoesNotContain(store.PropertyReads, name => name.EndsWith(":First") || name.EndsWith(":BuiltIn"));
            var repeat = writer.Preview(plan);
            Assert.Equal((0, 0, 2), (repeat.CreatedTabs, repeat.UpdatedTabs, repeat.UnchangedTabs));
            Assert.True(writer.Apply(repeat).Completed);
            Assert.Equal(2, store.Writes.Count);
        }

        [Theory]
        [InlineData("BuiltIn", "P", "v", "BuiltInTarget")]
        [InlineData("second", "Code", "v", "AmbiguousTarget")]
        [InlineData("Second", "code", "v", "AmbiguousTarget")]
        [InlineData("Second", "code_internal", "v", "AmbiguousTarget")]
        [InlineData("Second", "Typed", "42", "UnsafeValue")]
        [InlineData("Bad\0tab", "P", "v", "InvalidText")]
        [InlineData("Second", "Bad\0property", "v", "InvalidText")]
        [InlineData("Second", "Code", "bad\0value", "InvalidText")]
        public void LastItemConflictBlocksEveryWrite(string tab, string property, string value, string code)
        {
            var store = new FakeStore();
            var writer = new CustomPropertyWriter<string>(store);
            var preview = writer.Preview(Plan(Row("a", "Second", "Code", "new"), Row("b", tab, property, value)));
            Assert.False(preview.CanApply);
            Assert.Contains(preview.Diagnostics, d => d.Code == code && d.Key == "b" && d.Tab == tab);
            Assert.False(writer.Apply(preview).Completed);
            Assert.Empty(store.Writes);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void DuplicateOrInternalAliasTargetBlocksWithoutReadingUnrelatedProperties(bool tabAlias)
        {
            var store = new FakeStore();
            if (tabAlias) store.Tabs["b"].Add(new CustomPropertyTab(true, 3, "SECOND", "other"));
            else store.Values["b"]["Second"].Add(new CustomPropertyValue("Other", "CODE", "x"));
            var writer = new CustomPropertyWriter<string>(store);
            var preview = writer.Preview(Plan(Row("a", "Second", "Code", "new"), Row("b", "Second", "Code", "new")));
            Assert.False(preview.CanApply);
            Assert.Contains(preview.Diagnostics, d => d.Code == "AmbiguousTarget");
            writer.Apply(preview);
            Assert.Empty(store.Writes);
        }

        [Fact]
        public void RequestedCaseAliasesAndBlockedPlannerNeverWrite()
        {
            var store = new FakeStore();
            var writer = new CustomPropertyWriter<string>(store);
            foreach (var rows in new[]
            {
                new[] { Row("a", "New", "P", "x"), Row("a", "NEW", "P", "y") },
                new[] { Row("a", "New", "P", "x"), Row("a", "New", "p", "y") },
                new[] { Row("a", "Second", "Code", "x"), Row("b", "Second", "Code", "x"), Row("b", "Second", "Code", "y") }
            })
            {
                var preview = writer.Preview(Plan(rows));
                Assert.False(preview.CanApply);
                Assert.NotEmpty(preview.Diagnostics);
                Assert.False(writer.Apply(preview).Completed);
            }
            Assert.Empty(store.Writes);
        }

        [Fact]
        public void ExactModelKeysRemainCaseSensitiveButNulKeysAreRejected()
        {
            var store = new FakeStore();
            var writer = new CustomPropertyWriter<string>(store);
            var bad = CustomPropertyBatchPlanner.Plan(new[] { Row("bad\0key", "Second", "Code", "bad") }, new[] { "a" }, _ => "bad\0key");
            var preview = writer.Preview(bad);
            Assert.False(preview.CanApply);
            Assert.Equal("InvalidText", Assert.Single(preview.Diagnostics).Code);
            Assert.Empty(store.PropertyReads);
            Assert.Empty(store.Writes);
            var plan = CustomPropertyBatchPlanner.Plan(new[] { Row("A", "Second", "Code", "1"), Row("a", "Second", "Code", "2") },
                new[] { "a", "b" }, item => item == "b" ? "A" : "a");
            Assert.True(writer.Apply(writer.Preview(plan)).Completed);
            Assert.Equal("1", store.Values["b"]["Second"][0].Value);
            Assert.Equal("2", store.Values["a"]["Second"][0].Value);
        }

        [Fact]
        public void PreflightReadFailuresAndUnsupportedUntouchedVariantsBlockWholeBatch()
        {
            var store = new FakeStore { FailRead = "b:Second" };
            var writer = new CustomPropertyWriter<string>(store);
            var plan = Plan(Row("a", "Second", "Code", "new"), Row("b", "Second", "Code", "new"));
            Assert.Contains(writer.Preview(plan).Diagnostics, d => d.Code == "ReadFailed" && d.Key == "b");
            store.FailRead = null;
            store.Values["b"]["Second"][1] = new CustomPropertyValue("Typed", "typed_internal", new object());
            var preview = writer.Preview(plan);
            Assert.Contains(preview.Diagnostics, d => d.Code == "UnsafeValue");
            writer.Apply(preview);
            Assert.Empty(store.Writes);
        }

        public static IEnumerable<object[]> ScalarValues()
        {
            foreach (var value in new object[] { true, (byte)7, (sbyte)-7, (short)-12, (ushort)12, -42, (uint)42,
                (long)-42, (ulong)42, 1.5f, 2.25, 3.75m, new DateTime(2026, 12, 17), "  text " })
                yield return new[] { value };
        }

        [Theory]
        [MemberData(nameof(ScalarValues))]
        public void UntouchedScalarVariantsRetainTheirTypeAndValue(object value)
        {
            var store = new FakeStore();
            store.Values["a"]["Second"][1] = new CustomPropertyValue("Typed", "typed_internal", value);
            var writer = new CustomPropertyWriter<string>(store);
            var result = writer.Apply(writer.Preview(Plan(Row("a", "Second", "Code", "new"))));
            Assert.True(result.Completed);
            var actual = store.Values["a"]["Second"][1];
            Assert.Equal(value.GetType(), actual.Value.GetType());
            Assert.Equal(value, actual.Value);
        }

        [Fact]
        public void ValuesThatCannotRoundTripThroughComBlockBeforeAnyWrite()
        {
            foreach (var unsafeValue in new object[] { null, DBNull.Value, new[] { 1, 2 }, new object(), DateTime.MinValue,
                new DateTime(2026, 12, 17).AddTicks(1), new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc) })
            {
                var store = new FakeStore();
                store.Values["b"]["Second"][1] = new CustomPropertyValue("Typed", "typed_internal", unsafeValue);
                var writer = new CustomPropertyWriter<string>(store);
                var preview = writer.Preview(Plan(Row("a", "Second", "Code", "new"), Row("b", "Second", "Code", "new")));
                Assert.False(preview.CanApply);
                Assert.Contains(preview.Diagnostics, d => d.Code == "UnsafeValue" && d.Key == "b");
                writer.Apply(preview);
                Assert.Empty(store.Writes);
            }
        }

        [Fact]
        public void EmptyAndWhitespaceTextRemainExactAndNewPropertiesAppendInPlanOrder()
        {
            var store = new FakeStore();
            var writer = new CustomPropertyWriter<string>(store);
            var result = writer.Apply(writer.Preview(Plan(Row("a", "Second", "Code", ""),
                Row("a", "Second", "Z", " "), Row("a", "Second", "A", "001"))));
            Assert.True(result.Completed);
            Assert.Single(store.Writes);
            Assert.Equal(new[] { "Code", "Typed", "Z", "A" }, store.Values["a"]["Second"].Select(p => p.DisplayName));
            Assert.Equal(new object[] { "", 42, " ", "001" }, store.Values["a"]["Second"].Select(p => p.Value));
        }

        [Fact]
        public void PreflightStillReadsEveryTargetAfterAnEarlyConflict()
        {
            var store = new FakeStore();
            var writer = new CustomPropertyWriter<string>(store);
            var preview = writer.Preview(Plan(Row("a", "BuiltIn", "P", "new"),
                Row("b", "Second", "Typed", "unsafe"), Row("c", "Second", "Code", "new")));
            Assert.False(preview.CanApply);
            Assert.Equal(2, preview.Diagnostics.Count);
            Assert.Contains("b:Second", store.PropertyReads);
            Assert.Contains("c:Second", store.PropertyReads);
            writer.Apply(preview);
            Assert.Empty(store.Writes);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void StaleLastSnapshotOrNewTargetConflictBlocksWholeBatch(bool newTarget)
        {
            var store = new FakeStore();
            var writer = new CustomPropertyWriter<string>(store);
            var preview = writer.Preview(Plan(Row("a", "Second", "Code", "new"),
                Row("b", newTarget ? "Created" : "Second", "Code", "new")));
            if (newTarget) store.Tabs["b"].Add(new CustomPropertyTab(false, 0, "Created", "Created"));
            else store.Values["b"]["Second"][1] = new CustomPropertyValue("Typed", "typed_internal", 43);
            var result = writer.Apply(preview);
            Assert.False(result.Completed);
            Assert.Contains(result.Diagnostics, d => d.Code == "StaleSnapshot" && d.Key == "b");
            Assert.Empty(store.Writes);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void WriteFailureOrReadBackMismatchStopsWithMeasuredPartialProgress(bool mismatch)
        {
            var store = new FakeStore { FailWrite = mismatch ? null : "b:Second", Mismatch = mismatch ? "b:Second" : null };
            var writer = new CustomPropertyWriter<string>(store);
            var preview = writer.Preview(Plan(Row("a", "Second", "Code", "new"),
                Row("b", "Second", "Code", "new"), Row("c", "Second", "Code", "new")));
            var result = writer.Apply(preview);
            Assert.False(result.Completed);
            Assert.Equal(2, result.AttemptedTabs);
            Assert.Equal(mismatch ? 2 : 1, result.WrittenTabs);
            Assert.Equal(1, result.VerifiedTabs);
            Assert.Equal(mismatch ? "ReadBackMismatch" : "WriteFailed", Assert.Single(result.Diagnostics).Code);
            Assert.Equal("old", store.Values["c"]["Second"][0].Value);
            Assert.Equal("new", store.Values["a"]["Second"][0].Value);
        }

        [Fact]
        public void ThrowingWriteMayHaveMutatedAndIsNeverRetriedOrRolledBack()
        {
            var store = new FakeStore { FailAfterWrite = "a:Second" };
            var writer = new CustomPropertyWriter<string>(store);
            var result = writer.Apply(writer.Preview(Plan(Row("a", "Second", "Code", "new"), Row("b", "Second", "Code", "new"))));
            Assert.False(result.Completed);
            Assert.Equal((1, 0, 0), (result.AttemptedTabs, result.WrittenTabs, result.VerifiedTabs));
            Assert.Single(store.Writes);
            Assert.Equal("WriteFailed", Assert.Single(result.Diagnostics).Code);
            Assert.Equal("new", store.Values["a"]["Second"][0].Value);
            Assert.Equal("old", store.Values["b"]["Second"][0].Value);
        }

        [Fact]
        public void ReadBackFailureAndTypeMismatchAreNotReportedAsVerified()
        {
            foreach (bool readFailure in new[] { false, true })
            {
                var store = new FakeStore();
                store.AfterWrite = () =>
                {
                    if (readFailure) store.FailRead = "a:Second";
                    else store.Values["a"]["Second"][1] = new CustomPropertyValue("Typed", "typed_internal", 42L);
                };
                var writer = new CustomPropertyWriter<string>(store);
                var result = writer.Apply(writer.Preview(Plan(Row("a", "Second", "Code", "new"))));
                Assert.False(result.Completed);
                Assert.Equal((1, 1, 0), (result.AttemptedTabs, result.WrittenTabs, result.VerifiedTabs));
                Assert.Equal("ReadBackMismatch", Assert.Single(result.Diagnostics).Code);
            }
        }

        [Fact]
        public void StaleUnchangedTargetAlsoBlocksEarlierChanges()
        {
            var store = new FakeStore();
            var writer = new CustomPropertyWriter<string>(store);
            var preview = writer.Preview(Plan(Row("a", "Second", "Code", "new"), Row("b", "Second", "Code", "old")));
            Assert.Equal(1, preview.UnchangedTabs);
            store.Values["b"]["Second"].Reverse();
            Assert.False(writer.Apply(preview).Completed);
            Assert.Empty(store.Writes);
        }

        [Fact]
        public void RechecksImmediatelyBeforeEachWriteAndUsesFreshUserOnlyIndex()
        {
            var store = new FakeStore();
            var writer = new CustomPropertyWriter<string>(store);
            store.AfterWrite = () =>
            {
                if (store.Tabs["b"].Count != 4) return;
                store.Tabs["b"].Insert(3, new CustomPropertyTab(true, 2, "External", "tab_external"));
                store.Tabs["b"][4] = new CustomPropertyTab(true, 3, "Second", "tab_second");
            };
            var result = writer.Apply(writer.Preview(Plan(Row("a", "Second", "Code", "new"), Row("b", "Second", "Code", "new"))));
            Assert.True(result.Completed);
            Assert.Equal("b:Second:3", store.Writes[1]);
            store = new FakeStore();
            writer = new CustomPropertyWriter<string>(store);
            store.AfterWrite = () => store.Values["b"]["Second"][0] = new CustomPropertyValue("Code", "code_internal", "external");
            result = writer.Apply(writer.Preview(Plan(Row("a", "Second", "Code", "new"), Row("b", "Second", "Code", "new"))));
            Assert.False(result.Completed);
            Assert.Single(store.Writes);
            Assert.Equal("StaleSnapshot", Assert.Single(result.Diagnostics).Code);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void FinalReadDetectsSideEffectsOnOtherTargets(bool changed)
        {
            var store = new FakeStore();
            store.AfterWrite = () =>
            {
                if (store.Writes.Last() == "b:Second:2")
                    store.Values["a"]["Second"][0] = new CustomPropertyValue("Code", "code_internal", "side effect");
            };
            var writer = new CustomPropertyWriter<string>(store);
            var plan = Plan(Row("a", "Second", "Code", changed ? "new" : "old"), Row("b", "Second", "Code", "new"));
            var result = writer.Apply(writer.Preview(plan));
            Assert.False(result.Completed);
            Assert.Equal(1, result.VerifiedTabs);
            Assert.Equal("a", Assert.Single(result.Diagnostics).Key);
        }

        [Fact]
        public void FailedWriteCanInvalidateAnEarlierVerifiedTarget()
        {
            var store = new FakeStore { FailAfterWrite = "b:Second" };
            store.AfterWrite = () =>
            {
                if (store.Writes.Count == 2)
                    store.Values["a"]["Second"][0] = new CustomPropertyValue("Code", "code_internal", "side effect");
            };
            var writer = new CustomPropertyWriter<string>(store);
            var result = writer.Apply(writer.Preview(Plan(Row("a", "Second", "Code", "new"), Row("b", "Second", "Code", "new"))));
            Assert.False(result.Completed);
            Assert.Equal((2, 1, 0), (result.AttemptedTabs, result.WrittenTabs, result.VerifiedTabs));
            Assert.Contains(result.Diagnostics, d => d.Code == "ReadBackMismatch" && d.Key == "a");
        }

        [Fact]
        public void StaleDuringPreparationDoesNotCountAsAttempted()
        {
            var store = new FakeStore { StaleDuringPreparation = true };
            var writer = new CustomPropertyWriter<string>(store);
            var result = writer.Apply(writer.Preview(Plan(Row("a", "Second", "Code", "new"))));
            Assert.False(result.Completed);
            Assert.Equal("StaleSnapshot", Assert.Single(result.Diagnostics).Code);
            Assert.Equal(0, result.AttemptedTabs);
            Assert.Empty(store.Writes);
        }

        private static CustomPropertyRow Row(string key, string tab, string property, string value)
        { return new CustomPropertyRow(1, key, tab, property, value); }
        private static CustomPropertyBatchPlan<string> Plan(params CustomPropertyRow[] rows)
        { return CustomPropertyBatchPlanner.Plan(rows, new[] { "a", "b", "c" }, key => key); }

        private sealed class FakeStore : ICustomPropertyStore<string>
        {
            internal readonly Dictionary<string, List<CustomPropertyTab>> Tabs = new Dictionary<string, List<CustomPropertyTab>>();
            internal readonly Dictionary<string, Dictionary<string, List<CustomPropertyValue>>> Values =
                new Dictionary<string, Dictionary<string, List<CustomPropertyValue>>>();
            internal readonly List<string> Writes = new List<string>(), PropertyReads = new List<string>();
            internal string FailRead, FailWrite, FailAfterWrite, Mismatch;
            internal Action AfterWrite;
            internal FakeStore()
            {
                foreach (var key in new[] { "a", "b", "c" })
                {
                    Tabs[key] = new List<CustomPropertyTab>
                    {
                        new CustomPropertyTab(false, 0, "BuiltIn", "builtin"), new CustomPropertyTab(true, 1, "First", "tab_first"),
                        new CustomPropertyTab(false, 0, "OtherBuiltIn", "other_builtin"), new CustomPropertyTab(true, 2, "Second", "tab_second")
                    };
                    // Missing entries deliberately make reading unrelated tab properties fail.
                    Values[key] = new Dictionary<string, List<CustomPropertyValue>>
                    { ["Second"] = new List<CustomPropertyValue>
                        { new CustomPropertyValue("Code", "code_internal", "old"), new CustomPropertyValue("Typed", "typed_internal", 42) } };
                }
            }
            public IReadOnlyList<CustomPropertyTab> ReadTabs(string item) { return Tabs[item].ToArray(); }
            public IReadOnlyList<CustomPropertyValue> ReadProperties(string item, CustomPropertyTab tab)
            {
                PropertyReads.Add(item + ":" + tab.DisplayName);
                if (item + ":" + tab.DisplayName == FailRead) throw new InvalidOperationException();
                return Values[item][tab.DisplayName].ToArray();
            }
            internal bool StaleDuringPreparation;
            public Action PrepareWrite(string item, CustomPropertyTab tab, IReadOnlyList<CustomPropertyValue> before,
                IReadOnlyList<CustomPropertyValue> properties)
            {
                if (StaleDuringPreparation) throw new StalePropertySnapshotException();
                return () => SetUserDefined(item, tab, properties);
            }
            private void SetUserDefined(string item, CustomPropertyTab tab, IReadOnlyList<CustomPropertyValue> properties)
            {
                if (item + ":" + tab.DisplayName == FailWrite) throw new InvalidOperationException();
                if (tab.UserIndex == 0)
                    Tabs[item].Add(new CustomPropertyTab(true, Tabs[item].Count(t => t.UserDefined) + 1, tab.DisplayName, tab.InternalName));
                else Assert.Contains(Tabs[item], t => t.DisplayName == tab.DisplayName && t.UserIndex == tab.UserIndex && t.UserDefined);
                Writes.Add(item + ":" + tab.DisplayName + ":" + tab.UserIndex);
                Values[item][tab.DisplayName] = properties.ToList();
                if (item + ":" + tab.DisplayName == Mismatch)
                    Values[item][tab.DisplayName][0] = new CustomPropertyValue("Code", "code_internal", "wrong");
                AfterWrite?.Invoke();
                if (item + ":" + tab.DisplayName == FailAfterWrite) throw new InvalidOperationException();
            }
        }
    }
}
