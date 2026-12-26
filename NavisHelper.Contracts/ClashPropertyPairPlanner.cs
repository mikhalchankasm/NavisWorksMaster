using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace NavisHelper.Agent.Contracts
{
    public sealed class ClashPropertyPair
    {
        public string CategoryA { get; set; }
        public string PropertyA { get; set; }
        public string CategoryB { get; set; }
        public string PropertyB { get; set; }
    }

    public sealed class ClashPropertyPairRow
    {
        public string ResultGuid { get; set; }
        public string ResultHandle { get; set; }
        public string A { get; set; }
        public string B { get; set; }
    }

    public sealed class ClashPropertyPairPlan
    {
        public List<ClashCustomGroupSpec> Groups { get; } = new List<ClashCustomGroupSpec>();
        public List<ClashPropertyPairRow> Samples { get; set; }
        public string PlanSha256 { get; set; }
        public Dictionary<string, int> Counts { get; } = new Dictionary<string, int>();
    }

    public static class ClashPropertyPairPlanner
    {
        // Values are tagged so literal text cannot collide with missing/empty/ambiguous states.
        public static string Resolve(IEnumerable<string> values, bool ambiguousCategory = false)
        {
            var found = values.Take(2).ToList();
            if (ambiguousCategory || found.Count > 1) return "ambiguous";
            if (found.Count == 0) return "missing";
            return string.IsNullOrEmpty(found[0]) ? "empty" : "value:" + found[0];
        }

        public static void ValidateSelectors(ClashGroupCustomRequest request)
        {
            var pair = request.PropertyPair;
            if (pair == null || new[] { pair.CategoryA, pair.PropertyA, pair.CategoryB, pair.PropertyB }.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("propertyPair requires categoryA, propertyA, categoryB and propertyB display names.");
            if (request.Groups?.Count > 0 || request.ResultHandles?.Count > 0 || request.ResultNames?.Count > 0 || !string.IsNullOrEmpty(request.GroupName))
                throw new ArgumentException("propertyPair is exclusive with groups, groupName, resultHandles and resultNames.");
        }

        public static ClashPropertyPairPlan Build(string testGuid, ClashGroupCustomRequest request, IList<ClashPropertyPairRow> rows,
            IEnumerable<string> existingGroups = null)
        {
            ValidateSelectors(request);
            var pair = request.PropertyPair;
            if (string.IsNullOrEmpty(testGuid) || rows.Any(r => string.IsNullOrEmpty(r.ResultGuid)) ||
                rows.Select(r => r.ResultGuid).Distinct(StringComparer.Ordinal).Count() != rows.Count)
                throw new ArgumentException("Persistent test and unique result GUIDs are required.");
            var plan = new ClashPropertyPairPlan { Samples = rows.Take(200).ToList() };
            foreach (var side in new[] { "A", "B" })
                foreach (var state in new[] { "missing", "empty", "ambiguous", "value" })
                    plan.Counts[side + ":" + state] = rows.Count(r => State(side == "A" ? r.A : r.B) == state);
            plan.Counts["source"] = rows.Count;
            plan.Counts["excludedAmbiguous"] = rows.Count(r => r.A == "ambiguous" || r.B == "ambiguous");
            var index = 0;
            foreach (var group in rows.Where(r => r.A != "ambiguous" && r.B != "ambiguous")
                .GroupBy(r => r.A.Length.ToString(CultureInfo.InvariantCulture) + ":" + r.A + r.B, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var row = group.First();
                plan.Groups.Add(new ClashCustomGroupSpec
                {
                    GroupName = "NH pair " + (++index).ToString("D5", CultureInfo.InvariantCulture) + ": " +
                        ClashRenumberNameHelper.SanitizeNamePart(row.A + " / " + row.B, 100),
                    ResultHandles = group.Select(r => r.ResultHandle).ToList()
                });
            }
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            using (var sha = SHA256.Create())
            {
                foreach (var text in new[] { testGuid, request.TestHandle, pair.CategoryA, pair.PropertyA, pair.CategoryB, pair.PropertyB })
                    writer.Write(text ?? "");
                writer.Write(request.OverwriteExisting == true);
                var groups = (existingGroups ?? Enumerable.Empty<string>()).OrderBy(g => g, StringComparer.Ordinal).ToList();
                writer.Write(groups.Count);
                foreach (var group in groups) writer.Write(group);
                writer.Write(rows.Count);
                foreach (var row in rows.OrderBy(r => r.ResultGuid, StringComparer.Ordinal))
                    foreach (var text in new[] { row.ResultGuid, row.ResultHandle, row.A, row.B }) writer.Write(text);
                writer.Write(plan.Groups.Count);
                foreach (var group in plan.Groups) writer.Write(group.GroupName);
                writer.Flush();
                plan.PlanSha256 = BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-", "").ToLowerInvariant();
            }
            if (request.Apply == true && !string.Equals(request.ExpectedPlanSha256, plan.PlanSha256, StringComparison.Ordinal))
                throw new ArgumentException("An approved current preview expectedPlanSha256 is required for propertyPair apply.");
            return plan;
        }

        private static string State(string value) { return value.StartsWith("value:", StringComparison.Ordinal) ? "value" : value; }
    }
}
