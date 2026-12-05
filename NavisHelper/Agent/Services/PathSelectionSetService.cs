using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.DocumentParts;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Session;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    /// <summary>
    /// Resolves a batch of model-tree paths via top-down prefix-trie traversal under an
    /// optional anchor node, stores a match handle for unique matches, and optionally
    /// creates/overwrites a static Selection Set (#554).
    /// </summary>
    internal sealed class PathSelectionSetService
    {
        private readonly SearchService _searchService;

        internal PathSelectionSetService(SearchService searchService)
        {
            _searchService = searchService ?? throw new ArgumentNullException(nameof(searchService));
        }

        public CreateSelectionSetFromPathsResponse Execute(
            Document document,
            CreateSelectionSetFromPathsRequest request,
            MatchSessionStore sessionStore)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            if (sessionStore == null)
                throw new ArgumentNullException(nameof(sessionStore));

            var validationError = PathSelectionSetRules.Validate(request);
            if (validationError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, validationError);

            var normalizedPaths = PathSelectionSetRules.NormalizePaths(request.Paths);
            var ignoreCase = request.IgnoreCase.GetValueOrDefault(true);
            var apply = request.Apply == true;
            var maxIssues = PathSelectionSetRules.ClampMaxIssuesPreview(request.MaxIssuesPreview);

            var scope = FindItemsScopes.WholeModel;
            ModelItem anchorNode = null;
            if (!string.IsNullOrWhiteSpace(request.ScopeHandle))
            {
                scope = FindItemsScopes.UnderHandle;
                anchorNode = _searchService.ResolveSingleItem(document, request.ScopeHandle, string.Empty, sessionStore);
            }
            else if (!string.IsNullOrWhiteSpace(request.ScopeNodePath))
            {
                scope = FindItemsScopes.UnderNamedNode;
                anchorNode = _searchService.ResolveSingleItem(document, string.Empty, request.ScopeNodePath, sessionStore);
            }

            var startNodes = BuildStartNodes(document, anchorNode);
            var anchorName = anchorNode == null ? string.Empty : GetNodeName(anchorNode);
            var comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var startNodeNames = new HashSet<string>(startNodes.Select(GetNodeName).Where(n => n.Length > 0), comparer);

            var trie = new PathSelectionTrie(ignoreCase);
            foreach (var rawPath in normalizedPaths)
            {
                var segments = PathSelectionSetRules.SplitSegments(rawPath);
                // When scoped to an anchor node, allow callers to omit or include the anchor name itself.
                if (anchorNode != null &&
                    segments.Count >= 2 &&
                    !string.IsNullOrEmpty(anchorName) &&
                    comparer.Equals(segments[0], anchorName) &&
                    !startNodeNames.Contains(segments[0]))
                {
                    segments.RemoveAt(0);
                }
                trie.AddPath(rawPath, segments);
            }

            var resolution = trie.Resolve(
                startNodes,
                GetNodeName,
                EnumerateChildrenSafe,
                ReleaseModelItem,
                () =>
                {
                    var deadline = HostRequestDeadline.Current;
                    return deadline != null && deadline.ShouldStop;
                });

            if (resolution.StoppedByBudget)
            {
                // Start nodes include model.RootItem objects this walk does not own (TECH-W13).
                PathSelectionSetRules.ReleaseAbandonedMatches(resolution.UniqueMatches, startNodes, ReleaseModelItem);
                var stopDeadline = HostRequestDeadline.Current;
                if (stopDeadline != null && stopDeadline.IsCancelled)
                {
                    throw new AgentCommandException(
                        ErrorCodes.OperationCancelled,
                        "create_selection_set_from_paths was cancelled after scanning " +
                        resolution.ScannedNodeCount.ToString(CultureInfo.InvariantCulture) + " nodes.");
                }

                throw new AgentCommandException(
                    ErrorCodes.RequestTimeout,
                    "create_selection_set_from_paths exceeded the host request deadline after scanning " +
                    resolution.ScannedNodeCount.ToString(CultureInfo.InvariantCulture) + " nodes. Split paths into smaller batches.");
            }

            var matchHandle = resolution.UniqueMatches.Count > 0
                ? sessionStore.Add(resolution.UniqueMatches)
                : null;

            var sanitizedName = (request.Name ?? string.Empty).Trim();
            var folderPath = NormalizeFolderPath(request.FolderPath);
            var targetPath = string.IsNullOrEmpty(sanitizedName)
                ? string.Empty
                : (string.IsNullOrEmpty(folderPath) ? sanitizedName : folderPath + "/" + sanitizedName);

            var nameConflict = false;
            var folderExists = false;
            int? createdFolderCount = null;
            bool? created = null;
            bool? overwritten = null;
            var applied = false;
            string message;

            if (!string.IsNullOrEmpty(sanitizedName))
            {
                if (document.SelectionSets == null || document.SelectionSets.RootItem == null)
                    throw new AgentCommandException(ErrorCodes.SelectionSetNotFound, "The active document has no selection sets collection.");

                GroupItem targetFolder;
                int foldersCreated;
                if (!TryResolveSelectionSetFolder(document.SelectionSets, folderPath, false, out targetFolder, out folderExists, out foldersCreated))
                    targetFolder = document.SelectionSets.RootItem;

                var existing = folderExists && targetFolder != null ? FindChildSavedItemByName(targetFolder, sanitizedName) : null;
                nameConflict = existing != null;

                if (apply)
                {
                    if (resolution.UniqueMatches.Count == 0)
                        throw new AgentCommandException(ErrorCodes.EmptyMatchHandles, "None of the supplied paths resolved to live model items.");
                    if (nameConflict && request.Overwrite != true)
                        throw new AgentCommandException(ErrorCodes.SelectionSetNameConflict, "Selection set with the same name already exists in the target folder.");
                    if (existing != null && !(existing is SelectionSet))
                        throw new AgentCommandException(ErrorCodes.SelectionSetNameConflict, "A folder or unsupported saved item with the same name already exists in the target folder.");

                    if (!TryResolveSelectionSetFolder(document.SelectionSets, folderPath, true, out targetFolder, out folderExists, out foldersCreated))
                        throw new AgentCommandException(ErrorCodes.CommandFailed, "Unable to resolve the target selection sets folder.");

                    existing = FindChildSavedItemByName(targetFolder, sanitizedName);
                    var selectionSet = new SelectionSet { DisplayName = sanitizedName };
                    var collection = new ModelItemCollection();
                    try
                    {
                        foreach (var item in resolution.UniqueMatches)
                            collection.Add(item);
                        selectionSet.ExplicitModelItems.AddRange(collection);
                    }
                    finally
                    {
                        try { collection.Dispose(); }
                        catch (Exception ex) { Logger.Warn("PathSelectionSetService collection dispose failed: " + ex.Message, "AgentHost"); }
                    }

                    if (existing != null)
                    {
                        if (!(existing is SelectionSet))
                            throw new AgentCommandException(ErrorCodes.SelectionSetNameConflict, "A folder or unsupported saved item with the same name already exists in the target folder.");
                        var existingIndex = targetFolder.Children.IndexOf(existing);
                        if (existingIndex < 0)
                            throw new AgentCommandException(ErrorCodes.CommandFailed, "Unable to determine existing selection set index.");
                        document.SelectionSets.ReplaceWithCopy(targetFolder, existingIndex, selectionSet);
                    }
                    else
                    {
                        document.SelectionSets.InsertCopy(targetFolder, targetFolder.Children.Count, selectionSet);
                    }

                    applied = true;
                    createdFolderCount = foldersCreated;
                    created = existing == null;
                    overwritten = existing != null;
                    message = existing == null
                        ? "Created selection set \"" + targetPath + "\" with " + resolution.UniqueMatches.Count.ToString(CultureInfo.InvariantCulture) + " item(s)."
                        : "Overwrote selection set \"" + targetPath + "\" with " + resolution.UniqueMatches.Count.ToString(CultureInfo.InvariantCulture) + " item(s).";
                }
                else
                {
                    message = "Dry-run only. Pass apply=true to create the selection set.";
                }
            }
            else
            {
                message = "Dry-run only. Resolved paths into matchHandle; pass name and apply=true to save a selection set.";
            }

            var response = new CreateSelectionSetFromPathsResponse
            {
                Apply = apply,
                Applied = applied,
                Message = message,
                Name = sanitizedName,
                FolderPath = folderPath,
                Path = targetPath,
                Scope = scope,
                RequestedPathCount = normalizedPaths.Count,
                MatchedPathCount = resolution.MatchedPathCount,
                MissingPathCount = resolution.MissingPaths.Count,
                AmbiguousPathCount = resolution.AmbiguousPaths.Count,
                UniqueItemCount = resolution.UniqueMatches.Count,
                ScannedNodeCount = resolution.ScannedNodeCount,
                MatchHandle = matchHandle,
                NameConflict = nameConflict,
                FolderExists = folderExists,
                CreatedFolderCount = createdFolderCount,
                Created = created,
                Overwritten = overwritten,
                MissingPaths = resolution.MissingPaths.Take(maxIssues).ToList(),
                MissingPathsTruncated = resolution.MissingPaths.Count > maxIssues,
                AmbiguousPaths = resolution.AmbiguousPaths.Take(maxIssues).ToList(),
                AmbiguousPathsTruncated = resolution.AmbiguousPaths.Count > maxIssues,
            };

            if (resolution.MissingPaths.Count > 0)
                response.Warnings.Add(resolution.MissingPaths.Count.ToString(CultureInfo.InvariantCulture) + " path(s) did not match any item.");
            if (resolution.AmbiguousPaths.Count > 0)
                response.Warnings.Add(resolution.AmbiguousPaths.Count.ToString(CultureInfo.InvariantCulture) + " path(s) matched multiple items; all matching items were included.");

            return response;
        }

        private static List<ModelItem> BuildStartNodes(Document document, ModelItem anchorNode)
        {
            var result = new List<ModelItem>();
            if (anchorNode != null)
            {
                if (anchorNode.Children != null)
                {
                    foreach (ModelItem child in anchorNode.Children)
                    {
                        if (child != null)
                            result.Add(child);
                    }
                }
                return result;
            }

            if (document.Models != null)
            {
                foreach (Model model in document.Models)
                {
                    if (model?.RootItem == null)
                        continue;
                    result.Add(model.RootItem);
                    if (model.RootItem.Children != null)
                    {
                        foreach (ModelItem child in model.RootItem.Children)
                        {
                            if (child != null)
                                result.Add(child);
                        }
                    }
                }
            }
            return result;
        }

        private static string GetNodeName(ModelItem item)
        {
            if (item == null)
                return string.Empty;
            return string.IsNullOrWhiteSpace(item.DisplayName)
                ? (item.ClassDisplayName ?? string.Empty)
                : item.DisplayName;
        }

        private static IEnumerable<ModelItem> EnumerateChildrenSafe(ModelItem item)
        {
            if (item == null)
                return Array.Empty<ModelItem>();
            var children = item.Children;
            if (children == null)
                return Array.Empty<ModelItem>();
            try
            {
                return children.Cast<ModelItem>().Where(c => c != null).ToList();
            }
            finally
            {
                if (children is IDisposable disposable)
                {
                    try { disposable.Dispose(); }
                    catch (Exception ex) { Logger.Warn("PathSelectionSetService children dispose failed: " + ex.Message, "AgentHost"); }
                }
            }
        }

        private static void ReleaseModelItem(ModelItem item)
        {
            if (item == null)
                return;
            try { item.Dispose(); }
            catch (Exception ex) { Logger.Warn("PathSelectionSetService item dispose failed: " + ex.Message, "AgentHost"); }
        }

        private static string NormalizeFolderPath(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
                return string.Empty;
            var segments = folderPath
                .Replace('\\', '/')
                .Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0);
            return string.Join("/", segments);
        }

        private static bool TryResolveSelectionSetFolder(
            DocumentSelectionSets selectionSets,
            string normalizedFolderPath,
            bool createMissing,
            out GroupItem folder,
            out bool existed,
            out int createdCount)
        {
            folder = selectionSets.RootItem;
            existed = true;
            createdCount = 0;
            if (string.IsNullOrEmpty(normalizedFolderPath))
                return true;

            var segments = normalizedFolderPath.Split('/');
            for (var segmentIndex = 0; segmentIndex < segments.Length; segmentIndex++)
            {
                var segment = segments[segmentIndex];
                var existing = FindChildSavedItemByName(folder, segment);
                if (existing is GroupItem existingFolder)
                {
                    folder = existingFolder;
                    continue;
                }
                if (existing != null)
                    throw new AgentCommandException(ErrorCodes.SelectionSetNameConflict, "A selection set with the folder name \"" + segment + "\" already exists.");

                existed = false;
                if (!createMissing)
                    return false;

                var newFolder = new FolderItem { DisplayName = segment };
                selectionSets.InsertCopy(folder, folder.Children.Count, newFolder);
                // InsertCopy replaces the saved-item snapshots: the parent used for the insert is
                // stale and does not list the new folder (#653). Re-resolve from the live root.
                folder = ResolveLiveFolder(selectionSets, segments, segmentIndex);
                if (folder == null)
                    return false;
                createdCount++;
            }
            return true;
        }

        private static GroupItem ResolveLiveFolder(DocumentSelectionSets selectionSets, string[] segments, int lastIndex)
        {
            GroupItem folder = selectionSets.RootItem;
            for (var index = 0; index <= lastIndex && folder != null; index++)
                folder = FindChildSavedItemByName(folder, segments[index]) as GroupItem;
            return folder;
        }

        private static SavedItem FindChildSavedItemByName(GroupItem folder, string name)
        {
            if (folder == null || folder.Children == null)
                return null;
            foreach (SavedItem child in folder.Children)
            {
                if (child != null && string.Equals((child.DisplayName ?? string.Empty).Trim(), name, StringComparison.OrdinalIgnoreCase))
                    return child;
            }
            return null;
        }
    }
}
