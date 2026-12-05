using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class CreateSelectionSetFromPathsRequest
    {
        public List<string> Paths { get; set; } = new List<string>();
        public string ScopeHandle { get; set; }
        public string ScopeNodePath { get; set; }
        public string Name { get; set; }
        public string FolderPath { get; set; }
        public bool? Overwrite { get; set; }
        public bool? IgnoreCase { get; set; }
        public int? MaxIssuesPreview { get; set; }
        public bool? Apply { get; set; }
    }

    public sealed class CreateSelectionSetFromPathsResponse
    {
        public bool Apply { get; set; }
        public bool Applied { get; set; }
        public string Message { get; set; }
        public string Name { get; set; }
        public string FolderPath { get; set; }
        public string Path { get; set; }
        public string Scope { get; set; }
        public int RequestedPathCount { get; set; }
        public int MatchedPathCount { get; set; }
        public int MissingPathCount { get; set; }
        public int AmbiguousPathCount { get; set; }
        public int UniqueItemCount { get; set; }
        public int ScannedNodeCount { get; set; }
        public string MatchHandle { get; set; }
        public bool NameConflict { get; set; }
        public bool FolderExists { get; set; }
        public int? CreatedFolderCount { get; set; }
        public bool? Created { get; set; }
        public bool? Overwritten { get; set; }
        public List<string> MissingPaths { get; set; } = new List<string>();
        public bool MissingPathsTruncated { get; set; }
        public List<string> AmbiguousPaths { get; set; } = new List<string>();
        public bool AmbiguousPathsTruncated { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public static class PathSelectionSetRules
    {
        public const int MaxPaths = 5000;
        public const int DefaultMaxIssuesPreview = 50;
        public const int MaxIssuesPreviewLimit = 200;

        public static string Validate(CreateSelectionSetFromPathsRequest request)
        {
            if (request == null)
                return "Request is required.";

            var paths = NormalizePaths(request.Paths);
            if (paths.Count == 0)
                return "paths must contain at least one non-empty path.";
            if (paths.Count > MaxPaths)
                return "paths supports at most " + MaxPaths.ToString(CultureInfo.InvariantCulture) + " entries per call.";

            var hasHandle = !string.IsNullOrWhiteSpace(request.ScopeHandle);
            var hasNodePath = !string.IsNullOrWhiteSpace(request.ScopeNodePath);
            if (hasHandle && hasNodePath)
                return "Pass scopeHandle or scopeNodePath, not both.";

            if (request.Apply == true && string.IsNullOrWhiteSpace(request.Name))
                return "Selection set name is required when apply=true.";

            return null;
        }

        public static List<string> NormalizePaths(IList<string> rawPaths)
        {
            var result = new List<string>();
            if (rawPaths == null)
                return result;

            foreach (var raw in rawPaths)
            {
                var trimmed = (raw ?? string.Empty).Trim();
                if (trimmed.Length > 0)
                    result.Add(trimmed);
            }
            return result;
        }

        public static int ClampMaxIssuesPreview(int? value)
        {
            if (!value.HasValue)
                return DefaultMaxIssuesPreview;
            if (value.Value < 0)
                return 0;
            return value.Value > MaxIssuesPreviewLimit ? MaxIssuesPreviewLimit : value.Value;
        }

        /// <summary>
        /// Releases the matches of a resolution that will not be used, except start nodes:
        /// the caller passed those in and may not own them (a model root must never be released).
        /// </summary>
        public static void ReleaseAbandonedMatches<TNode>(
            IEnumerable<TNode> matches,
            IEnumerable<TNode> startNodes,
            Action<TNode> releaseNode,
            IEqualityComparer<TNode> nodeComparer = null)
        {
            if (matches == null || releaseNode == null)
                return;

            var startSet = new HashSet<TNode>(nodeComparer ?? EqualityComparer<TNode>.Default);
            foreach (var node in startNodes ?? Enumerable.Empty<TNode>())
            {
                if (node != null)
                    startSet.Add(node);
            }

            foreach (var node in matches)
            {
                if (node != null && !startSet.Contains(node))
                    releaseNode(node);
            }
        }

        public static List<string> SplitSegments(string rawPath)
        {
            var trimmed = (rawPath ?? string.Empty).Trim();
            if (trimmed.Length == 0)
                return new List<string>();

            if (trimmed.IndexOf(FindItemsPathSegments.Separator, StringComparison.Ordinal) >= 0)
            {
                return trimmed
                    .Split(new[] { FindItemsPathSegments.Separator }, StringSplitOptions.None)
                    .Select(s => s.Trim())
                    .Where(s => s.Length > 0)
                    .ToList();
            }

            return FindItemsPathSegments.SplitSlashPath(trimmed).ToList();
        }
    }

    public sealed class PathTrieResolution<TNode>
    {
        public List<TNode> UniqueMatches { get; } = new List<TNode>();
        public List<string> MissingPaths { get; } = new List<string>();
        public List<string> AmbiguousPaths { get; } = new List<string>();
        public int MatchedPathCount { get; set; }
        public int ScannedNodeCount { get; set; }
        public bool StoppedByBudget { get; set; }
    }

    /// <summary>
    /// Prefix trie for top-down batched path matching. Only descends into children whose
    /// segment name is present in the trie, avoiding full-model scans.
    /// </summary>
    public sealed class PathSelectionTrie
    {
        private readonly TrieNode _root;
        private readonly StringComparer _comparer;
        private readonly List<string> _rawPaths = new List<string>();

        public PathSelectionTrie(bool ignoreCase = true)
        {
            _comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            _root = new TrieNode(_comparer);
        }

        public int PathCount
        {
            get { return _rawPaths.Count; }
        }

        public void AddPath(string rawPath, IList<string> segments)
        {
            var pathIndex = _rawPaths.Count;
            _rawPaths.Add(rawPath ?? string.Empty);
            if (segments == null || segments.Count == 0)
                return;

            var current = _root;
            for (var i = 0; i < segments.Count; i++)
            {
                var segment = (segments[i] ?? string.Empty).Trim();
                if (segment.Length == 0)
                    continue;
                TrieNode next;
                if (!current.Children.TryGetValue(segment, out next))
                {
                    next = new TrieNode(_comparer);
                    current.Children[segment] = next;
                }
                current = next;
            }
            if (!ReferenceEquals(current, _root))
                current.TerminalPathIndices.Add(pathIndex);
        }

        public PathTrieResolution<TNode> Resolve<TNode>(
            IEnumerable<TNode> startNodes,
            Func<TNode, string> getName,
            Func<TNode, IEnumerable<TNode>> getChildren,
            Action<TNode> releaseNode = null,
            Func<bool> shouldStop = null,
            IEqualityComparer<TNode> nodeComparer = null)
        {
            var resolution = new PathTrieResolution<TNode>();
            var matchesByPath = new List<TNode>[_rawPaths.Count];
            var uniqueSet = new HashSet<TNode>(nodeComparer ?? EqualityComparer<TNode>.Default);
            var startSet = new HashSet<TNode>(nodeComparer ?? EqualityComparer<TNode>.Default);
            var keptSet = new HashSet<TNode>(nodeComparer ?? EqualityComparer<TNode>.Default);

            var initialList = startNodes == null ? new List<TNode>() : startNodes.Where(n => n != null).ToList();
            foreach (var node in initialList)
                startSet.Add(node);

            var stack = new Stack<WalkFrame<TNode>>();
            for (var i = initialList.Count - 1; i >= 0; i--)
                stack.Push(new WalkFrame<TNode>(initialList[i], _root, isStartNode: true));

            while (stack.Count > 0)
            {
                if (shouldStop != null && shouldStop())
                {
                    resolution.StoppedByBudget = true;
                    break;
                }

                var frame = stack.Pop();
                var node = frame.Node;
                resolution.ScannedNodeCount++;

                var name = (getName(node) ?? string.Empty).Trim();
                TrieNode matchedChild;
                if (name.Length == 0 || !frame.ParentTrieNode.Children.TryGetValue(name, out matchedChild))
                {
                    if (!frame.IsStartNode && releaseNode != null && !keptSet.Contains(node) && !startSet.Contains(node))
                        releaseNode(node);
                    continue;
                }

                var matchedAnyPath = false;
                if (matchedChild.TerminalPathIndices.Count > 0)
                {
                    matchedAnyPath = true;
                    for (var i = 0; i < matchedChild.TerminalPathIndices.Count; i++)
                    {
                        var pathIdx = matchedChild.TerminalPathIndices[i];
                        var list = matchesByPath[pathIdx];
                        if (list == null)
                        {
                            list = new List<TNode>();
                            matchesByPath[pathIdx] = list;
                        }
                        if (!list.Contains(node, nodeComparer ?? EqualityComparer<TNode>.Default))
                            list.Add(node);
                    }
                    if (uniqueSet.Add(node))
                        resolution.UniqueMatches.Add(node);
                    keptSet.Add(node);
                }

                if (matchedChild.Children.Count > 0)
                {
                    var children = getChildren(node);
                    if (children != null)
                    {
                        var childList = new List<TNode>();
                        var inspectedChildren = 0;
                        foreach (var child in children)
                        {
                            if (child == null)
                                continue;
                            inspectedChildren++;
                            resolution.ScannedNodeCount++;
                            if (shouldStop != null && (inspectedChildren & 63) == 0 && shouldStop())
                            {
                                resolution.StoppedByBudget = true;
                                if (releaseNode != null && !keptSet.Contains(child) && !startSet.Contains(child))
                                    releaseNode(child);
                                break;
                            }
                            var childName = (getName(child) ?? string.Empty).Trim();
                            if (childName.Length > 0 && matchedChild.Children.ContainsKey(childName))
                                childList.Add(child);
                            else if (releaseNode != null && !keptSet.Contains(child) && !startSet.Contains(child))
                                releaseNode(child);
                        }
                        if (resolution.StoppedByBudget)
                        {
                            for (var i = 0; i < childList.Count; i++)
                            {
                                if (releaseNode != null && !keptSet.Contains(childList[i]) && !startSet.Contains(childList[i]))
                                    releaseNode(childList[i]);
                            }
                            if (!matchedAnyPath && !frame.IsStartNode && releaseNode != null && !keptSet.Contains(node) && !startSet.Contains(node))
                                releaseNode(node);
                            break;
                        }
                        for (var i = childList.Count - 1; i >= 0; i--)
                            stack.Push(new WalkFrame<TNode>(childList[i], matchedChild, isStartNode: false));
                    }
                }

                if (!matchedAnyPath && !frame.IsStartNode && releaseNode != null && !keptSet.Contains(node) && !startSet.Contains(node))
                    releaseNode(node);
            }

            // Release any remaining frames if stopped early by budget.
            while (stack.Count > 0)
            {
                var pending = stack.Pop();
                if (!pending.IsStartNode && releaseNode != null && !keptSet.Contains(pending.Node) && !startSet.Contains(pending.Node))
                    releaseNode(pending.Node);
            }

            for (var i = 0; i < _rawPaths.Count; i++)
            {
                var hits = matchesByPath[i];
                if (hits == null || hits.Count == 0)
                {
                    resolution.MissingPaths.Add(_rawPaths[i]);
                }
                else
                {
                    resolution.MatchedPathCount++;
                    if (hits.Count > 1)
                        resolution.AmbiguousPaths.Add(_rawPaths[i]);
                }
            }

            return resolution;
        }

        private sealed class TrieNode
        {
            public TrieNode(StringComparer comparer)
            {
                Children = new Dictionary<string, TrieNode>(comparer);
                TerminalPathIndices = new List<int>();
            }

            public Dictionary<string, TrieNode> Children { get; private set; }
            public List<int> TerminalPathIndices { get; private set; }
        }

        private struct WalkFrame<TNode>
        {
            public WalkFrame(TNode node, TrieNode parentTrieNode, bool isStartNode)
            {
                Node = node;
                ParentTrieNode = parentTrieNode;
                IsStartNode = isStartNode;
            }

            public TNode Node { get; private set; }
            public TrieNode ParentTrieNode { get; private set; }
            public bool IsStartNode { get; private set; }
        }
    }
}
