using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>
    /// Pure-C# helper for formatting item paths, resolving the appended model/file root
    /// (handling both NWF roots and federated NWD child models such as .rvm), and picking
    /// the best source file label for <c>clash_list_results</c>.
    /// </summary>
    public static class ClashResultItemContextHelper
    {
        public static string FormatPath(IList<string> pathSegments)
        {
            if (pathSegments == null || pathSegments.Count == 0)
                return string.Empty;

            var cleaned = new List<string>(pathSegments.Count);
            for (var i = 0; i < pathSegments.Count; i++)
            {
                var segment = (pathSegments[i] ?? string.Empty).Trim();
                if (segment.Length > 0)
                    cleaned.Add(segment);
            }

            return cleaned.Count == 0 ? string.Empty : string.Join(" / ", cleaned.ToArray());
        }

        public static string ResolveSourceFile(string ancestorSourceFile, string modelSourceFile, string modelFileName)
        {
            if (!string.IsNullOrWhiteSpace(ancestorSourceFile))
                return ancestorSourceFile.Trim();
            if (!string.IsNullOrWhiteSpace(modelSourceFile))
                return modelSourceFile.Trim();
            if (!string.IsNullOrWhiteSpace(modelFileName))
                return modelFileName.Trim();
            return string.Empty;
        }

        public static string ResolveRootName(IList<string> pathSegments, string modelRootName, string sourceFile)
        {
            var sourceFileName = GetPortableFileName(sourceFile);
            if (pathSegments != null && pathSegments.Count > 0)
            {
                var first = (pathSegments[0] ?? string.Empty).Trim();
                if (pathSegments.Count >= 2)
                {
                    var second = (pathSegments[1] ?? string.Empty).Trim();
                    if (second.Length > 0)
                    {
                        if (!string.IsNullOrEmpty(sourceFileName) &&
                            string.Equals(second, sourceFileName, StringComparison.OrdinalIgnoreCase))
                            return second;
                        if (IsContainerDocumentName(first))
                            return second;
                    }
                }

                if (first.Length > 0)
                    return first;
            }

            if (!string.IsNullOrWhiteSpace(modelRootName))
                return modelRootName.Trim();

            return sourceFileName;
        }

        public static string GetPortableFileName(string value)
        {
            var text = (value ?? string.Empty).Trim();
            if (text.Length == 0)
                return string.Empty;
            var index = Math.Max(text.LastIndexOf('/'), text.LastIndexOf('\\'));
            return index >= 0 && index + 1 < text.Length ? text.Substring(index + 1) : text;
        }

        private static bool IsContainerDocumentName(string name)
        {
            return name.EndsWith(".nwd", StringComparison.OrdinalIgnoreCase) ||
                   name.EndsWith(".nwf", StringComparison.OrdinalIgnoreCase);
        }
    }
}
