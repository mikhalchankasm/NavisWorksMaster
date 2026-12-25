using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace NavisHelper.Agent.Contracts
{
    public sealed class QuantificationRequest
    {
        public long AfterRowId { get; set; }
        public int Limit { get; set; } = 50;
        public string NameContains { get; set; }
        public string Wbs { get; set; }
        public long? RowId { get; set; }
        public bool IncludeVariables { get; set; }
    }

    public sealed class QuantificationResponse
    {
        public bool Available { get; set; }
        public string Reason { get; set; }
        public int TotalItemCount { get; set; }
        public int MatchedItemCount { get; set; }
        public int ReturnedItemCount { get; set; }
        public bool HasMore { get; set; }
        public long? NextAfterRowId { get; set; }
        public List<QuantificationItem> Items { get; set; } = new List<QuantificationItem>();
    }

    public sealed class QuantificationItem
    {
        public long RowId { get; set; }
        public long? ParentId { get; set; }
        public string Wbs { get; set; }
        public string Name { get; set; }
        public List<QuantificationVariable> Variables { get; set; }
    }

    public sealed class QuantificationVariable
    {
        public string Name { get; set; }
        public string DisplayName { get; set; }
        public string Value { get; set; }
        public string ActiveUnits { get; set; }
    }

    /// <summary>
    /// Reads public SDK metadata without loading SDK assemblies or owning the connection.
    /// Counts cover the entire workbook and all filter matches, independently of AfterRowId.
    /// NameContains uses ordinal ignore-case; Wbs uses ordinal equality (null or empty disables it).
    /// Missing capability returns unavailable; invalid data, limits and cancellation throw.
    /// No result escapes until the single ordered scan and requested variables are verified.
    /// </summary>
    public static class QuantificationWorkbook
    {
        internal const int MaximumItems = 100000;
        internal const int MaximumVariablesPerItem = 256;
        internal const int MaximumStringCharacters = 16384;
        internal const int MaximumTextCharacters = 4 * 1024 * 1024;
        internal const int MaximumPageBytes = 1024 * 1024 - 1;

        public static QuantificationResponse List(object document, QuantificationRequest request)
        {
            CheckDeadline();
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.AfterRowId < 0 || request.RowId <= 0 || request.Limit < 1 || request.Limit > 100)
                throw new ArgumentOutOfRangeException(nameof(request));
            if (request.NameContains?.Length > MaximumStringCharacters || request.Wbs?.Length > MaximumStringCharacters)
                throw new ArgumentException("Quantification filter exceeds the string limit.", nameof(request));
            try
            {
                var takeoff = Get(document, "Takeoff");
                var initialized = Get(takeoff, "HasDatabaseInitialized");
                if (!(initialized is bool)) throw new NotSupportedException();
                if (!(bool)initialized)
                    return new QuantificationResponse { Reason = "Quantification workbook is not initialized." };
                var items = Get(takeoff, "Items");
                var table = Identifier(Get(items, "DbTableName"));
                var columns = new string[4];
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var members = new[] { "RowId", "Parent", "WBS", "Name" };
                for (var i = 0; i < members.Length; i++)
                {
                    columns[i] = Identifier(Get(Get(items, members[i]), "Name"));
                    if (!names.Add(columns[i])) throw new InvalidDataException("Duplicate SDK column identifier.");
                }
                var connection = Get(Get(takeoff, "Database"), "Value") as DbConnection;
                if (connection == null || connection.State != ConnectionState.Open) throw new NotSupportedException();
                var response = new QuantificationResponse();
                var characters = 0;
                long pageBytes = 2048;
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT " + string.Join(", ", columns) + " FROM " + table + " ORDER BY " + columns[0];
                    var deadline = HostRequestDeadline.Current;
                    CheckDeadline();
                    if (deadline != null)
                        command.CommandTimeout = (int)Math.Max(1, Math.Min(30, Math.Ceiling(deadline.Remaining / 1000.0)));
                    using (var reader = command.ExecuteReader(CommandBehavior.SingleResult))
                    {
                        long previous = 0;
                        while (true)
                        {
                            CheckDeadline();
                            var next = reader.Read();
                            CheckDeadline();
                            if (!next) break;
                            if (++response.TotalItemCount > MaximumItems) throw new InvalidDataException("Quantification item limit exceeded.");
                            var id = Integer(reader.GetValue(0));
                            if (id <= previous) throw new InvalidDataException("Quantification row IDs are not strictly increasing.");
                            previous = id;
                            var parent = reader.GetValue(1);
                            var parentId = parent == null || parent == DBNull.Value ? (long?)null : Integer(parent);
                            var wbs = Text(reader.GetValue(2), ref characters);
                            var name = Text(reader.GetValue(3), ref characters);
                            if ((request.RowId.HasValue && request.RowId.Value != id)
                                || (!string.IsNullOrEmpty(request.Wbs) && !string.Equals(request.Wbs, wbs, StringComparison.Ordinal))
                                || (!string.IsNullOrEmpty(request.NameContains)
                                    && (name == null || name.IndexOf(request.NameContains, StringComparison.OrdinalIgnoreCase) < 0)))
                                continue;
                            response.MatchedItemCount++;
                            if (id <= request.AfterRowId) continue;
                            if (response.Items.Count == request.Limit) { response.HasMore = true; continue; }
                            response.Items.Add(new QuantificationItem { RowId = id, ParentId = parentId, Wbs = wbs, Name = name });
                        }
                    }
                }
                // Close the SELECT reader before the SDK issues any variable reads on the same connection.
                // Workbook scan and variable text have independent budgets. A deferred row must not consume the scan budget.
                var variableCharacters = 0;
                for (var i = 0; i < response.Items.Count; i++)
                {
                    var row = response.Items[i];
                    var rowBytes = 256 + TextBytes(row.Wbs) + TextBytes(row.Name);
                    if (request.IncludeVariables && pageBytes + rowBytes <= MaximumPageBytes)
                        row.Variables = Variables(items, row.RowId, ref variableCharacters, ref rowBytes, MaximumPageBytes - pageBytes);
                    if (pageBytes + rowBytes > MaximumPageBytes)
                    {
                        if (i == 0) throw new InvalidDataException("Quantification item exceeds the page byte limit.");
                        response.Items.RemoveRange(i, response.Items.Count - i);
                        response.HasMore = true;
                        break;
                    }
                    pageBytes += rowBytes;
                }
                response.ReturnedItemCount = response.Items.Count;
                if (response.HasMore) response.NextAfterRowId = response.Items[response.Items.Count - 1].RowId;
                CheckDeadline();
                response.Available = true;
                return response;
            }
            catch (Exception ex) when (Unavailable(ex))
            {
                CheckDeadline();
                return new QuantificationResponse { Reason = "Quantification unavailable or unsupported: " + ex.GetType().Name };
            }
        }

        private static List<QuantificationVariable> Variables(object items, long id, ref int characters, ref long bytes, long remaining)
        {
            var source = Call(items, "SelectVariables", new[] { typeof(long) }, new object[] { id });
            var sequence = source as IEnumerable;
            if (sequence == null || source is string) throw new NotSupportedException();
            var result = new List<QuantificationVariable>();
            foreach (var variable in sequence)
            {
                CheckDeadline();
                if (result.Count == MaximumVariablesPerItem) throw new InvalidDataException("Quantification variable limit exceeded.");
                if (variable == null) throw new InvalidDataException("Quantification variable is null.");
                var definition = Get(variable, "Definition") ?? throw new InvalidDataException("Missing Quantification variable definition.");
                var units = Get(variable, "ActiveUnits");
                if (units != null && !units.GetType().IsEnum) throw new NotSupportedException();
                var value = new QuantificationVariable
                {
                    Name = Text(Get(definition, "Name"), ref characters),
                    DisplayName = Text(Get(definition, "DisplayName"), ref characters),
                    Value = Text(Call(variable, "ValueToDisplayString", Type.EmptyTypes, null), ref characters),
                    ActiveUnits = Text(units?.ToString(), ref characters)
                };
                bytes += 128 + TextBytes(value.Name) + TextBytes(value.DisplayName) + TextBytes(value.Value) + TextBytes(value.ActiveUnits);
                if (bytes > remaining) break; // Caller defers this whole row or rejects it on an empty page.
                result.Add(value);
            }
            CheckDeadline();
            return result;
        }

        private static string Identifier(object value)
        {
            var name = value as string;
            if (string.IsNullOrEmpty(name) || name.Length > 128) throw new InvalidDataException("Invalid SDK SQL identifier.");
            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];
                if (!(c == '_' || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (i > 0 && c >= '0' && c <= '9')))
                    throw new InvalidDataException("Unsafe SDK SQL identifier.");
            }
            return "[" + name + "]";
        }

        private static long Integer(object value)
        {
            if (!(value is long || value is int || value is short || value is byte || value is sbyte || value is ushort || value is uint))
                throw new InvalidDataException("Quantification ID is not an integer.");
            return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        private static string Text(object value, ref int characters)
        {
            CheckDeadline();
            if (value == null || value == DBNull.Value) return null;
            var text = value as string;
            if (text == null) throw new InvalidDataException("Quantification value is not a string.");
            if (text.Length > MaximumStringCharacters || text.Length > MaximumTextCharacters - characters)
                throw new InvalidDataException("Quantification text limit exceeded.");
            characters += text.Length;
            return text;
        }

        // Conservative compact JSON budget, including escaped UTF-16 code units.
        private static long TextBytes(string text) { return text == null ? 4 : 2 + 6L * text.Length; }
        private static object Get(object target, string name)
        {
            CheckDeadline();
            if (target == null) throw new NotSupportedException();
            var property = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (property == null || property.GetGetMethod(false) == null || property.GetIndexParameters().Length != 0)
                throw new NotSupportedException();
            return Invoke(() => property.GetValue(target, null));
        }

        private static object Call(object target, string name, Type[] types, object[] arguments)
        {
            CheckDeadline();
            if (target == null) throw new NotSupportedException();
            var method = target.GetType().GetMethod(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.ExactBinding, null, types, null);
            if (method == null || method.ContainsGenericParameters || method.ReturnType == typeof(void)
                || (name == "ValueToDisplayString" && method.ReturnType != typeof(string))) throw new NotSupportedException();
            var parameters = method.GetParameters();
            for (var i = 0; i < types.Length; i++)
                if (parameters[i].ParameterType != types[i]) throw new NotSupportedException();
            return Invoke(() => method.Invoke(target, arguments));
        }

        private static object Invoke(Func<object> read)
        {
            try { var value = read(); CheckDeadline(); return value; }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        private static bool Unavailable(Exception ex)
        {
            if (ex is TypeInitializationException && ex.InnerException != null) return Unavailable(ex.InnerException);
            return ex is AmbiguousMatchException || ex is NotSupportedException || ex is MissingMemberException || ex is TypeLoadException
                || ex is FileNotFoundException || ex is FileLoadException || ex is DllNotFoundException || ex is BadImageFormatException;
        }

        private static void CheckDeadline()
        {
            if (HostRequestDeadline.Current?.ShouldStop == true) throw new OperationCanceledException();
        }
    }
}
