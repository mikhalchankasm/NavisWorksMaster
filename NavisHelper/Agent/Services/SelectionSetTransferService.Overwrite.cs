using NavisHelper.Agent.Contracts;

namespace NavisHelper.Agent.Services
{
    internal sealed partial class SelectionSetTransferService
    {
        // The existing set stays, so references to it from the package keep resolving, as after a skip.
        private static void BlockOverwrite(
            SelectionSetsSnapshotImportResponse response,
            SelectionSetTransferNode node,
            string sourcePath,
            string targetPath,
            string what,
            int sourceCount,
            int conditionCount,
            int explicitCount,
            int needsRemapCount,
            int previewLimit)
        {
            var reason = TransferOverwriteGuard.Reason(what, sourceCount);
            response.FailedSetCount++;
            if (!string.IsNullOrEmpty(sourcePath))
                response.TransferredSetPaths[sourcePath] = targetPath;
            AddWarning(response.Warnings, "Set '" + targetPath + "': " + reason);
            AddPreview(response, node, targetPath, "blocked", conditionCount, explicitCount, 0, 0, needsRemapCount, reason, previewLimit);
        }
    }
}
