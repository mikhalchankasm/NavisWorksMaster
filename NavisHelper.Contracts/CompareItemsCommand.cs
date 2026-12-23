using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class CompareItemsRequest
    {
        public string LeftHandle { get; set; }
        public string RightHandle { get; set; }
        public string MatchBy { get; set; }
        public string[] Compare { get; set; }
        public string Select { get; set; }
        public bool Apply { get; set; }
    }

    public sealed class CompareItemsResponse
    {
        public int[] Matched { get; set; }
        public int[] Unmatched { get; set; }
        public int[] Different { get; set; }
        public int? Selected { get; set; }
        public string[] Criteria { get; set; }
        public string MatchBy { get; set; }
    }

    public static class CompareItemsCommand
    {
        public static string[] Validate(CompareItemsRequest request)
        {
            if (string.IsNullOrWhiteSpace(request?.LeftHandle) || string.IsNullOrWhiteSpace(request.RightHandle) ||
                request.LeftHandle == request.RightHandle)
                throw new ArgumentException("Provide two distinct current match handles.");
            if (request.MatchBy != "name" && request.MatchBy != "unique_id" && request.MatchBy != "geometry")
                throw new ArgumentException("Choose name, unique_id or geometry as the matching rule.");
            if (request.Select != "none" && request.Select != "different" && request.Select != "unmatched")
                throw new ArgumentException("Choose none, different or unmatched.");
            if (request.Apply && request.Select == "none")
                throw new ArgumentException("Specify an explicit selection target to apply.");
            string[] allowed = { "geometry", "properties", "name", "type", "transform", "material" };
            var criteria = request.Compare ?? new[] { "geometry", "properties" };
            if (criteria.Length < 1 || criteria.Length > allowed.Length || criteria.Any(c => !allowed.Contains(c)) ||
                criteria.Distinct().Count() != criteria.Length)
                throw new ArgumentException("Specify distinct supported comparison criteria.");
            return criteria;
        }

        public static T Resolve<T>(IList<T> values) where T : class
        {
            if (values == null || values.Count != 1 || values[0] == null)
                throw new ArgumentException("Each handle must resolve to a single model item.");
            return values[0];
        }

        public static int? Select(bool apply, long count, Func<bool> stop, Func<int> replace)
        {
            if (stop()) throw new OperationCanceledException();
            if (!apply) return null;
            if (count < 1 || count > 5000)
                throw new ArgumentException("Selection requires 1 to 5000 results. Previous selection unchanged.");
            return replace();
        }
    }
}
