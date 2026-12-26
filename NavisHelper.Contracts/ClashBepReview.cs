using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace NavisHelper.Agent.Contracts
{
    public sealed class ClashBepReview
    {
        public double? ToleranceMm { get; set; }
        public List<ClashBepRule> Rules { get; set; } = new List<ClashBepRule>();
        public List<string> AuthorizedRuleIds { get; set; } = new List<string>();
        public string PreviewToken { get; set; }
    }
    public sealed class ClashBepRule
    {
        public string Id { get; set; }
        public string Reason { get; set; }
        public string Item1Name { get; set; }
        public string Item2Name { get; set; }
        public string Status { get; set; }
    }
    public sealed class ClashBepEvidence
    {
        public string ResultHandle { get; set; }
        public string GroupHandle { get; set; }
        public string Item1Name { get; set; }
        public string Item2Name { get; set; }
        public string CurrentStatus { get; set; }
        public string Fingerprint { get; set; }
        public List<string> RuleIds { get; set; } = new List<string>();
        public string Reason { get; set; }
        public string Resolution { get; set; }
    }
    public static class ClashBepPlanner
    {
        public static ClashSetStatusResponse Preview(ClashSetStatusRequest request, double actualToleranceMm,
            string context, IList<ClashBepEvidence> rows)
        {
            var bep = request.Bep;
            if (!string.Equals(request.Scope?.Trim(), "group", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(request.TestHandle)
                || (request.TestHandles?.Count ?? 0) > 0 || (request.ExcludeResultNames?.Count ?? 0) > 0)
                throw new ArgumentException("BEP review requires one explicit test, scope=group and complete groups without exclusions.");
            if (!bep.ToleranceMm.HasValue || actualToleranceMm < 0 || double.IsNaN(actualToleranceMm) || double.IsInfinity(actualToleranceMm)
                || double.IsNaN(bep.ToleranceMm.Value) || double.IsInfinity(bep.ToleranceMm.Value)
                || bep.ToleranceMm.Value < 0 || Math.Abs(actualToleranceMm - bep.ToleranceMm.Value) > 1e-7)
                throw new ArgumentException("BEP toleranceMm must explicitly match the actual test tolerance in millimeters.");
            var rules = (bep.Rules ?? new List<ClashBepRule>()).OrderBy(r => r?.Id, StringComparer.Ordinal).ToList();
            if (rules.Any(r => r == null || new[] { r.Id, r.Reason, r.Item1Name, r.Item2Name, r.Status }.Any(string.IsNullOrWhiteSpace)
                || !new[] { "New", "Active", "Reviewed", "Approved", "Resolved" }.Contains(r.Status))
                || rules.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count() != rules.Count)
                throw new ArgumentException("BEP rules require unique IDs, reasons, exact side names and valid statuses.");
            var authorized = (bep.AuthorizedRuleIds ?? new List<string>()).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (authorized.Any(id => !rules.Any(r => r.Id == id)))
                throw new ArgumentException("Unknown authorized BEP rule ID.");
            if (rows.GroupBy(r => r.ResultHandle).Any(g => g.Count() > 1))
                throw new ArgumentException("BEP review requires non-overlapping groups.");
            var byPair = rules.ToLookup(r => new { r.Item1Name, r.Item2Name });
            var response = new ClashSetStatusResponse();
            var values = new List<string> { "bep-v1", context, request.TestHandle, request.Status, request.AssignedTo, request.Comment,
                actualToleranceMm.ToString("R", CultureInfo.InvariantCulture), bep.ToleranceMm.Value.ToString("R", CultureInfo.InvariantCulture) };
            values.Add(Fingerprint((request.GroupHandles ?? new List<string>()).OrderBy(x => x, StringComparer.Ordinal).ToArray()));
            values.Add(Fingerprint(authorized.ToArray()));
            foreach (var rule in rules)
                values.Add(Fingerprint(rule.Id, rule.Reason, rule.Item1Name, rule.Item2Name, rule.Status));
            foreach (var row in rows.OrderBy(r => r.ResultHandle, StringComparer.Ordinal))
            {
                values.Add(Fingerprint(row.ResultHandle, row.GroupHandle, row.Item1Name, row.Item2Name, row.CurrentStatus, row.Fingerprint));
                var matches = byPair[new { row.Item1Name, row.Item2Name }].ToList();
                response.BepEvidence.Add(new ClashBepEvidence
                {
                    ResultHandle = row.ResultHandle, GroupHandle = row.GroupHandle, Item1Name = row.Item1Name, Item2Name = row.Item2Name,
                    CurrentStatus = row.CurrentStatus, Fingerprint = row.Fingerprint, RuleIds = matches.Select(r => r.Id).ToList(),
                    Reason = matches.Count == 1 ? matches[0].Reason : null,
                    Resolution = matches.Count == 0 ? "unmatched" : matches.Count > 1 ? "conflict"
                        : !string.Equals(matches[0].Status, request.Status?.Trim(), StringComparison.OrdinalIgnoreCase) ? "status_conflict" : "matched",
                });
            }
            foreach (var group in response.BepEvidence.GroupBy(r => r.GroupHandle))
                if (group.Any(r => r.Resolution != "matched") || group.Select(r => r.RuleIds.Single()).Distinct().Count() != 1)
                    foreach (var row in group.Where(r => r.Resolution == "matched")) row.Resolution = "mixed";
            response.BepCounts = response.BepEvidence.GroupBy(r => r.Resolution).ToDictionary(g => g.Key, g => g.Count());
            response.BepPreviewToken = Fingerprint(values.ToArray());
            if (request.Apply == true && (authorized.Count == 0 || bep.PreviewToken != response.BepPreviewToken))
                throw new ArgumentException("BEP apply requires authorized rule IDs and the unchanged preview token; preview again.");
            response.AffectedResultCount = response.BepEvidence.Count(r => IsAuthorized(bep, r));
            return response;
        }
        public static bool IsAuthorized(ClashBepReview bep, ClashBepEvidence row) => row.Resolution == "matched"
            && (bep.AuthorizedRuleIds ?? new List<string>()).Contains(row.RuleIds.Single());

        public static string Comment(ClashBepEvidence row) => "[BEP " + row.RuleIds.Single() + "] " + row.Reason;

        // Length-prefixed fields prevent ambiguous concatenation; only hashes leave the snapshot boundary.
        public static string Fingerprint(params string[] values)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            using (var hash = SHA256.Create())
            {
                writer.Write(values.Length);
                foreach (var value in values) { writer.Write(value != null); if (value != null) writer.Write(value); }
                writer.Flush();
                return Convert.ToBase64String(hash.ComputeHash(stream.ToArray()));
            }
        }
    }
}
