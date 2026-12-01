using System;
using System.Diagnostics;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.Agent.Services
{
    internal sealed class DocumentRefreshService
    {
        public RefreshDocumentResponse Refresh(Document document, RefreshDocumentRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (request == null)
                throw new ArgumentNullException(nameof(request));

            var documentPath = document.FileName ?? string.Empty;
            var format = DocumentRefreshRules.DetectFormat(documentPath);
            var modelCountBefore = document.Models == null ? 0 : document.Models.Count;
            var timer = Stopwatch.StartNew();
            bool updated;
            try
            {
                updated = document.UpdateFiles();
            }
            catch (AgentCommandException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new AgentCommandException(
                    ErrorCodes.CommandFailed,
                    "Navisworks could not refresh the active document: " + ex.Message);
            }

            timer.Stop();
            var modelCountAfter = document.Models == null ? 0 : document.Models.Count;
            var response = new RefreshDocumentResponse
            {
                Updated = updated,
                DocumentPath = documentPath,
                Format = format,
                ModelCountBefore = modelCountBefore,
                ModelCountAfter = modelCountAfter,
                ElapsedMs = timer.ElapsedMilliseconds,
                Message = DocumentRefreshRules.BuildSummaryMessage(updated, documentPath, modelCountBefore, modelCountAfter),
            };

            var nwdWarning = DocumentRefreshRules.BuildStaticSnapshotWarning(format);
            if (!string.IsNullOrWhiteSpace(nwdWarning))
                response.Warnings.Add(nwdWarning);

            return response;
        }
    }
}
