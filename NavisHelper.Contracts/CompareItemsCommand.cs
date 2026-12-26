using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Security.Cryptography;

namespace NavisHelper.Agent.Contracts
{
    public sealed class CompareItemsRequest
    {
        public string LeftHandle { get; set; }
        public string RightHandle { get; set; }
        public bool UseSelection { get; set; }
        public int? LeftRootIndex { get; set; }
        public int? RightRootIndex { get; set; }
        public string ResultKind { get; set; } = "none";
        public string Side { get; set; } = "left";
        public int Offset { get; set; }
        public int PageSize { get; set; } = 100;
        public string Fingerprint { get; set; }
        public string MatchBy { get; set; }
        public string[] Compare { get; set; }
        public string Select { get; set; }
        public bool Apply { get; set; }
        public OpeningReviewRequest OpeningReview { get; set; }
    }

    public sealed class CompareItemsResponse
    {
        public OpeningReviewRow[] Openings { get; set; }
        public int[] Matched { get; set; }
        public int[] Unmatched { get; set; }
        public int[] Different { get; set; }
        public int? Selected { get; set; }
        public string[] Criteria { get; set; }
        public string MatchBy { get; set; }
        public CompareItemRow Left { get; set; }
        public CompareItemRow Right { get; set; }
        public CompareItemRow[] Rows { get; set; }
        public string Fingerprint { get; set; }
        public string ResultKind { get; set; }
        public string Side { get; set; }
        public int? Total { get; set; }
        public int? NextOffset { get; set; }
        public bool Truncated { get; set; }
    }

    public sealed class CompareItemRow
    {
        public string Identifier { get; set; }
        public string Name { get; set; }
        public string Handle { get; set; }
    }

    public static class CompareItemsCommand
    {
        public static string[] Validate(CompareItemsRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            bool handles = !string.IsNullOrWhiteSpace(request.LeftHandle) || !string.IsNullOrWhiteSpace(request.RightHandle);
            bool roots = request.LeftRootIndex.HasValue || request.RightRootIndex.HasValue;
            if (request.OpeningReview != null)
            {
                if (handles || roots || request.UseSelection || request.Apply || request.Select != "none" ||
                    request.MatchBy != "name" || request.Compare != null || request.Side != "left" || request.ResultKind != "none" ||
                    request.Offset != 0 || request.PageSize != 100 || request.Fingerprint != null)
                    throw new ArgumentException("Opening inventories cannot be combined with native comparison or selection inputs.");
                return Array.Empty<string>();
            }
            if ((handles ? 1 : 0) + (roots ? 1 : 0) + (request.UseSelection ? 1 : 0) != 1 ||
                (handles && (string.IsNullOrWhiteSpace(request.LeftHandle) || string.IsNullOrWhiteSpace(request.RightHandle) ||
                    string.Equals(request.LeftHandle, request.RightHandle, StringComparison.OrdinalIgnoreCase))) ||
                (roots && (!request.LeftRootIndex.HasValue || !request.RightRootIndex.HasValue ||
                    request.LeftRootIndex < 0 || request.RightRootIndex < 0 || request.LeftRootIndex == request.RightRootIndex)))
                throw new ArgumentException("Choose distinct handles, distinct root indices, or useSelection exclusively.");
            if (request.MatchBy != "name" && request.MatchBy != "unique_id" && request.MatchBy != "geometry")
                throw new ArgumentException("Choose name, unique_id or geometry as the matching rule.");
            if (request.Select != "none" && request.Select != "different" && request.Select != "unmatched")
                throw new ArgumentException("Choose none, different or unmatched.");
            if (request.Apply && (request.Select == "none" || request.ResultKind != "none"))
                throw new ArgumentException("Apply requires a selection target and a separate, non-paged call.");
            if ((request.ResultKind != "none" && request.ResultKind != "different" && request.ResultKind != "unmatched") ||
                (request.Side != "left" && request.Side != "right") || request.Offset < 0 || request.PageSize < 1 || request.PageSize > 200 ||
                (request.ResultKind == "none" && (request.Offset > 0 || !string.IsNullOrEmpty(request.Fingerprint))) ||
                (request.Offset > 0 && string.IsNullOrWhiteSpace(request.Fingerprint)))
                throw new ArgumentException("Choose a result kind and side, pageSize 1..200, and a fingerprint for continuation.");
            string[] allowed = { "geometry", "properties", "name", "type", "transform", "material" };
            var criteria = request.Compare ?? new[] { "geometry", "properties" };
            if (criteria.Length < 1 || criteria.Length > allowed.Length || criteria.Any(c => !allowed.Contains(c)) ||
                criteria.Distinct().Count() != criteria.Length)
                throw new ArgumentException("Specify distinct supported comparison criteria.");
            return criteria;
        }

        public static T[] Inputs<T>(CompareItemsRequest request, IList<T> selection, int rootCount,
            Func<int, T> root, Func<string, T> handle) where T : class
        {
            Validate(request);
            if (request.UseSelection && (selection == null || selection.Count != 2))
                throw new ArgumentException("Select exactly two distinct items.");
            if (request.LeftRootIndex >= rootCount || request.RightRootIndex >= rootCount)
                throw new ArgumentException("Root index is outside the active document.Models collection.");
            var pair = request.UseSelection ? selection.ToArray() : request.LeftRootIndex.HasValue
                ? new[] { root(request.LeftRootIndex.Value), root(request.RightRootIndex.Value) }
                : new[] { handle(request.LeftHandle), handle(request.RightHandle) };
            if (pair.Any(x => x == null) || Equals(pair[0], pair[1]))
                throw new ArgumentException("The inputs must resolve to two distinct current items.");
            return pair;
        }

        public static string Digest(IEnumerable<string> fields)
        {
            using (var hash = SHA256.Create())
            using (var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write))
            using (var writer = new BinaryWriter(stream))
            {
                foreach (var field in fields) writer.Write(field ?? "");
                writer.Flush();
                stream.FlushFinalBlock();
                return BitConverter.ToString(hash.Hash).Replace("-", "");
            }
        }

        public static void Inspect(CompareItemsRequest request, CompareItemsResponse response, IEnumerable<string> inputIdentity,
            Func<int, int, string> identifier, Func<int, int, CompareItemRow> row)
        {
            var criteria = Validate(request);
            if (request.ResultKind == "none") return;
            var counts = response.Matched.Concat(response.Different).Concat(response.Unmatched).ToArray();
            var stamps = inputIdentity.ToArray();
            var fields = new[] { response.Left.Identifier, response.Right.Identifier, request.MatchBy, string.Join(",", criteria), stamps.Length.ToString() }
                .Concat(new[] { request.ResultKind, request.Side }).Concat(stamps).Concat(Enumerable.Range(0, 6).SelectMany(group =>
                    new[] { counts[group].ToString() }.Concat(Enumerable.Range(0, counts[group]).Select(i => identifier(group, i)))));
            int selected = (request.ResultKind == "different" ? 2 : 4) + (request.Side == "right" ? 1 : 0);
            Page(request, response, Digest(fields), counts[selected], i => row(selected, i));
        }

        private static void Page(CompareItemsRequest request, CompareItemsResponse response, string fingerprint,
            int count, Func<int, CompareItemRow> row)
        {
            Validate(request);
            if (!string.IsNullOrEmpty(request.Fingerprint) && request.Fingerprint != fingerprint)
                throw new InvalidOperationException("Comparison results changed; restart from offset zero without a fingerprint.");
            if (request.Offset > count) throw new ArgumentException("Offset exceeds the result count.");
            int take = Math.Min(request.PageSize, count - request.Offset);
            response.Rows = Enumerable.Range(request.Offset, take).Select(row).ToArray();
            response.Fingerprint = fingerprint;
            response.ResultKind = request.ResultKind;
            response.Side = request.Side;
            response.Total = count;
            response.Truncated = request.Offset + take < count;
            response.NextOffset = response.Truncated ? (int?)(request.Offset + take) : null;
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
