namespace NavisHelper.Agent.Contracts
{
    public sealed class PrintCurrentViewRequest
    {
        public string PrinterName { get; set; }
        public bool Apply { get; set; }
        public string ConfirmedPrinterName { get; set; }
    }

    public sealed class PrintCurrentViewResponse
    {
        public string PrinterName { get; set; }
        public bool Apply { get; set; }
        // Submission only; neither successful return nor an exception proves page output.
        public string SubmissionState { get; set; }
    }
}
