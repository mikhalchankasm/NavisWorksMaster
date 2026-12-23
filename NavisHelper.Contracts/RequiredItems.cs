using System;

namespace NavisHelper.Agent.Contracts
{
    public sealed class RequiredItemsRequest
    {
        public string Operation { get; set; }
        public bool Apply { get; set; }
    }

    public sealed class RequiredItemsResponse
    {
        public string Operation { get; set; }
        public string Scope { get; set; }
        public int SelectedItemCount { get; set; }
        public bool Apply { get; set; }
    }

    public sealed class RequiredItemsValidationException : Exception
    {
        public string Code { get; }

        internal RequiredItemsValidationException(string code, string message) : base(message)
        {
            Code = code;
        }
    }

    public static class RequiredItemsCommand
    {
        public static RequiredItemsResponse Execute(RequiredItemsRequest request, int selectedCount,
            Func<bool> shouldStop, Action<bool> setRequired, Action resetAll)
        {
            var operation = request?.Operation?.Trim().ToLowerInvariant();
            if (operation != "set" && operation != "clear" && operation != "reset_all")
                throw new RequiredItemsValidationException(ErrorCodes.SchemaViolation, "operation must be set, clear or reset_all.");
            bool global = operation == "reset_all";
            if (!global && selectedCount == 0)
                throw new RequiredItemsValidationException(ErrorCodes.NoSelection, "There is no active selection.");

            var response = new RequiredItemsResponse
            {
                Operation = operation,
                Scope = global ? "document" : "selection",
                SelectedItemCount = selectedCount,
                Apply = request.Apply,
            };
            if (!request.Apply)
                return response;

            if (shouldStop())
                throw new OperationCanceledException();
            if (global)
                resetAll();
            else
                setRequired(operation == "set");
            return response;
        }
    }
}
