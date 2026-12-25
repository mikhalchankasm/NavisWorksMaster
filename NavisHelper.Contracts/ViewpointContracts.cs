using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public sealed class CurrentViewpointInfoRequest
    {
    }

    public sealed class CurrentViewpointInfoResponse
    {
        public bool HasActiveView { get; set; }
        public bool HasCurrentViewpoint { get; set; }
        public Point3Info Position { get; set; }
        public RotationInfo Rotation { get; set; }
        public Dictionary<string, string> Properties { get; set; } = new Dictionary<string, string>();
    }

    public sealed class RotationInfo
    {
        public double A { get; set; }
        public double B { get; set; }
        public double C { get; set; }
        public double D { get; set; }
    }

    public sealed class ListSavedViewpointsRequest
    {
        public int? Limit { get; set; }
        public bool? IncludeItemIds { get; set; }
        public bool? IncludeAudit { get; set; }
        public bool? IncludeComments { get; set; }
        public string CommentContains { get; set; }
        public string CommentId { get; set; }
        public int? Offset { get; set; }
    }

    public sealed class ListSavedViewpointsResponse
    {
        public int TotalItemCount { get; set; }
        public int? MatchedItemCount { get; set; }
        public int ReturnedItemCount { get; set; }
        public bool Truncated { get; set; }
        public int? Offset { get; set; }
        public int? NextOffset { get; set; }
        public List<SavedViewpointItemInfo> Items { get; set; } = new List<SavedViewpointItemInfo>();
    }

    public sealed class SavedViewpointItemInfo
    {
        public string StableItemId { get; set; }
        public string ItemId { get; set; }
        public string Name { get; set; }
        public string Path { get; set; }
        public string ParentPath { get; set; }
        public string Type { get; set; }
        public int Depth { get; set; }
        public int Index { get; set; }
        public int ChildCount { get; set; }
        public bool? ContainsVisibilityOverrides { get; set; }
        public bool? ContainsAppearanceOverrides { get; set; }
        public SavedViewpointAuditInfo Audit { get; set; }
        public SavedViewpointCommentsInfo Comments { get; set; }
    }

    public sealed class SavedViewpointCommentsInfo
    {
        public int TotalCount { get; set; }
        public int MatchedCount { get; set; }
        public int ReturnedCount { get; set; }
        public bool Truncated { get; set; }
        public List<SavedViewpointCommentInfo> Items { get; set; } = new List<SavedViewpointCommentInfo>();
    }

    public sealed class SavedViewpointCommentInfo
    {
        public string Id { get; set; }
        public string Author { get; set; }
        public string Body { get; set; }
        public string Status { get; set; }
        public bool Truncated { get; set; }
    }

    public sealed class SavedViewpointAuditInfo
    {
        public Point3Info Position { get; set; }
        public string Projection { get; set; }
        public double? HeightField { get; set; }
        public bool? ClippingEnabled { get; set; }
        public string ClippingMode { get; set; }
        public string MarkupStatus { get; set; } = "unavailable";
        public int? ArrowCount { get; set; }
        public int? RectangleCount { get; set; }
        public int? OtherMarkupCount { get; set; }
    }

    public sealed class SavedViewpointsExportRequest
    {
        public string OutputPath { get; set; }
        public string Format { get; set; }
        public bool? IncludeItemIds { get; set; }
        public bool? Overwrite { get; set; }
    }

    public sealed class SavedViewpointsExportResponse
    {
        public string OutputPath { get; set; }
        public string Format { get; set; }
        public int ExportedItemCount { get; set; }
        public int FolderCount { get; set; }
        public int ViewpointCount { get; set; }
        public bool Written { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class SavedViewpointsImportRequest
    {
        public string InputPath { get; set; }
        public string TargetFolderPath { get; set; }
        public bool? PreserveXmlFolders { get; set; }
        public int? PreviewLimit { get; set; }
        public bool? Apply { get; set; }
        public bool? UpdateClashStatus { get; set; }
    }

    public sealed class SavedViewpointsImportResponse
    {
        public string Format { get; set; } = "xml";
        public int BcfTopicCount { get; set; }
        public int UpdatedClashStatusCount { get; set; }
        public int UnmatchedClashStatusCount { get; set; }
        public bool Apply { get; set; }
        public string InputPath { get; set; }
        public string TargetFolderPath { get; set; }
        public bool PreserveXmlFolders { get; set; }
        public bool TargetFolderExists { get; set; }
        public int? CreatedFolderCount { get; set; }
        public int ParsedFolderCount { get; set; }
        public int ParsedViewpointCount { get; set; }
        public int ImportedViewpointCount { get; set; }
        public int SkippedItemCount { get; set; }
        public bool Truncated { get; set; }
        public bool? Changed { get; set; }
        public List<SavedViewpointsImportItem> Items { get; set; } = new List<SavedViewpointsImportItem>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class SavedViewpointsImportItem
    {
        public string Type { get; set; }
        public string Name { get; set; }
        public string SourcePath { get; set; }
        public string TargetPath { get; set; }
        public bool Imported { get; set; }
        public string Warning { get; set; }
    }

    public sealed class SavedViewpointsManageRequest
    {
        public string Operation { get; set; }
        public string PathOrName { get; set; }
        public string ItemId { get; set; }
        public int? Occurrence { get; set; }
        public string Name { get; set; }
        public string NewName { get; set; }
        public string TargetFolderPath { get; set; }
        public bool? Apply { get; set; }
        public bool? AllowDeleteNonEmptyFolder { get; set; }
        public List<SavedViewpointsManageTarget> Items { get; set; } = new List<SavedViewpointsManageTarget>();
    }

    public sealed class SavedViewpointsManageTarget
    {
        public string PathOrName { get; set; }
        public string ItemId { get; set; }
        public int? Occurrence { get; set; }
        public string NewName { get; set; }
    }

    public sealed class SavedViewpointsManageResponse
    {
        public bool Apply { get; set; }
        public string Operation { get; set; }
        public string Name { get; set; }
        public string NewName { get; set; }
        public string Path { get; set; }
        public string NewPath { get; set; }
        public string TargetFolderPath { get; set; }
        public string Type { get; set; }
        public int MatchedItemCount { get; set; }
        public bool TargetFolderExists { get; set; }
        public int? CreatedFolderCount { get; set; }
        public bool? Changed { get; set; }
        public int DeletedItemCount { get; set; }
        public int PlannedRenameCount { get; set; }
        public int RenamedItemCount { get; set; }
        public int UnchangedItemCount { get; set; }
        public List<SavedViewpointsManageItemResponse> Items { get; set; } = new List<SavedViewpointsManageItemResponse>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class SavedViewpointsManageItemResponse
    {
        public string ItemId { get; set; }
        public string Name { get; set; }
        public string Path { get; set; }
        public string Type { get; set; }
        public bool Deleted { get; set; }
        public string NewName { get; set; }
        public string NewPath { get; set; }
        public bool Renamed { get; set; }
    }

    public sealed class SavedViewpointsReorderRequest
    {
        public string FolderPath { get; set; }
        public string ItemId { get; set; }
        public bool? Recursive { get; set; }
        public bool? FoldersFirst { get; set; }
        public bool? Apply { get; set; }
    }

    public sealed class SavedViewpointsReorderResponse
    {
        public bool Apply { get; set; }
        public string FolderPath { get; set; }
        public bool Recursive { get; set; }
        public bool FoldersFirst { get; set; }
        public int ProcessedFolderCount { get; set; }
        public int ReorderedFolderCount { get; set; }
        public int MovedItemCount { get; set; }
        public bool? Changed { get; set; }
        public List<SavedViewpointsReorderFolderPlan> Folders { get; set; } = new List<SavedViewpointsReorderFolderPlan>();
    }

    public sealed class SavedViewpointsReorderFolderPlan
    {
        public string FolderPath { get; set; }
        public int ChildCount { get; set; }
        public bool WouldChange { get; set; }
        public List<string> Before { get; set; } = new List<string>();
        public List<string> After { get; set; } = new List<string>();
    }

    public sealed class ActivateSavedViewpointRequest
    {
        public string PathOrName { get; set; }
        public bool? Apply { get; set; }
    }

    public sealed class ActivateSavedViewpointResponse
    {
        public bool Apply { get; set; }
        public bool Applied { get; set; }
        public string Name { get; set; }
        public string Path { get; set; }
        public string Type { get; set; }
        public bool? Activated { get; set; }
        public string Message { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class BoundingBoxInfo
    {
        public Point3Info Min { get; set; }
        public Point3Info Max { get; set; }
        public Point3Info Center { get; set; }
        public Point3Info Size { get; set; }
    }

    public sealed class Point3Info
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
    }

    public sealed class CreateViewpointRequest
    {
        public string Name { get; set; }
        public string FolderPath { get; set; }
        public bool? SaveAppearanceOverrides { get; set; }
        public bool? UpdateExisting { get; set; }
        public bool? HighlightSelection { get; set; }
        public List<double> HighlightColor { get; set; }
        public bool? Apply { get; set; }
    }

    public sealed class CreateViewpointResponse
    {
        public bool Apply { get; set; }
        public bool Applied { get; set; }
        public string Name { get; set; }
        public string FolderPath { get; set; }
        public bool NameConflict { get; set; }
        public bool FolderExists { get; set; }
        public int? CreatedFolderCount { get; set; }
        public bool? Created { get; set; }
        public bool? Updated { get; set; }
        public bool SavedAppearanceOverrides { get; set; }
        public int HighlightedItemCount { get; set; }
        public string Message { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public static class ViewpointUpdateRules
    {
        // Used for each folder segment and the final name; never fall back to a global name search.
        public static int FindUniqueExactIndex(IList<string> names, string name, out string errorCode)
        {
            var match = -1;
            errorCode = null;
            for (var index = 0; index < names.Count; index++)
            {
                if (!string.Equals(names[index], name, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (match >= 0)
                {
                    errorCode = ErrorCodes.SavedItemAmbiguous;
                    return -1;
                }
                match = index;
            }
            if (match < 0)
                errorCode = ErrorCodes.SavedViewpointNotFound;
            return match;
        }
    }

    public static class ViewpointHighlightRules
    {
        public static double[] ResolveRgb(IList<double> color)
        {
            if (color == null || color.Count == 0)
                return new[] { 1.0, 0.0, 0.0 };

            if (color.Count != 3)
                throw new ArgumentException("highlightColor must contain exactly 3 RGB values in the range 0..1.");

            var rgb = new double[3];
            for (var i = 0; i < 3; i++)
            {
                var value = color[i];
                if (double.IsNaN(value) || double.IsInfinity(value) || value < 0.0 || value > 1.0)
                    throw new ArgumentException("highlightColor components must be finite values in the range 0..1.");
                rgb[i] = value;
            }
            return rgb;
        }
    }
}
