using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public sealed class SimilarSelectionException : Exception
    {
        public string ErrorCode { get; }
        public SimilarSelectionException(string code, string message) : base(message) { ErrorCode = code; }
    }

    public static class SimilarSelectionRules
    {
        public const int MaxSeeds = 256;
        public const int MaxCandidates = 50000;
        public const int MaxDurationMs = 10000;

        public static bool IsSimilarMode(string mode) => mode == SelectItemsModes.Instances ||
            mode == SelectItemsModes.SameName || mode == SelectItemsModes.SameType;

        public static SelectItemsResponse Apply<T>(SelectItemsRequest request, IEnumerable<T> selection,
            Func<T, IEnumerable<T>> instances, Func<T, string> value, Func<string, IEnumerable<T>> search,
            Action<IReadOnlyList<T>> replace, Func<int> count) where T : class
        {
            var error = SelectItemsRules.DescribeError(request, out var mode);
            if (error != null || !IsSimilarMode(mode))
                throw new SimilarSelectionException(ErrorCodes.SchemaViolation, error ?? "Expected a similar selection mode.");
            using (HostRequestDeadline.BeginWithCap(MaxDurationMs))
            {
                Check();
                var seeds = new List<T>();
                foreach (var seed in selection)
                {
                    Check();
                    if (seed == null)
                        throw new SimilarSelectionException(ErrorCodes.SchemaViolation, "Selection contains an invalid item.");
                    if (seeds.Count == MaxSeeds)
                        throw new SimilarSelectionException(ErrorCodes.TooHeavy, "Selection exceeds 256 seed items.");
                    seeds.Add(seed);
                }
                Check();
                if (seeds.Count == 0)
                    throw new SimilarSelectionException(ErrorCodes.NoSelection, "Select at least one item first.");
                var found = new List<T>();
                var seen = new HashSet<T>(); // ModelItem equality is native identity.
                var keys = new HashSet<string>(StringComparer.Ordinal);
                int visited = 0;
                foreach (var seed in seeds)
                {
                    Check();
                    IEnumerable<T> candidates;
                    if (mode == SelectItemsModes.Instances)
                        candidates = instances(seed);
                    else
                    {
                        var key = value(seed);
                        Check();
                        if (string.IsNullOrWhiteSpace(key))
                            throw new SimilarSelectionException(ErrorCodes.SchemaViolation, "Selected item has no native Name or Type value.");
                        if (!keys.Add(key)) continue;
                        Check();
                        candidates = search(key);
                    }
                    using (var iterator = candidates.GetEnumerator())
                    {
                        while (true)
                        {
                            Check();
                            if (!iterator.MoveNext()) break;
                            Check();
                            if (++visited > MaxCandidates)
                                throw new SimilarSelectionException(ErrorCodes.TooHeavy, "Expansion exceeds 50000 candidate items.");
                            if (iterator.Current != null && seen.Add(iterator.Current)) found.Add(iterator.Current);
                        }
                    }
                }
                Check();
                replace(found);
                var total = count();
                return new SelectItemsResponse { Mode = mode, SelectedItemCount = total, TotalSelectedItemCount = total };
            }
        }

        private static void Check()
        {
            if (HostRequestDeadline.Current?.ShouldStop == true) throw new OperationCanceledException();
        }
    }
}
