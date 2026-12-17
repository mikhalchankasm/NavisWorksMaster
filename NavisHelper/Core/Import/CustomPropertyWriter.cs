using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Core.Import
{
    // Callers must serialize access on the host thread and keep the same document alive through preview/apply.
    internal interface ICustomPropertyStore<T>
    {
        IReadOnlyList<CustomPropertyTab> ReadTabs(T item); // Metadata only; never enumerate unrelated properties.
        IReadOnlyList<CustomPropertyValue> ReadProperties(T item, CustomPropertyTab tab);
        // Return the mutation for immediate invocation. Preparation must be read-only.
        Action PrepareWrite(T item, CustomPropertyTab tab, IReadOnlyList<CustomPropertyValue> before,
            IReadOnlyList<CustomPropertyValue> properties);
    }

    internal sealed class StalePropertySnapshotException : InvalidOperationException { }

    internal sealed class CustomPropertyTab
    {
        internal CustomPropertyTab(bool userDefined, int userIndex, string displayName, string internalName)
        { UserDefined = userDefined; UserIndex = userIndex; DisplayName = displayName; InternalName = internalName; }
        internal bool UserDefined { get; }
        internal int UserIndex { get; } // 1-based among user tabs only; zero creates a new tab.
        internal string DisplayName { get; }
        internal string InternalName { get; }
    }

    internal sealed class CustomPropertyValue
    {
        internal CustomPropertyValue(string displayName, string internalName, object value)
        { DisplayName = displayName; InternalName = internalName; Value = value; }
        internal string DisplayName { get; }
        internal string InternalName { get; }
        internal object Value { get; }
    }

    internal sealed class CustomPropertyWriteDiagnostic
    {
        internal CustomPropertyWriteDiagnostic(string code, string key, string tab, string property = null)
        { Code = code; Key = key; Tab = tab; Property = property; }
        internal string Code { get; } // Invariant identifiers, for callers to localize.
        internal string Key { get; }
        internal string Tab { get; }
        internal string Property { get; }
    }

    internal sealed class CustomPropertyPreview<T>
    {
        internal CustomPropertyPreview(object owner, bool applicable, IEnumerable<CustomPropertyTabWrite<T>> tabs,
            IEnumerable<CustomPropertyWriteDiagnostic> diagnostics)
        {
            Owner = owner; Tabs = tabs.ToList().AsReadOnly(); Diagnostics = diagnostics.ToList().AsReadOnly();
            CanApply = applicable && Diagnostics.Count == 0;
        }
        internal object Owner { get; }
        internal IReadOnlyList<CustomPropertyTabWrite<T>> Tabs { get; }
        internal IReadOnlyList<CustomPropertyWriteDiagnostic> Diagnostics { get; }
        internal bool CanApply { get; }
        // Counts describe complete tab operations, including all assignments merged into each tab.
        internal int CreatedTabs { get { return Tabs.Count(t => t.Before == null); } }
        internal int UpdatedTabs { get { return Tabs.Count(t => t.Before != null && t.Changed); } }
        internal int UnchangedTabs { get { return Tabs.Count(t => !t.Changed); } }
    }

    internal sealed class CustomPropertyApplyResult
    {
        internal bool Completed { get; set; }
        internal int AttemptedTabs { get; set; } // A throwing COM call may still have mutated the model.
        internal int WrittenTabs { get; set; } // Calls that returned; no rollback is assumed.
        internal int VerifiedTabs { get; set; }
        internal IReadOnlyList<CustomPropertyWriteDiagnostic> Diagnostics { get; set; }
    }

    internal sealed class CustomPropertyTabWrite<T>
    {
        internal CustomPropertyTabWrite(T item, string key, CustomPropertyTab tab,
            IReadOnlyList<CustomPropertyValue> before, IEnumerable<CustomPropertyValue> after)
        { Item = item; Key = key; Tab = tab; Before = before; After = after.ToList().AsReadOnly(); }
        internal T Item { get; }
        internal string Key { get; }
        internal CustomPropertyTab Tab { get; }
        internal IReadOnlyList<CustomPropertyValue> Before { get; }
        internal IReadOnlyList<CustomPropertyValue> After { get; }
        internal bool Changed { get { return Before == null || !CustomPropertyWriter<T>.SameValues(Before, After); } }
    }

    internal sealed class CustomPropertyWriter<T>
    {
        private readonly ICustomPropertyStore<T> store;
        internal CustomPropertyWriter(ICustomPropertyStore<T> store)
        { this.store = store ?? throw new ArgumentNullException(nameof(store)); }

        internal CustomPropertyPreview<T> Preview(CustomPropertyBatchPlan<T> plan)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var diagnostics = new List<CustomPropertyWriteDiagnostic>();
            var writes = new List<CustomPropertyTabWrite<T>>();
            foreach (var diagnostic in plan.Diagnostics)
                diagnostics.Add(new CustomPropertyWriteDiagnostic("Plan" + diagnostic.Kind, diagnostic.Key, diagnostic.Tab, diagnostic.Property));
            if (!plan.CanApply)
                return new CustomPropertyPreview<T>(this, false, writes, diagnostics);
            foreach (var item in plan.Items)
            foreach (var group in item.Tabs.GroupBy(t => t.Tab, StringComparer.OrdinalIgnoreCase))
            {
                var request = group.First();
                string property = null;
                try
                {
                    Require(Name(item.Key) && Name(request.Tab), "InvalidText");
                    Require(!group.Skip(1).Any(), "AmbiguousTarget");
                    var tab = ReadTarget(item.Item, request.Tab);
                    var before = tab == null ? null : ReadValues(item.Item, tab);
                    var after = before == null ? new List<CustomPropertyValue>() : before.ToList();
                    var positions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < after.Count; i++)
                    {
                        positions[after[i].DisplayName] = i;
                        positions[after[i].InternalName] = i;
                    }
                    var requested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var assignment in request.Properties)
                    {
                        property = assignment.Property;
                        Require(Name(property) && Text(assignment.Value), "InvalidText");
                        Require(requested.Add(property), "AmbiguousTarget");
                        if (!positions.TryGetValue(property, out var index))
                        {
                            var internalName = AsciiName(property);
                            Require(!positions.ContainsKey(internalName), "AmbiguousTarget");
                            positions[property] = after.Count;
                            positions[internalName] = after.Count;
                            after.Add(new CustomPropertyValue(property, internalName, assignment.Value));
                        }
                        else
                        {
                            var old = after[index];
                            Require(old.DisplayName == property, "AmbiguousTarget");
                            Require(old.Value is string, "UnsafeValue");
                            after[index] = new CustomPropertyValue(old.DisplayName, old.InternalName, assignment.Value);
                        }
                    }
                    writes.Add(new CustomPropertyTabWrite<T>(item.Item, item.Key,
                        tab ?? new CustomPropertyTab(true, 0, request.Tab, request.Tab), before, after));
                }
                catch (Exception ex)
                {
                    diagnostics.Add(new CustomPropertyWriteDiagnostic(Code(ex, "ReadFailed"), item.Key, request.Tab, property));
                }
            }
            return new CustomPropertyPreview<T>(this, plan.CanApply, writes, diagnostics);
        }

        internal CustomPropertyApplyResult Apply(CustomPropertyPreview<T> preview)
        {
            if (preview == null) throw new ArgumentNullException(nameof(preview));
            if (!ReferenceEquals(preview.Owner, this)) throw new ArgumentException(nameof(preview));
            var diagnostics = preview.Diagnostics.ToList();
            var result = new CustomPropertyApplyResult();
            if (preview.CanApply)
            {
                // Revalidate ALL snapshots before the first write, including unchanged targets.
                foreach (var write in preview.Tabs)
                {
                    try { CheckBefore(write); }
                    catch (Exception) { diagnostics.Add(Issue("StaleSnapshot", write)); }
                }
                var verified = new List<CustomPropertyTabWrite<T>>();
                foreach (var write in preview.Tabs.Where(t => t.Changed))
                {
                    if (diagnostics.Count != 0) break;
                    CustomPropertyTab current;
                    try { current = CheckBefore(write); } // Resolve indices again after previous writes.
                    catch (Exception) { diagnostics.Add(Issue("StaleSnapshot", write)); break; }
                    Action commit;
                    try { commit = store.PrepareWrite(write.Item, current ?? write.Tab, write.Before, write.After); }
                    catch (StalePropertySnapshotException) { diagnostics.Add(Issue("StaleSnapshot", write)); break; }
                    catch (Exception) { diagnostics.Add(Issue("PrepareFailed", write)); break; }
                    result.AttemptedTabs++;
                    try { commit(); result.WrittenTabs++; }
                    catch (Exception) { diagnostics.Add(Issue("WriteFailed", write)); break; }
                    if (!MatchesAfter(write)) { diagnostics.Add(Issue("ReadBackMismatch", write)); break; }
                    verified.Add(write);
                    result.VerifiedTabs++;
                }
                // A later native edit can affect a previously verified or unchanged target.
                if (result.AttemptedTabs != 0)
                {
                    // A failed commit can also invalidate earlier edits. Do not check unattempted changes.
                    var targets = diagnostics.Count == 0 ? preview.Tabs : (IReadOnlyList<CustomPropertyTabWrite<T>>)verified;
                    foreach (var write in targets)
                    {
                        if (MatchesAfter(write)) continue;
                        diagnostics.Add(Issue("ReadBackMismatch", write));
                        if (write.Changed) result.VerifiedTabs--;
                    }
                }
                result.Completed = diagnostics.Count == 0;
            }
            result.Diagnostics = diagnostics.AsReadOnly();
            return result;
        }

        private bool MatchesAfter(CustomPropertyTabWrite<T> write)
        {
            try
            {
                var actual = ReadTarget(write.Item, write.Tab.DisplayName);
                return SameTab(actual, write.Tab) && SameValues(ReadValues(write.Item, actual), write.After);
            }
            catch (Exception) { return false; }
        }

        private CustomPropertyTab CheckBefore(CustomPropertyTabWrite<T> write)
        {
            var current = ReadTarget(write.Item, write.Tab.DisplayName);
            Require(write.Before == null ? current == null
                : SameTab(current, write.Tab) && SameValues(ReadValues(write.Item, current), write.Before), "StaleSnapshot");
            return current;
        }

        private CustomPropertyTab ReadTarget(T item, string name)
        {
            var tabs = store.ReadTabs(item);
            Require(tabs.All(t => Text(t.DisplayName) && Text(t.InternalName)), "InvalidText");
            var matches = tabs.Where(t => Alias(t.DisplayName, name) || Alias(t.InternalName, name)).ToList();
            Require(matches.Count <= 1 && (matches.Count == 0 || matches[0].DisplayName == name), "AmbiguousTarget");
            if (matches.Count == 0) return null;
            var tab = matches[0];
            Require(tab.UserDefined, "BuiltInTarget");
            Require(Name(tab.DisplayName) && Name(tab.InternalName) && tab.UserIndex > 0, "InvalidText");
            Require(tabs.Count(t => Alias(t.DisplayName, tab.InternalName) || Alias(t.InternalName, tab.InternalName)) == 1,
                "AmbiguousTarget");
            return tab;
        }

        private IReadOnlyList<CustomPropertyValue> ReadValues(T item, CustomPropertyTab tab)
        {
            var values = store.ReadProperties(item, tab).ToList();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var value in values)
            {
                Require(Name(value.DisplayName) && Name(value.InternalName), "InvalidText");
                Require(SafeValue(value.Value), "UnsafeValue");
                Require(!(value.Value is string) || Text((string)value.Value), "InvalidText");
                Require(names.Add(value.DisplayName), "AmbiguousTarget");
                if (!Alias(value.DisplayName, value.InternalName))
                    Require(names.Add(value.InternalName), "AmbiguousTarget");
            }
            return values.AsReadOnly();
        }

        // InwOaProperty.name accepts ASCII only. The localized label stays in UserName.
        internal static string AsciiName(string name)
        {
            if (name.All(c => c <= 127)) return name;
            using (var hash = System.Security.Cryptography.SHA256.Create())
                return "NH_" + BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(name))).Replace("-", "");
        }

        private static bool SafeValue(object value)
        {
            // Only immutable, directly marshalable scalar variants. No formatting, coercion, arrays or COM objects.
            if (value is DateTime)
            {
                var date = (DateTime)value;
                try { return date.Kind == DateTimeKind.Unspecified && DateTime.FromOADate(date.ToOADate()).Ticks == date.Ticks; }
                catch (ArgumentException) { return false; }
                catch (OverflowException) { return false; }
            }
            return value is string || value is bool || value is byte || value is sbyte || value is short || value is ushort
                || value is int || value is uint || value is long || value is ulong || value is float || value is double
                || value is decimal;
        }

        internal static bool SameValues(IReadOnlyList<CustomPropertyValue> left, IReadOnlyList<CustomPropertyValue> right)
        {
            return left.Count == right.Count && left.Select((p, i) => p.DisplayName == right[i].DisplayName
                && p.InternalName == right[i].InternalName && p.Value?.GetType() == right[i].Value?.GetType()
                && Equals(p.Value, right[i].Value)).All(equal => equal);
        }

        private static bool SameTab(CustomPropertyTab left, CustomPropertyTab right)
        { return left != null && left.UserDefined == right.UserDefined && left.DisplayName == right.DisplayName && left.InternalName == right.InternalName; }
        private static bool Text(string value) { return value != null && value.IndexOf('\0') < 0; }
        private static bool Name(string value) { return Text(value) && !string.IsNullOrWhiteSpace(value); }
        private static bool Alias(string left, string right) { return string.Equals(left, right, StringComparison.OrdinalIgnoreCase); }
        private static CustomPropertyWriteDiagnostic Issue(string code, CustomPropertyTabWrite<T> write)
        { return new CustomPropertyWriteDiagnostic(code, write.Key, write.Tab.DisplayName); }
        private static string Code(Exception ex, string fallback) { return (ex as Conflict)?.Code ?? fallback; }
        private static void Require(bool condition, string code) { if (!condition) throw new Conflict(code); }
        private sealed class Conflict : Exception
        { internal Conflict(string code) { Code = code; } internal string Code { get; } }
    }
}
