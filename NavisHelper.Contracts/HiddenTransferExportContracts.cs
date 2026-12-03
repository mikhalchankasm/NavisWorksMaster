using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public static class HiddenTransferExportConstants
    {
        public const string PluginId = "NavisHelper.TransferExport.CBC";
        public const string Schema = "navishelper_hidden_transfer_export_v1";
        public const int Version = 1;
        public const int DefaultTimeoutSeconds = 300;
        public const int MinTimeoutSeconds = 30;
        public const int MaxTimeoutSeconds = 3600;
        public const int MaxTransitiveSetPasses = 16;
    }

    public sealed class HiddenTransferExportRequest
    {
        public string Schema { get; set; } = HiddenTransferExportConstants.Schema;
        public int Version { get; set; } = HiddenTransferExportConstants.Version;
        public bool ExportViewpoints { get; set; }
        public SavedViewpointsSnapshotExportRequest ViewpointsRequest { get; set; }
        public bool ExportSelectionSets { get; set; }
        public SelectionSetsSnapshotExportRequest SelectionSetsRequest { get; set; }
        public bool ExportClashTests { get; set; }
        public ClashTestsSnapshotExportRequest ClashTestsRequest { get; set; }
        public bool AutoExportReferencedSets { get; set; }
        public bool ReferencedSetsIncludeComments { get; set; } = true;
    }

    public sealed class HiddenTransferExportBundle
    {
        public string Schema { get; set; } = HiddenTransferExportConstants.Schema;
        public int Version { get; set; } = HiddenTransferExportConstants.Version;
        public string SourceDocument { get; set; }
        public SavedViewpointsSnapshotExportResponse Viewpoints { get; set; }
        public SelectionSetsSnapshotExportResponse SelectionSets { get; set; }
        public ClashTestsSnapshotExportResponse ClashTests { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public static class HiddenTransferExportHelper
    {
        public static string ValidateRequest(HiddenTransferExportRequest request)
        {
            if (request == null)
                return "Hidden transfer export request is required.";
            if (!string.Equals(request.Schema, HiddenTransferExportConstants.Schema, StringComparison.Ordinal))
                return "Unsupported hidden transfer export schema '" + (request.Schema ?? string.Empty) + "'.";
            if (request.Version != HiddenTransferExportConstants.Version)
                return "Unsupported hidden transfer export version " + request.Version + ".";
            if (!request.ExportViewpoints && !request.ExportSelectionSets && !request.ExportClashTests)
                return "Hidden transfer export request must enable at least one export target.";
            return null;
        }

        public static string ValidateBundle(HiddenTransferExportBundle bundle)
        {
            if (bundle == null)
                return "Hidden transfer export bundle is required.";
            if (!string.Equals(bundle.Schema, HiddenTransferExportConstants.Schema, StringComparison.Ordinal))
                return "Unsupported hidden transfer bundle schema '" + (bundle.Schema ?? string.Empty) + "'.";
            if (bundle.Version != HiddenTransferExportConstants.Version)
                return "Unsupported hidden transfer bundle version " + bundle.Version + ".";
            return null;
        }
    }
}
