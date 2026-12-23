using System;

namespace NavisHelper.Agent.Contracts
{
    public sealed class ResetItemOverridesRequest
    {
        public string Operation { get; set; }
        public string Scope { get; set; }
        public bool Apply { get; set; }
    }

    public sealed class ResetItemOverridesResponse
    {
        public string Operation { get; set; }
        public string Scope { get; set; }
        public int? SelectionCount { get; set; }
        public bool Applied { get; set; }
    }

    public sealed class ResetItemValidationException : ArgumentException
    {
        public ResetItemValidationException(string message) : base(message) { }
    }

    public static class ResetItemOverridesCommand
    {
        public static ResetItemOverridesResponse Run(ResetItemOverridesRequest request, int count, Func<bool> stop,
            Action<Action> transaction, Action allTransforms, Action selectionTransforms, Action allLinks, Action<int> itemLinks)
        {
            var operation = request?.Operation?.Trim().ToLowerInvariant();
            var scope = request?.Scope?.Trim().ToLowerInvariant();
            if (operation != "transforms" && operation != "hyperlinks")
                throw new ResetItemValidationException("Choose transforms or hyperlinks.");
            if (scope != "selection" && scope != "document")
                throw new ResetItemValidationException("Specify selection or document explicitly.");
            var selected = scope == "selection";
            if (selected && count < 1)
                throw new ResetItemValidationException("Select at least one item first.");
            if (selected && operation == "hyperlinks" && count > 5000)
                throw new ResetItemValidationException("Select at most 5000 items per hyperlink reset.");

            void Check()
            {
                if (stop()) throw new OperationCanceledException();
            }

            Check();
            if (request.Apply)
            {
                transaction(() =>
                {
                    Check();
                    if (operation == "transforms")
                    {
                        if (selected) selectionTransforms();
                        else allTransforms();
                    }
                    else if (selected)
                    {
                        for (var i = 0; i < count; i++)
                        {
                            Check();
                            itemLinks(i);
                        }
                    }
                    else allLinks();
                    Check();
                });
            }
            return new ResetItemOverridesResponse
            {
                Operation = operation, Scope = scope, Applied = request.Apply,
                SelectionCount = selected ? (int?)count : null
            };
        }
    }
}
