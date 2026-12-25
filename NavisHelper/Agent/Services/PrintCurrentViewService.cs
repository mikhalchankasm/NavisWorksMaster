using System;
using System.Collections.Generic;
using System.Linq;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.Agent.Services
{
    internal sealed class PrintCurrentViewService
    {
        internal PrintCurrentViewResponse Execute(PrintCurrentViewRequest request, bool hasDocument, bool hasView,
            Func<IEnumerable<string>> installedPrinters, Action<string> submit)
        {
            if (!hasDocument) throw new ArgumentException(ErrorCodes.NoActiveDocument);
            if (!hasView) throw new ArgumentException(ErrorCodes.NoActiveView);
            var name = request?.PrinterName;
            if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.Any(char.IsControl))
                throw new ArgumentException("printerName must be an exact installed printer name.");
            var apply = request.Apply;
            if (apply && submit == null) throw new ArgumentNullException(nameof(submit));
            if (apply && !string.Equals(name, request.ConfirmedPrinterName, StringComparison.Ordinal))
                throw new ArgumentException("confirmedPrinterName must exactly match printerName when apply=true.");
            CheckDeadline();
            var matches = installedPrinters().Where(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1 || !string.Equals(matches[0], name, StringComparison.Ordinal))
                throw new ArgumentException("printerName is not an exact, unambiguous installed printer name.");
            var response = new PrintCurrentViewResponse { PrinterName = name, Apply = apply, SubmissionState = "preview" };
            CheckDeadline();
            if (!apply) return response;
            // Nothing fallible goes between this check and the single external effect. Never retry.
            try
            {
                submit(name);
                response.SubmissionState = "submitted";
            }
            catch (Exception)
            {
                response.SubmissionState = "unknown";
            }
            return response;
        }

        private static void CheckDeadline()
        {
            if (HostRequestDeadline.Current?.ShouldStop == true) throw new OperationCanceledException();
        }
    }
}
