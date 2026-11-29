using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace NavisHelper.Agent.Contracts
{
    public sealed class ExportSubtreeBoundingBoxesRequest
    {
        public string OutputPath { get; set; }
        public string RootMatchHandle { get; set; }
        public string RootPath { get; set; }
        public string LevelMode { get; set; }
        public int? Depth { get; set; }
        public bool? IncludeHidden { get; set; }
        public int? MaxItems { get; set; }
        public bool? Overwrite { get; set; }
        public bool? Apply { get; set; }
    }

    public sealed class ExportSubtreeBoundingBoxesResponse
    {
        public bool Applied { get; set; }
        public string BackgroundOperationId { get; set; }
        public string OutputPath { get; set; }
        public string RootPath { get; set; }
        public string LevelMode { get; set; }
        public int Depth { get; set; }
        public int ExportedItemCount { get; set; }
        public int ScannedNodeCount { get; set; }
        public int SkippedHiddenCount { get; set; }
        public int ItemsWithoutBoxCount { get; set; }
        public bool ItemsTruncated { get; set; }
        public bool DeadlineTruncated { get; set; }
        public long FileSizeBytes { get; set; }
        public string Sha256 { get; set; }
        public string Units { get; set; }
        public string Message { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public static class SubtreeBoundingBoxExportRules
    {
        public const int DefaultMaxItems = 50000;
        public const int MaxMaxItems = 250000;
        public const int MaxDepth = 20;
        public const string LevelModePenultimate = "penultimate";
        public const string LevelModeFixedDepth = "fixed_depth";
        public const string Header = "item_index,depth,name,path,source_file,min_x,min_y,min_z,max_x,max_y,max_z";

        public static string NormalizeLevelMode(string levelMode)
        {
            var value = string.IsNullOrWhiteSpace(levelMode)
                ? LevelModePenultimate
                : levelMode.Trim().ToLowerInvariant();

            switch (value)
            {
                case LevelModePenultimate:
                case "leaf_parent":
                    return LevelModePenultimate;
                case LevelModeFixedDepth:
                case "depth":
                    return LevelModeFixedDepth;
                default:
                    return null;
            }
        }

        public static string Describe(ExportSubtreeBoundingBoxesRequest request)
        {
            if (request == null)
                return "Request is required.";

            var outputPath = request.OutputPath;
            if (string.IsNullOrWhiteSpace(outputPath))
                return "outputPath is required.";
            outputPath = outputPath.Trim();
            if (!ViewpointAnimationExportRules.IsFullyQualified(outputPath))
                return "outputPath must be absolute.";
            if (!string.Equals(Path.GetExtension(outputPath), ".csv", StringComparison.OrdinalIgnoreCase))
                return "outputPath must end in .csv.";

            if (!string.IsNullOrWhiteSpace(request.RootMatchHandle) && !string.IsNullOrWhiteSpace(request.RootPath))
                return "Pass rootMatchHandle or rootPath, not both.";

            var mode = NormalizeLevelMode(request.LevelMode);
            if (mode == null)
                return "levelMode must be penultimate or fixed_depth.";

            var depth = request.Depth.GetValueOrDefault(1);
            if (depth < 0 || depth > MaxDepth)
                return "depth must be between 0 and " + MaxDepth.ToString(CultureInfo.InvariantCulture) + ".";

            return null;
        }

        public static int ClampMaxItems(int? requested)
        {
            var value = requested.GetValueOrDefault(DefaultMaxItems);
            if (value < 1)
                return 1;
            return value > MaxMaxItems ? MaxMaxItems : value;
        }

        public static string Row(int itemIndex, int depth, string name, string path, string sourceFile, BoundingBoxInfo box)
        {
            var hasBox = box != null && box.Min != null && box.Max != null;
            return string.Join(",", new[]
            {
                itemIndex.ToString(CultureInfo.InvariantCulture),
                depth.ToString(CultureInfo.InvariantCulture),
                ClashBboxPlanHelper.EscapeCsv(name),
                ClashBboxPlanHelper.EscapeCsv(path),
                ClashBboxPlanHelper.EscapeCsv(sourceFile),
                hasBox ? Number(box.Min.X) : string.Empty,
                hasBox ? Number(box.Min.Y) : string.Empty,
                hasBox ? Number(box.Min.Z) : string.Empty,
                hasBox ? Number(box.Max.X) : string.Empty,
                hasBox ? Number(box.Max.Y) : string.Empty,
                hasBox ? Number(box.Max.Z) : string.Empty,
            });
        }

        private static string Number(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }
    }

    public sealed class SubtreeSelectionStats
    {
        public int ScannedNodeCount { get; set; }
        public int SkippedHiddenCount { get; set; }
        public int EmittedCount { get; set; }
        public bool ItemsTruncated { get; set; }
        public bool DeadlineTruncated { get; set; }
    }

    /// <summary>
    /// Pure-C# generic subtree selector supporting fixed depth and penultimate (leaf-parent)
    /// levels with incremental path tracking, hidden-branch pruning, and immediate node release.
    /// </summary>
    public static class SubtreeBoundingBoxSelector
    {
        public static SubtreeSelectionStats Select<TNode>(
            IList<TNode> roots,
            string levelMode,
            int targetDepth,
            bool includeHidden,
            int maxItems,
            Func<TNode, string> getName,
            Func<TNode, string> getInitialPath,
            Func<TNode, bool> isHidden,
            Func<TNode, IList<TNode>> getChildren,
            Func<TNode, bool> hasAnyChild,
            Action<TNode, int, string> onEmit,
            Action<TNode> releaseNode = null,
            Func<bool> shouldStop = null)
        {
            var stats = new SubtreeSelectionStats();
            if (roots == null || roots.Count == 0)
                return stats;

            var isPenultimate = string.Equals(levelMode, SubtreeBoundingBoxExportRules.LevelModePenultimate, StringComparison.OrdinalIgnoreCase);
            var stack = new Stack<Frame<TNode>>();
            for (var i = roots.Count - 1; i >= 0; i--)
            {
                var root = roots[i];
                if (root == null)
                    continue;
                var initialPath = getInitialPath != null ? getInitialPath(root) : (getName(root) ?? string.Empty);
                stack.Push(new Frame<TNode>(root, 0, initialPath, isRoot: true));
            }

            while (stack.Count > 0)
            {
                if (shouldStop != null && shouldStop())
                {
                    stats.DeadlineTruncated = true;
                    break;
                }

                var frame = stack.Pop();
                var node = frame.Node;
                try
                {
                    stats.ScannedNodeCount++;
                    if (!includeHidden && isHidden != null && isHidden(node))
                    {
                        stats.SkippedHiddenCount++;
                        continue;
                    }

                    if (!isPenultimate)
                    {
                        if (frame.Depth >= targetDepth)
                        {
                            if (!TryEmit(node, frame.Depth, frame.Path, maxItems, onEmit, stats))
                                break;
                            continue;
                        }

                        var children = getChildren(node);
                        if (children == null || children.Count == 0)
                        {
                            if (!TryEmit(node, frame.Depth, frame.Path, maxItems, onEmit, stats))
                                break;
                            continue;
                        }

                        for (var i = children.Count - 1; i >= 0; i--)
                        {
                            var child = children[i];
                            if (child == null)
                                continue;
                            var childPath = JoinPath(frame.Path, getName(child));
                            stack.Push(new Frame<TNode>(child, frame.Depth + 1, childPath, isRoot: false));
                        }
                    }
                    else
                    {
                        var children = getChildren(node);
                        if (children == null || children.Count == 0)
                        {
                            if (!TryEmit(node, frame.Depth, frame.Path, maxItems, onEmit, stats))
                                break;
                            continue;
                        }

                        var containers = new List<TNode>();
                        var leaves = new List<TNode>();
                        for (var i = 0; i < children.Count; i++)
                        {
                            var child = children[i];
                            if (child == null)
                                continue;
                            if (!includeHidden && isHidden != null && isHidden(child))
                            {
                                stats.SkippedHiddenCount++;
                                if (releaseNode != null)
                                    releaseNode(child);
                                continue;
                            }

                            if (hasAnyChild(child))
                                containers.Add(child);
                            else
                                leaves.Add(child);
                        }

                        if (containers.Count == 0)
                        {
                            if (leaves.Count > 0)
                            {
                                var emittedOk = TryEmit(node, frame.Depth, frame.Path, maxItems, onEmit, stats);
                                for (var i = 0; i < leaves.Count; i++)
                                {
                                    if (releaseNode != null)
                                        releaseNode(leaves[i]);
                                }
                                if (!emittedOk)
                                    break;
                            }
                        }
                        else
                        {
                            var truncated = false;
                            for (var i = 0; i < leaves.Count; i++)
                            {
                                var leaf = leaves[i];
                                if (!truncated)
                                {
                                    var leafPath = JoinPath(frame.Path, getName(leaf));
                                    if (!TryEmit(leaf, frame.Depth + 1, leafPath, maxItems, onEmit, stats))
                                        truncated = true;
                                }
                                if (releaseNode != null)
                                    releaseNode(leaf);
                            }

                            if (truncated)
                            {
                                for (var i = 0; i < containers.Count; i++)
                                {
                                    if (releaseNode != null)
                                        releaseNode(containers[i]);
                                }
                                break;
                            }

                            for (var i = containers.Count - 1; i >= 0; i--)
                            {
                                var container = containers[i];
                                var containerPath = JoinPath(frame.Path, getName(container));
                                stack.Push(new Frame<TNode>(container, frame.Depth + 1, containerPath, isRoot: false));
                            }
                        }
                    }
                }
                finally
                {
                    if (!frame.IsRoot && releaseNode != null)
                        releaseNode(node);
                }
            }

            // Release any remaining unvisited stack frames on early stop.
            while (stack.Count > 0)
            {
                var pending = stack.Pop();
                if (!pending.IsRoot && releaseNode != null)
                    releaseNode(pending.Node);
            }

            return stats;
        }

        private static bool TryEmit<TNode>(
            TNode node,
            int depth,
            string path,
            int maxItems,
            Action<TNode, int, string> onEmit,
            SubtreeSelectionStats stats)
        {
            if (stats.EmittedCount >= maxItems)
            {
                stats.ItemsTruncated = true;
                return false;
            }
            stats.EmittedCount++;
            onEmit(node, depth, path);
            return true;
        }

        private static string JoinPath(string parentPath, string childName)
        {
            var name = (childName ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(parentPath))
                return name;
            if (string.IsNullOrEmpty(name))
                return parentPath;
            return parentPath + " / " + name;
        }

        private struct Frame<TNode>
        {
            public Frame(TNode node, int depth, string path, bool isRoot)
            {
                Node = node;
                Depth = depth;
                Path = path;
                IsRoot = isRoot;
            }

            public TNode Node;
            public int Depth;
            public string Path;
            public bool IsRoot;
        }
    }
}
