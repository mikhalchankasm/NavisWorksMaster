using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace NavisHelper.Agent.Contracts
{
    public sealed class TimelinerTaskInfo
    {
        public string IndexPath { get; set; }
        public string ParentIndexPath { get; set; }
        public string Name { get; set; }
        public string DisplayId { get; set; }
        public string SynchronizationId { get; set; }
        public string TaskType { get; set; }
        public string Status { get; set; }
        public string PlannedStart { get; set; }
        public string PlannedEnd { get; set; }
        public string ActualStart { get; set; }
        public string ActualEnd { get; set; }
        public int Depth { get; set; }
        public bool Enabled { get; set; }
        public double? ProgressPercent { get; set; }
        public double? TotalCost { get; set; }
    }

    public sealed class TimelinerSnapshot
    {
        public bool Available { get; set; }
        public string Reason { get; set; }
        public List<TimelinerTaskInfo> Tasks { get; set; } = new List<TimelinerTaskInfo>();
    }

    /// <summary>
    /// Reads only public instance properties on supplied objects; never loads an SDK assembly.
    /// Capability/dependency failures return unavailable. Malformed trees, resource limits,
    /// cancellation and unexpected SDK failures throw, so no partial snapshot can escape.
    /// </summary>
    public static class TimelinerReader
    {
        internal const int MaximumDepth = 128;
        internal const int MaximumTaskCount = 100000;
        internal const int MaximumTextCharacters = 4 * 1024 * 1024;

        public static TimelinerSnapshot Read(object document)
        {
            CheckDeadline();
            try
            {
                if (document == null) throw new NotSupportedException("No active document.");
                var timeliner = Get(document, "Timeliner");
                var tasks = Get(timeliner, "Tasks");
                var snapshot = new TimelinerSnapshot();
                var ancestors = new HashSet<object>(ReferenceComparer.Instance);
                var textCharacters = 0;
                Visit(tasks, null, 0, snapshot.Tasks, ancestors, ref textCharacters);
                CheckDeadline();
                snapshot.Available = true;
                return snapshot;
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                CheckDeadline();
                // Loader messages may be large and may disclose local installation paths.
                return new TimelinerSnapshot { Reason = "TimeLiner unavailable or unsupported: " + ex.GetType().Name };
            }
        }

        private static void Visit(object source, string parent, int depth, List<TimelinerTaskInfo> rows,
            HashSet<object> ancestors, ref int textCharacters)
        {
            CheckDeadline();
            var sequence = source as IEnumerable;
            if (sequence == null || source is string)
                throw new NotSupportedException("Timeliner task collection is unavailable or unsupported.");
            var iterator = sequence.GetEnumerator();
            if (iterator == null) throw new InvalidDataException("Timeliner collection returned no enumerator.");
            Exception readFailure = null;
            try
            {
                var index = 0;
                while (true)
                {
                    CheckDeadline();
                    var hasNext = iterator.MoveNext();
                    CheckDeadline();
                    if (!hasNext) break;
                    if (depth > MaximumDepth || rows.Count >= MaximumTaskCount)
                        throw new InvalidDataException("Timeliner depth or task count limit exceeded.");
                    var task = iterator.Current;
                    CheckDeadline();
                    if (task == null) throw new InvalidDataException("Timeliner collection contains a null task.");
                    if (!ancestors.Add(task)) throw new InvalidDataException("Timeliner tree contains a cycle.");
                    try
                    {
                        var path = index.ToString(CultureInfo.InvariantCulture);
                        if (parent != null) path = parent + "/" + path;
                        var row = new TimelinerTaskInfo
                        {
                            IndexPath = Text(path, ref textCharacters),
                            ParentIndexPath = Text(parent, ref textCharacters),
                            Depth = depth,
                            Name = Text(Get(task, "DisplayName"), ref textCharacters),
                            DisplayId = Text(Get(task, "DisplayId"), ref textCharacters),
                            SynchronizationId = Text(Get(task, "SynchronizationId"), ref textCharacters, allowGuid: true),
                            TaskType = Text(Get(task, "SimulationTaskTypeName"), ref textCharacters),
                            Status = Text(Get(task, "TaskStatus"), ref textCharacters, allowEnum: true),
                            Enabled = Enabled(Get(task, "IsEnabled")),
                            PlannedStart = Date(Get(task, "PlannedStartDate"), ref textCharacters),
                            PlannedEnd = Date(Get(task, "PlannedEndDate"), ref textCharacters),
                            ActualStart = Date(Get(task, "ActualStartDate"), ref textCharacters),
                            ActualEnd = Date(Get(task, "ActualEndDate"), ref textCharacters),
                            ProgressPercent = Number(Get(task, "ProgressPercent")),
                            TotalCost = Number(Get(task, "TotalCost"))
                        };
                        rows.Add(row);
                        Visit(Get(task, "Children"), path, depth + 1, rows, ancestors, ref textCharacters);
                    }
                    finally { ancestors.Remove(task); }
                    index++;
                }
            }
            catch (Exception ex) { readFailure = ex; throw; }
            finally
            {
                try { (iterator as IDisposable)?.Dispose(); }
                // Cleanup must not turn a failed/cancelled read into mere unavailability.
                catch (Exception) when (readFailure != null && !IsUnavailable(readFailure)) { }
            }
            CheckDeadline();
        }

        private static object Get(object target, string name)
        {
            CheckDeadline();
            if (target == null) throw new NotSupportedException("Timeliner part is unavailable: " + name + ".");
            var property = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (property == null || property.GetGetMethod(false) == null || property.GetIndexParameters().Length != 0)
                throw new NotSupportedException("Timeliner public property is unsupported: " + name + ".");
            try
            {
                var value = property.GetValue(target, null);
                CheckDeadline();
                return value;
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        private static string Text(object value, ref int characters, bool allowEnum = false, bool allowGuid = false)
        {
            if (value == null) return null;
            var text = value as string;
            if (text == null && ((allowEnum && value.GetType().IsEnum) || (allowGuid && value is Guid)))
                text = value.ToString();
            if (text == null) throw new NotSupportedException("Timeliner text property has an unsupported type.");
            if (text.Length > MaximumTextCharacters - characters)
                throw new InvalidDataException("Timeliner total text limit exceeded.");
            characters += text.Length;
            return text;
        }

        private static string Date(object value, ref int characters)
        {
            if (value == null) return null;
            if (value is DateTime date) return Text(date.ToString("o", CultureInfo.InvariantCulture), ref characters);
            if (value is DateTimeOffset offset) return Text(offset.ToString("o", CultureInfo.InvariantCulture), ref characters);
            throw new NotSupportedException("Timeliner date property has an unsupported type.");
        }

        private static bool Enabled(object value)
        {
            if (value is bool enabled) return enabled;
            throw new NotSupportedException("Timeliner IsEnabled property has an unsupported type.");
        }

        private static double? Number(object value)
        {
            if (value == null) return null;
            if (!(value is double || value is float || value is decimal || value is byte || value is sbyte
                || value is short || value is ushort || value is int || value is uint || value is long || value is ulong))
                throw new NotSupportedException("Timeliner numeric property has an unsupported type.");
            var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (double.IsNaN(number) || double.IsInfinity(number))
                throw new InvalidDataException("Timeliner numeric property is not finite.");
            return number;
        }

        private static bool IsUnavailable(Exception ex)
        {
            if (ex is TypeInitializationException && ex.InnerException != null)
                return IsUnavailable(ex.InnerException);
            if (ex is ReflectionTypeLoadException failure)
            {
                foreach (var cause in failure.LoaderExceptions)
                    if (cause != null && !IsUnavailable(cause)) return false;
                return true;
            }
            return ex is NotSupportedException || ex is MissingMemberException || ex is TypeLoadException
                || ex is FileNotFoundException || ex is FileLoadException
                || ex is DllNotFoundException || ex is BadImageFormatException || ex is AmbiguousMatchException;
        }

        private static void CheckDeadline()
        {
            if (HostRequestDeadline.Current?.ShouldStop == true) throw new OperationCanceledException();
        }

        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            internal static readonly ReferenceComparer Instance = new ReferenceComparer();
            public new bool Equals(object x, object y) { return ReferenceEquals(x, y); }
            public int GetHashCode(object value) { return RuntimeHelpers.GetHashCode(value); }
        }
    }
}
