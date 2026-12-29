using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public static class SelectItemsModes
    {
        public const string Replace = "replace";
        public const string Add = "add";
        public const string Remove = "remove";
        public const string All = "all";
        public const string Invert = "invert";
        public const string Instances = "instances";
        public const string SameName = "same_name";
        public const string SameType = "same_type";
    }

    public static class VisibilityScopes
    {
        public const string Self = "self";
        public const string Subtree = "subtree";
        public const int MaxSubtreeWalkItems = 50000;
    }

    public static class VisibilityScopeRules
    {
        public static string NormalizeScope(string scope)
        {
            if (string.IsNullOrWhiteSpace(scope))
                return VisibilityScopes.Self;

            var normalized = scope.Trim().ToLowerInvariant();
            if (normalized == VisibilityScopes.Self || normalized == VisibilityScopes.Subtree)
                return normalized;

            throw new ArgumentException("scope must be 'self' or 'subtree'.", nameof(scope));
        }

        public static string DescribeScopeError(string scope)
        {
            if (string.IsNullOrWhiteSpace(scope))
                return null;

            var normalized = scope.Trim().ToLowerInvariant();
            if (normalized == VisibilityScopes.Self || normalized == VisibilityScopes.Subtree)
                return null;

            return "scope must be 'self' or 'subtree'.";
        }
    }

    public sealed class SelectItemsRequest
    {
        public List<string> MatchHandles { get; set; } = new List<string>();
        public bool Clear { get; set; }
        public string Mode { get; set; }
    }

    public sealed class SelectItemsResponse
    {
        public bool Cleared { get; set; }
        public string Mode { get; set; }
        public bool Partial { get; set; }
        public List<SelectItemsHandleResult> Results { get; set; } = new List<SelectItemsHandleResult>();
        public int SelectedHandleCount { get; set; }
        public int SelectedItemCount { get; set; }
        public int TotalSelectedItemCount { get; set; }
    }

    public static class SelectItemsRules
    {
        private const string ModeError = "mode must be 'replace', 'add', 'remove', 'all', 'invert', 'instances', 'same_name', or 'same_type'.";

        private static string ParseMode(string mode)
        {
            var value = string.IsNullOrWhiteSpace(mode) ? SelectItemsModes.Replace : mode.Trim().ToLowerInvariant();
            switch (value)
            {
                case SelectItemsModes.Replace:
                case SelectItemsModes.Add:
                case SelectItemsModes.Remove:
                case SelectItemsModes.All:
                case SelectItemsModes.Invert:
                case SelectItemsModes.Instances:
                case SelectItemsModes.SameName:
                case SelectItemsModes.SameType:
                    return value;
                default:
                    return null;
            }
        }

        public static string NormalizeMode(string mode)
        {
            return ParseMode(mode) ?? throw new ArgumentException(ModeError, nameof(mode));
        }

        public static SelectItemsResponse ApplyDocumentMode(SelectItemsRequest request, Action selectAll, Action invert, Func<int> count)
        {
            var error = DescribeError(request, out var mode);
            if (error != null)
                throw new ArgumentException(error, nameof(request));

            if (mode == SelectItemsModes.All)
                selectAll();
            else if (mode == SelectItemsModes.Invert)
                invert();
            else
                throw new ArgumentException("Expected a document selection mode.", nameof(request));

            var total = count();
            return new SelectItemsResponse { Mode = mode, SelectedItemCount = total, TotalSelectedItemCount = total };
        }

        public static string DescribeError(SelectItemsRequest request)
        {
            return DescribeError(request, out _);
        }

        public static string DescribeError(SelectItemsRequest request, out string mode)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));

            mode = ParseMode(request.Mode);
            if (mode == null)
                return ModeError;
            if (mode == SelectItemsModes.All || mode == SelectItemsModes.Invert || SimilarSelectionRules.IsSimilarMode(mode))
            {
                return request.Clear || request.MatchHandles?.Count > 0
                    ? "Document selection modes take no matchHandles or clear=true."
                    : null;
            }

            var hasHandles = request.MatchHandles != null &&
                request.MatchHandles.Exists(handle => !string.IsNullOrWhiteSpace(handle));
            if (request.Clear && hasHandles)
                return "clear=true clears the selection and takes no matchHandles.";
            if (!request.Clear && !hasHandles)
                return "At least one match handle is required. Pass clear=true to clear the selection.";
            return null;
        }

        /// <summary>
        /// The error for a call whose every handle is stale, or null when at least one handle is alive.
        /// A success answer here would leave the previous selection in place unnoticed (#1246).
        /// </summary>
        public static string DescribeAllStale(IList<SelectItemsHandleResult> results, string firstReason = null)
        {
            if (results == null || results.Count == 0)
                return null;
            foreach (var result in results)
            {
                if (!string.Equals(result.Status, SelectHandleStatuses.Stale, StringComparison.OrdinalIgnoreCase))
                    return null;
            }

            const int shownLimit = 5;
            var shown = new List<string>();
            for (var index = 0; index < results.Count && index < shownLimit; index++)
                shown.Add(results[index].MatchHandle);
            var more = results.Count > shownLimit ? " and " + (results.Count - shownLimit) + " more" : string.Empty;
            return "Every match handle is stale or was not found: " + string.Join(", ", shown) + more + "." +
                (string.IsNullOrEmpty(firstReason) ? string.Empty : " " + results[0].MatchHandle + ": " + firstReason) + " The selection was not changed. Re-run find_items and retry.";
        }
    }

    public sealed class SelectItemsHandleResult
    {
        public string MatchHandle { get; set; }
        public string Status { get; set; }
        public int SelectedItemCount { get; set; }
    }

    public sealed class HideUnselectedRequest
    {
        public bool? Apply { get; set; }
        public int? PreviewLimit { get; set; }
    }

    public sealed class HideUnselectedResponse
    {
        public bool Apply { get; set; }
        public int SelectedItemCount { get; set; }
        public int WouldHideItemCount { get; set; }
        public int WouldKeepVisibleItemCount { get; set; }
        public int? HiddenItemCount { get; set; }
        public int AffectedRootCount { get; set; }
        public bool AffectedRootSummariesTruncated { get; set; }
        public List<VisibilityRootSummary> AffectedRootSummaries { get; set; } = new List<VisibilityRootSummary>();
        public bool AffectedItemsPreviewTruncated { get; set; }
        public List<VisibilityPreviewItem> AffectedItemsPreview { get; set; } = new List<VisibilityPreviewItem>();
    }

    public sealed class HideSelectedRequest
    {
        public bool? Apply { get; set; }
        public int? PreviewLimit { get; set; }
        public string Scope { get; set; }
    }

    public sealed class HideSelectedResponse
    {
        public bool Apply { get; set; }
        public string Scope { get; set; }
        public int SelectedItemCount { get; set; }
        public int WouldHideItemCount { get; set; }
        public int? HiddenItemCount { get; set; }
        public int AffectedRootCount { get; set; }
        public bool AffectedRootSummariesTruncated { get; set; }
        public List<VisibilityRootSummary> AffectedRootSummaries { get; set; } = new List<VisibilityRootSummary>();
        public bool AffectedItemsPreviewTruncated { get; set; }
        public List<VisibilityPreviewItem> AffectedItemsPreview { get; set; } = new List<VisibilityPreviewItem>();
    }

    public sealed class UnhideSelectedRequest
    {
        public bool? Apply { get; set; }
        public int? PreviewLimit { get; set; }
        public string Scope { get; set; }
    }

    public sealed class UnhideSelectedResponse
    {
        public bool Apply { get; set; }
        public string Scope { get; set; }
        public int SelectedItemCount { get; set; }
        public int WouldRevealItemCount { get; set; }
        public int? RevealedItemCount { get; set; }
        public int AffectedRootCount { get; set; }
        public bool AffectedRootSummariesTruncated { get; set; }
        public List<VisibilityRootSummary> AffectedRootSummaries { get; set; } = new List<VisibilityRootSummary>();
        public bool AffectedItemsPreviewTruncated { get; set; }
        public List<VisibilityPreviewItem> AffectedItemsPreview { get; set; } = new List<VisibilityPreviewItem>();
    }

    public sealed class RevealSelectedRequest
    {
        public bool? Apply { get; set; }
        public int? PreviewLimit { get; set; }
    }

    public sealed class RevealSelectedResponse
    {
        public bool Apply { get; set; }
        public int SelectedItemCount { get; set; }
        public int WouldRevealItemCount { get; set; }
        public int? RevealedItemCount { get; set; }
        public int AffectedRootCount { get; set; }
        public bool AffectedRootSummariesTruncated { get; set; }
        public List<VisibilityRootSummary> AffectedRootSummaries { get; set; } = new List<VisibilityRootSummary>();
        public bool AffectedItemsPreviewTruncated { get; set; }
        public List<VisibilityPreviewItem> AffectedItemsPreview { get; set; } = new List<VisibilityPreviewItem>();
    }

    public sealed class IsolateSelectedRequest
    {
        public bool? Apply { get; set; }
        public int? PreviewLimit { get; set; }
    }

    public sealed class IsolateSelectedResponse
    {
        public bool Apply { get; set; }
        public int SelectedItemCount { get; set; }
        public int PreviouslyHiddenItemCount { get; set; }
        public int WouldHideItemCount { get; set; }
        public int WouldKeepVisibleItemCount { get; set; }
        public int? RevealedItemCount { get; set; }
        public int? HiddenItemCount { get; set; }
        public int AffectedRootCount { get; set; }
        public bool AffectedRootSummariesTruncated { get; set; }
        public List<VisibilityRootSummary> AffectedRootSummaries { get; set; } = new List<VisibilityRootSummary>();
        public bool AffectedItemsPreviewTruncated { get; set; }
        public List<VisibilityPreviewItem> AffectedItemsPreview { get; set; } = new List<VisibilityPreviewItem>();
    }

    public sealed class ShowAllRequest
    {
        public bool? Apply { get; set; }
        public int? PreviewLimit { get; set; }
    }

    public sealed class ShowAllResponse
    {
        public bool Apply { get; set; }
        public int CurrentlyHiddenItemCount { get; set; }
        public int? RemainingHiddenCount { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();

        public void RevealInPasses<T>(IList<T> pending, Func<IList<T>> findHidden, Action<IList<T>> reveal)
        {
            var revealed = new HashSet<T>();
            RevealedItemCount = 0;
            using (HostRequestDeadline.BeginWithCap(10000))
            {
                for (var pass = 0; pass < 8 && pending.Count > 0; pass++)
                {
                    var previous = new HashSet<T>(pending);
                    if (HostRequestDeadline.Current.ShouldStop)
                    {
                        Warnings.Add("show_all stopped on cancellation or time budget before the next visibility pass.");
                        break;
                    }
                    try
                    {
                        reveal(pending);
                        if (HostRequestDeadline.Current.ShouldStop)
                            throw new InvalidOperationException("Cancellation or time budget reached after SetHidden.");
                        pending = findHidden();
                    }
                    catch (Exception ex)
                    {
                        RevealedItemCount = null;
                        Warnings.Add("show_all stopped after " + revealed.Count + " confirmed reveals. " + ex.Message);
                        RecordRemaining(null);
                        return;
                    }
                    previous.ExceptWith(pending);
                    revealed.UnionWith(previous);
                    RevealedItemCount = revealed.Count;
                    if (previous.Count == 0 && pending.Count > 0)
                    {
                        Warnings.Add("show_all stopped because no hidden items were revealed.");
                        break;
                    }
                }
            }
            RecordRemaining(pending.Count);
        }

        public void RecordRemaining(int? remaining)
        {
            if (!Apply)
                return;
            RemainingHiddenCount = remaining;
            if (!remaining.HasValue)
                Warnings.Add("Visibility could not be verified after show_all. Check show_all(apply=false) before retrying.");
            else if (remaining.Value > 0)
                Warnings.Add("Hidden items remain after bounded visibility passes. Inspect show_all(apply=false) for the remaining roots.");
        }

        public int WouldRevealItemCount { get; set; }
        public int? RevealedItemCount { get; set; }
        public int AffectedRootCount { get; set; }
        public bool AffectedRootSummariesTruncated { get; set; }
        public List<VisibilityRootSummary> AffectedRootSummaries { get; set; } = new List<VisibilityRootSummary>();
        public bool AffectedItemsPreviewTruncated { get; set; }
        public List<VisibilityPreviewItem> AffectedItemsPreview { get; set; } = new List<VisibilityPreviewItem>();
    }

    public sealed class VisibilityPreviewItem
    {
        public string DisplayName { get; set; }
        public string Path { get; set; }
        public string SourceFile { get; set; }
        public bool IsHidden { get; set; }
    }

    public sealed class VisibilityRootSummary
    {
        public string RootDisplayName { get; set; }
        public string RootPath { get; set; }
        public string SourceFile { get; set; }
        public int AffectedItemCount { get; set; }
    }

    public sealed class SaveDocumentRequest
    {
    }

    public sealed class SaveDocumentAsRequest
    {
        public string Path { get; set; }
        public bool? ExportDwf { get; set; }
        public bool? Overwrite { get; set; }
        public bool? EmbedTextures { get; set; }
        public string FileVersion { get; set; }
    }

    public sealed class SaveDocumentResponse
    {
        public string Path { get; set; }
        public string Format { get; set; }
        public long FileSizeBytes { get; set; }
        public bool Overwritten { get; set; }
        public bool Published { get; set; }
        public bool TexturesEmbedded { get; set; }
        public string FileVersion { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public static class SaveAsOptionsRules
    {
        public static bool TryParseFileVersion(string value, out int? year)
        {
            year = null;
            if (string.IsNullOrWhiteSpace(value))
                return true;
            if (value.Length != 4)
                return false;
            var parsed = 0;
            foreach (var digit in value)
            {
                if (digit < '0' || digit > '9')
                    return false;
                parsed = parsed * 10 + digit - '0';
            }
            if (parsed < 2015 || parsed > 2027)
                return false;
            year = parsed;
            return true;
        }

        public static string DescribeError(string path, bool embedTextures, string fileVersion)
        {
            if (!TryParseFileVersion(fileVersion, out var year))
                return "fileVersion must be empty or a year from 2015 to 2027.";
            if ((embedTextures || year.HasValue) &&
                !string.Equals(System.IO.Path.GetExtension(path), ".nwd", StringComparison.OrdinalIgnoreCase))
                return "embedTextures and fileVersion need a .nwd target.";
            return null;
        }
    }

    public sealed class CloseNavisworksRequest
    {
        public string Mode { get; set; }
        public string SavePath { get; set; }
        public bool? Overwrite { get; set; }
        public bool? Apply { get; set; }
        public bool? ConfirmClose { get; set; }
    }

    public sealed class CloseNavisworksResponse
    {
        public string Mode { get; set; }
        public bool Apply { get; set; }
        public bool ExitScheduled { get; set; }
        public bool DocumentWasModified { get; set; }
        public string DocumentPath { get; set; }
        public string SavedPath { get; set; }
        public bool DiscardedUnsavedChanges { get; set; }
        public bool NativePromptExpected { get; set; }
        public string Message { get; set; }
    }
}
