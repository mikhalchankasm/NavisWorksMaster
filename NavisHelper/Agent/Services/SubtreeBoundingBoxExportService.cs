using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Session;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    /// <summary>
    /// Exports bounding boxes of subtree elements at exact <c>depth</c> or
    /// <c>penultimate</c> (leaf-parent) level to an atomically verified UTF-8 BOM CSV (#556).
    /// </summary>
    internal sealed class SubtreeBoundingBoxExportService
    {
        private readonly SearchService _searchService;

        internal SubtreeBoundingBoxExportService(SearchService searchService)
        {
            _searchService = searchService ?? throw new ArgumentNullException(nameof(searchService));
        }

        public ExportSubtreeBoundingBoxesResponse Execute(
            Document document,
            ExportSubtreeBoundingBoxesRequest request,
            MatchSessionStore sessionStore)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (sessionStore == null)
                throw new ArgumentNullException(nameof(sessionStore));

            request = request ?? new ExportSubtreeBoundingBoxesRequest();
            var error = SubtreeBoundingBoxExportRules.Describe(request);
            if (error != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, error);

            var outputPath = Path.GetFullPath(request.OutputPath.Trim());
            var levelMode = SubtreeBoundingBoxExportRules.NormalizeLevelMode(request.LevelMode);
            var depth = request.Depth.GetValueOrDefault(1);
            var includeHidden = request.IncludeHidden.GetValueOrDefault(true);
            var maxItems = SubtreeBoundingBoxExportRules.ClampMaxItems(request.MaxItems);
            var overwrite = request.Overwrite == true;
            var apply = request.Apply == true;

            var roots = new List<ModelItem>();
            string resolvedRootPath;
            if (!string.IsNullOrWhiteSpace(request.RootMatchHandle) || !string.IsNullOrWhiteSpace(request.RootPath))
            {
                var singleRoot = _searchService.ResolveSingleItem(document, request.RootMatchHandle, request.RootPath, sessionStore);
                roots.Add(singleRoot);
                resolvedRootPath = SearchService.PrintItemPath(singleRoot);
            }
            else
            {
                if (document.Models != null)
                {
                    foreach (Model model in document.Models)
                    {
                        if (model?.RootItem != null)
                            roots.Add(model.RootItem);
                    }
                }
                resolvedRootPath = "<all_model_roots>";
            }

            var response = new ExportSubtreeBoundingBoxesResponse
            {
                Applied = apply,
                OutputPath = outputPath,
                RootPath = resolvedRootPath,
                LevelMode = levelMode,
                Depth = depth,
                Units = document.Units.ToString(),
            };

            if (!apply)
            {
                response.Message = File.Exists(outputPath) && !overwrite
                    ? "Dry-run only. The file exists; pass overwrite=true with apply=true to replace it."
                    : "Dry-run only. Pass apply=true to walk the subtree and write the CSV file.";
                return response;
            }

            if (File.Exists(outputPath) && !overwrite)
                throw new AgentCommandException(ErrorCodes.CommandFailed, "Output file already exists: " + outputPath + ". Pass overwrite=true to replace it.");

            var csv = new StringBuilder();
            csv.Append('\uFEFF');
            csv.Append(SubtreeBoundingBoxExportRules.Header).Append("\r\n");

            var sourceFilesByRootKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var itemIndex = 0;

            using (var failures = new CatchFailureSummary("Subtree bbox export cleanup", "Export"))
            {
                var stats = SubtreeBoundingBoxSelector.Select(
                    roots,
                    levelMode,
                    depth,
                    includeHidden,
                    maxItems,
                    GetNodeName,
                    SearchService.PrintItemPath,
                    item => item != null && item.IsHidden,
                    item => EnumerateChildrenSafe(item, failures),
                    item => HasAnyChild(item, failures),
                    (item, nodeDepth, path) =>
                    {
                        itemIndex++;
                        var sourceFile = ResolveSourceFileCached(item, path, sourceFilesByRootKey);
                        var boxInfo = ReadBoundingBoxAndDispose(item, failures);
                        if (boxInfo == null)
                            response.ItemsWithoutBoxCount++;

                        csv.Append(SubtreeBoundingBoxExportRules.Row(
                            itemIndex,
                            nodeDepth,
                            GetNodeName(item),
                            path,
                            sourceFile,
                            boxInfo)).Append("\r\n");
                    },
                    item => DisposeItem(item, failures),
                    () =>
                    {
                        var deadline = HostRequestDeadline.Current;
                        return deadline != null && deadline.Expired;
                    });

                response.ExportedItemCount = stats.EmittedCount;
                response.ScannedNodeCount = stats.ScannedNodeCount;
                response.SkippedHiddenCount = stats.SkippedHiddenCount;
                response.ItemsTruncated = stats.ItemsTruncated;
                response.DeadlineTruncated = stats.DeadlineTruncated;
            }

            if (response.ItemsTruncated)
                response.Warnings.Add("Export stopped at maxItems=" + maxItems + "; narrow the root or increase maxItems.");
            if (response.DeadlineTruncated)
                response.Warnings.Add("Export stopped at the host request deadline; narrow the root or pass background=true.");

            var artifact = VerifiedFileArtifactWriter.WriteUtf8(outputPath, csv.ToString(), overwrite);
            response.OutputPath = artifact.OutputPath;
            response.FileSizeBytes = artifact.BytesWritten;
            response.Sha256 = artifact.Sha256;
            response.Message = "Subtree bounding boxes written.";
            return response;
        }

        private static string ResolveSourceFileCached(
            ModelItem item,
            string fullPath,
            IDictionary<string, string> cache)
        {
            // Cache key uses first two path segments (covers both NWF root and NWD child RVM).
            var key = ExtractRootCacheKey(fullPath);
            string cached;
            if (!string.IsNullOrEmpty(key) && cache.TryGetValue(key, out cached))
                return cached;

            var value = DocumentCommandService.TryGetSourceFile(item);
            if (string.IsNullOrWhiteSpace(value) && item != null && item.Model != null)
            {
                value = !string.IsNullOrWhiteSpace(item.Model.SourceFileName)
                    ? item.Model.SourceFileName
                    : (item.Model.FileName ?? string.Empty);
            }
            value = value ?? string.Empty;
            if (!string.IsNullOrEmpty(key))
                cache[key] = value;
            return value;
        }

        private static string ExtractRootCacheKey(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath))
                return string.Empty;
            var firstSep = fullPath.IndexOf(" / ", StringComparison.Ordinal);
            if (firstSep < 0)
                return fullPath;
            var secondSep = fullPath.IndexOf(" / ", firstSep + 3, StringComparison.Ordinal);
            return secondSep < 0 ? fullPath : fullPath.Substring(0, secondSep);
        }

        private static BoundingBoxInfo ReadBoundingBoxAndDispose(ModelItem item, CatchFailureSummary failures)
        {
            if (item == null)
                return null;
            BoundingBox3D box = null;
            try
            {
                box = item.BoundingBox();
                if (box == null || box.IsEmpty || box.Min == null || box.Max == null)
                    return null;
                return new BoundingBoxInfo
                {
                    Min = new Point3Info { X = box.Min.X, Y = box.Min.Y, Z = box.Min.Z },
                    Max = new Point3Info { X = box.Max.X, Y = box.Max.Y, Z = box.Max.Z },
                };
            }
            catch (Exception ex)
            {
                failures.Record(ex);
                return null;
            }
            finally
            {
                if (box != null)
                {
                    try { box.Dispose(); }
                    catch (Exception ex) { failures.Record(ex); }
                }
            }
        }

        private static bool HasAnyChild(ModelItem item, CatchFailureSummary failures)
        {
            if (item == null)
                return false;
            var children = item.Children;
            if (children == null)
                return false;
            try
            {
                var enumerator = children.GetEnumerator();
                try
                {
                    if (!enumerator.MoveNext())
                        return false;
                    var first = enumerator.Current;
                    if (first != null)
                        DisposeItem(first, failures);
                    return true;
                }
                finally
                {
                    if (enumerator is IDisposable disposableEnum)
                    {
                        try { disposableEnum.Dispose(); }
                        catch (Exception ex) { failures.Record(ex); }
                    }
                }
            }
            finally
            {
                if (children is IDisposable disposableChildren)
                {
                    try { disposableChildren.Dispose(); }
                    catch (Exception ex) { failures.Record(ex); }
                }
            }
        }

        private static List<ModelItem> EnumerateChildrenSafe(ModelItem item, CatchFailureSummary failures)
        {
            var result = new List<ModelItem>();
            if (item == null)
                return result;
            var children = item.Children;
            if (children == null)
                return result;
            try
            {
                foreach (ModelItem child in children)
                {
                    if (child != null)
                        result.Add(child);
                }
            }
            finally
            {
                if (children is IDisposable disposable)
                {
                    try { disposable.Dispose(); }
                    catch (Exception ex) { failures.Record(ex); }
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

        private static void DisposeItem(ModelItem item, CatchFailureSummary failures)
        {
            if (item == null)
                return;
            try { item.Dispose(); }
            catch (Exception ex) { failures.Record(ex); }
        }
    }
}
