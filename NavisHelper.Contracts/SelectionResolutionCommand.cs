using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class SelectionResolutionRequest
    {
        public string Mode { get; set; }
        public bool Apply { get; set; }
    }

    public sealed class SelectionResolutionResponse
    {
        public string Requested { get; set; }
        public string Before { get; set; }
        public string Effective { get; set; }
        public string Status { get; set; }
    }

    public static class SelectionResolutionCommand
    {
        private static readonly Dictionary<string, string> Modes = new Dictionary<string, string>
        {
            ["file"] = "Model",
            ["layer"] = "Layer",
            ["first_object"] = "FirstObject",
            ["last_unique"] = "LastUnique",
            ["last_object"] = "LastComposite",
            ["geometry"] = "Geometry"
        };

        private static string Decode(string value) => Modes.FirstOrDefault(p => p.Value == value).Key ?? "other:" + value;

        public static SelectionResolutionResponse Run(SelectionResolutionRequest request, Func<string> read, Action<string> set, Func<bool> stop)
        {
            var mode = request?.Mode?.Trim().ToLowerInvariant();
            if (mode == null || (mode != "get" && !Modes.ContainsKey(mode)) || (mode == "get" && request.Apply))
                throw new ArgumentException("Choose get without apply or one of the six resolution modes.");
            if (stop()) throw new OperationCanceledException();
            var before = Decode(read());
            var result = new SelectionResolutionResponse
            {
                Requested = mode, Before = before, Effective = before, Status = mode == "get" ? "current" : "preview"
            };
            if (request.Apply)
            {
                if (stop()) throw new OperationCanceledException();
                try
                {
                    set(Modes[mode]);
                    result.Effective = Decode(read());
                    result.Status = result.Effective == mode ? "confirmed" : "mismatch";
                }
                catch (Exception)
                {
                    result.Effective = null;
                    result.Status = "uncertain";
                }
            }
            return result;
        }
    }
}
