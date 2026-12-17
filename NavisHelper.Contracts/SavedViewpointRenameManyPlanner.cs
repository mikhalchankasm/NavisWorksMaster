using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class SavedViewpointRenameManyException : Exception
    {
        public string Code { get; }

        public SavedViewpointRenameManyException(string code, string message) : base(message)
        {
            Code = code;
        }
    }

    // SDK-independent preflight and recovery; the host supplies native edits and verification.
    public sealed class SavedViewpointRenameManyPlanner
    {
        public sealed class Entry
        {
            public int SourceIndex { get; internal set; }
            public string OldName { get; internal set; }
            public SavedViewpointsManageItemResponse Result { get; internal set; }
            public bool WouldChange => !string.Equals(OldName, Result.NewName, StringComparison.Ordinal);
        }

        public IReadOnlyList<Entry> Entries { get; private set; }

        public static SavedViewpointRenameManyPlanner Build(
            IList<SavedViewpointItemInfo> source, IList<SavedViewpointsManageTarget> targets)
        {
            if (targets == null || targets.Count < 1 || targets.Count > 5000)
                Fail(ErrorCodes.SchemaViolation, "rename_many requires 1..5000 items.");

            var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var paths = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            var names = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < source.Count; i++)
            {
                ids.Add(source[i].ItemId, i);
                Add(paths, source[i].Path, i);
                Add(names, source[i].Name, i);
            }

            var entries = new List<Entry>();
            var selected = new Dictionary<int, string>();
            foreach (var target in targets)
            {
                if (target == null || target.Occurrence.HasValue)
                    Fail(ErrorCodes.SchemaViolation, "rename_many items must be non-null and cannot use occurrence; use itemId for duplicates.");
                if (string.IsNullOrWhiteSpace(target.NewName) || target.NewName.Any(char.IsControl))
                    Fail(ErrorCodes.SchemaViolation, "Each newName must be nonblank and contain no control characters.");

                int index;
                if (target.ItemId != null)
                {
                    if (!ids.TryGetValue(target.ItemId.Trim(), out index))
                        Fail(ErrorCodes.SavedViewpointNotFound, "Unknown itemId: " + target.ItemId);
                    if (target.PathOrName != null &&
                        !Same(source[index].Path, target.PathOrName) && !Same(source[index].Name, target.PathOrName))
                        Fail(ErrorCodes.SchemaViolation, "itemId/pathOrName mismatch: " + target.ItemId);
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(target.PathOrName))
                        Fail(ErrorCodes.SchemaViolation, "Each item requires itemId or pathOrName.");
                    List<int> matches;
                    if (!paths.TryGetValue(target.PathOrName, out matches) && !names.TryGetValue(target.PathOrName, out matches))
                        Fail(ErrorCodes.SavedViewpointNotFound, "Saved viewpoint was not found: " + target.PathOrName);
                    if (matches.Count != 1)
                        Fail(ErrorCodes.SavedItemAmbiguous, "Ambiguous pathOrName; use itemId: " + target.PathOrName);
                    index = matches[0];
                }

                var item = source[index];
                if (item.Type != "SavedViewpoint" || item.ChildCount != 0)
                    Fail(ErrorCodes.SchemaViolation, "rename_many accepts only leaf saved viewpoints: " + item.Path);
                if (selected.ContainsKey(index))
                    Fail(ErrorCodes.SchemaViolation, "Duplicate source in rename_many: " + item.ItemId);
                selected.Add(index, target.NewName);
                entries.Add(new Entry
                {
                    SourceIndex = index,
                    OldName = item.Name,
                    Result = new SavedViewpointsManageItemResponse
                    {
                        ItemId = item.ItemId, Name = item.Name, Path = item.Path, Type = item.Type,
                        NewName = target.NewName,
                        NewPath = string.IsNullOrEmpty(item.ParentPath) ? target.NewName : item.ParentPath + "/" + target.NewName,
                    },
                });
            }

            // Parent identity comes from the positional ID, never a possibly ambiguous printed path.
            var affectedParents = new HashSet<string>(entries.Select(e => ParentId(e.Result.ItemId)), StringComparer.OrdinalIgnoreCase);
            var finalNames = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < source.Count; i++)
            {
                var parent = ParentId(source[i].ItemId);
                if (!affectedParents.Contains(parent))
                    continue;
                HashSet<string> siblings;
                if (!finalNames.TryGetValue(parent, out siblings))
                    finalNames.Add(parent, siblings = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                string newName;
                var finalName = selected.TryGetValue(i, out newName) ? newName : source[i].Name;
                if (!siblings.Add(finalName))
                    Fail(ErrorCodes.ViewpointNameConflict, "Case-insensitive final sibling conflict: " + finalName);
            }
            return new SavedViewpointRenameManyPlanner { Entries = entries.AsReadOnly() };
        }

        public SavedViewpointsManageResponse CreateResponse(bool apply)
        {
            return new SavedViewpointsManageResponse
            {
                Operation = "rename_many", Apply = apply, Type = "SavedViewpoint", TargetFolderExists = true,
                MatchedItemCount = Entries.Count, PlannedRenameCount = Entries.Count(e => e.WouldChange),
                UnchangedItemCount = Entries.Count(e => !e.WouldChange),
                Changed = apply ? (bool?)false : null,
                Items = Entries.Select(e => e.Result).ToList(),
            };
        }

        // Called inside exactly one native transaction. A write may mutate and then throw, so
        // record attempts before invoking it. Recovery ignores cancellation and tries every name.
        public void Apply(Action<int, string> write, Action<bool> verify, Action commit, Action checkCancellation)
        {
            var attempted = new List<Entry>();
            try
            {
                foreach (var entry in Entries)
                {
                    checkCancellation();
                    if (!entry.WouldChange)
                        continue;
                    attempted.Add(entry);
                    write(entry.SourceIndex, entry.Result.NewName);
                }
                verify(false);
                checkCancellation();
                Commit(commit);
            }
            catch (Exception failure)
            {
                var recoveryErrors = new List<string>();
                for (var i = attempted.Count - 1; i >= 0; i--)
                {
                    try { write(attempted[i].SourceIndex, attempted[i].OldName); }
                    catch (Exception ex) { recoveryErrors.Add("restore " + attempted[i].Result.ItemId + ": " + ex.Message); }
                }
                try { verify(true); }
                catch (Exception ex) { recoveryErrors.Add("verification: " + ex.Message); }
                // The SDK has no Abort. Even a failed or incomplete restoration must be committed.
                try { Commit(commit); }
                catch (Exception ex) { recoveryErrors.Add(ex.Message); }
                var recovery = recoveryErrors.Count == 0 ? "Original names restored and verified; recovery committed. " :
                    "Recovery incomplete or unconfirmed: " + string.Join("; ", recoveryErrors) + ". ";
                Fail(failure is OperationCanceledException && recoveryErrors.Count == 0 ? ErrorCodes.OperationCancelled : ErrorCodes.CommandFailed,
                    "rename_many failed: " + failure.Message + ". " + recovery + "No automatic rollback guarantee.");
            }
        }

        private static void Commit(Action commit)
        {
            try { commit(); }
            catch (Exception ex) { throw new InvalidOperationException("Commit failed: " + ex.Message, ex); }
        }

        private static string ParentId(string id)
        {
            var dot = id.LastIndexOf('.');
            return dot < 0 ? "sv:" : id.Substring(0, dot);
        }

        private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        private static void Add(Dictionary<string, List<int>> index, string key, int value)
        {
            List<int> matches;
            if (!index.TryGetValue(key ?? string.Empty, out matches))
                index.Add(key ?? string.Empty, matches = new List<int>());
            matches.Add(value);
        }

        private static void Fail(string code, string message) => throw new SavedViewpointRenameManyException(code, message);
    }
}
