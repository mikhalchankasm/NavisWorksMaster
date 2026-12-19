using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    // Absent in earlier v1 records. Unknown extraction coverage must stay distinct from a complete run.
    public sealed class ClashZoneCoverage
    {
        // Parallel to the sorted, unique Tests list. A length mismatch disables identity matching.
        public IList<Guid> TestGuids { get; set; }
        public bool Truncated { get; set; }
        public int MissingPoints { get; set; }
        public bool IncludeIgnored { get; set; }

        internal ClashZoneCoverage Snapshot() => new ClashZoneCoverage {
            TestGuids = TestGuids?.ToList(), Truncated = Truncated, MissingPoints = MissingPoints, IncludeIgnored = IncludeIgnored };
    }

    /// <summary>Read-only triage of bounded zones. Ranking is a review order, never a severity or a diagnosis.</summary>
    internal sealed class ClashCoordinationPlan
    {
        internal XlsxSheet WorkPlan { get; } = Sheet("WorkPlan",
            "rank,assignedTo,review,zoneId,trackId,results,maxRecurringPeers,distinctPairs,activeOrNew,centerXmm,centerYmm,centerZmm,maxAxisSpanMm,runId");
        internal XlsxSheet Patterns { get; } = Sheet("Patterns",
            "sourceFile,itemId,distinctPeers,zones,results,minZmm,maxZmm,sampleTest,sampleResultGuid,runId,review,xySpanMm,zRangeMm");

        private static XlsxSheet Sheet(string name, string columns) => new XlsxSheet {
            Name = name, Columns = columns.Split(','), Rows = new List<IList<object>>(), FitColumnWidths = true };

        private static bool IsOpen(ClashZoneClashRecord c) =>
            string.Equals(c.Status, "Active", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.Status, "New", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.Status, "Reviewed", StringComparison.OrdinalIgnoreCase);

        private static bool Identified(string source, string id, string path) =>
            !string.IsNullOrWhiteSpace(source) && !string.IsNullOrWhiteSpace(id) && id != "0" &&
            id != path && (!Guid.TryParse(id, out var guid) || guid != Guid.Empty);

        private static bool Reliable(ClashZoneClashRecord c) => !c.WeakAssociation &&
            Identified(c.SourceFileA, c.StableIdA, c.ItemPathA) && Identified(c.SourceFileB, c.StableIdB, c.ItemPathB) &&
            (c.SourceFileA != c.SourceFileB || c.StableIdA != c.StableIdB);

        private static (string File, string Id) SideA(ClashZoneClashRecord c) => (c.SourceFileA, c.StableIdA);
        private static (string File, string Id) SideB(ClashZoneClashRecord c) => (c.SourceFileB, c.StableIdB);

        private static ((string, string), (string, string)) Pair(ClashZoneClashRecord c)
        {
            int order = string.CompareOrdinal(c.SourceFileA, c.SourceFileB);
            if (order == 0) order = string.CompareOrdinal(c.StableIdA, c.StableIdB);
            return order <= 0 ? (SideA(c), SideB(c)) : (SideB(c), SideA(c));
        }

        private static double HorizontalSpan(IEnumerable<ClashZoneClashRecord> rows) =>
            Math.Max(rows.Max(c => c.X) - rows.Min(c => c.X), rows.Max(c => c.Y) - rows.Min(c => c.Y));

        internal static ClashCoordinationPlan Build(ClashZoneRunRecord run)
        {
            var plan = new ClashCoordinationPlan();
            var zones = run.Zones.ToDictionary(z => z.ZoneId, StringComparer.Ordinal);
            var open = run.Clashes.Where(IsOpen).ToList();
            // Count peers on either side. Duplicate test hits cannot turn one pair into a recurring cause.
            var observations = open.Where(Reliable).SelectMany(c => new[] {
                (Item: SideA(c), Peer: SideB(c), Row: c), (Item: SideB(c), Peer: SideA(c), Row: c) });
            var patterns = observations.GroupBy(o => o.Item).Select(g => new {
                g.Key, Peers = g.Select(o => o.Peer).Distinct().Count(),
                Zones = g.Select(o => o.Row.ZoneId).Distinct().Count(), Rows = g.Select(o => o.Row).ToList()
            }).Where(p => p.Peers >= 3 && p.Zones >= 3)
                .OrderByDescending(p => p.Peers).ThenBy(p => p.Key.File, StringComparer.Ordinal)
                .ThenBy(p => p.Key.Id, StringComparer.Ordinal).ToList();
            var counts = new Dictionary<(string, string), int>();
            foreach (var p in patterns)
            {
                var xySpan = HorizontalSpan(p.Rows);
                var minZ = p.Rows.Min(c => c.Z);
                var maxZ = p.Rows.Max(c => c.Z);
                var zRange = maxZ - minZ;
                if (Math.Max(xySpan, zRange) <= run.Parameters.EpsMm) continue;
                // A narrow band of clash points suggests a check, never a prescribed elevation change.
                var check = zRange <= run.Parameters.EpsMm && xySpan >= 3 * run.Parameters.EpsMm
                    ? "checkCommonElevation" : "checkSharedItem";
                counts.Add(p.Key, p.Peers);
                plan.Patterns.Rows.Add(new object[] { p.Key.File, p.Key.Id, p.Peers, p.Zones, p.Rows.Count,
                    minZ, maxZ, p.Rows[0].TestName, p.Rows[0].ResultGuid, run.RunId, check, xySpan, zRange });
            }

            int Count((string, string) item) => counts.TryGetValue(item, out int n) ? n : 0;
            var jobs = open.GroupBy(c => (c.ZoneId, c.AssignedTo)).Select(g => new {
                Zone = zones[g.Key.ZoneId], g.Key.AssignedTo, Rows = g,
                Recurrence = g.Max(c => Reliable(c) ? Math.Max(Count(SideA(c)), Count(SideB(c))) : 0),
                Pairs = g.Where(Reliable).Select(Pair).Distinct().Count(),
                Active = g.Count(c => !string.Equals(c.Status, "Reviewed", StringComparison.OrdinalIgnoreCase))
            }).OrderByDescending(j => j.Active > 0).ThenByDescending(j => j.Recurrence).ThenByDescending(j => j.Pairs)
                .ThenBy(j => j.Zone.ZoneId, StringComparer.Ordinal).ThenBy(j => j.AssignedTo, StringComparer.Ordinal);

            foreach (var job in jobs)
            {
                var rank = plan.WorkPlan.Rows.Count + 1;
                foreach (var c in job.Rows) c.WorkRank = rank;
                var z = job.Zone;
                var review = job.Recurrence > 0 ? "checkSharedItem" : job.Pairs == 0 ? "verifyIdentity" : "inspectZone";
                plan.WorkPlan.Rows.Add(new object[] { rank, job.AssignedTo, review, z.ZoneId, z.TrackId, job.Rows.Count(),
                    job.Recurrence, job.Pairs, job.Active, job.Rows.Average(c => c.X), job.Rows.Average(c => c.Y), job.Rows.Average(c => c.Z),
                    Math.Max(HorizontalSpan(job.Rows), job.Rows.Max(c => c.Z) - job.Rows.Min(c => c.Z)), run.RunId });
            }
            return plan;
        }

        internal static void CompareCoverage(ClashZoneRunPlan plan, ClashZoneRunRecord previous)
        {
            var current = plan.Record;
            var coverage = Sheet("Coverage", "check,previous,current,state");
            plan.ComparisonWorkbook.Add(coverage);
            void Add(string check, object oldValue, object newValue, string status) =>
                coverage.Rows.Add(new object[] { check, oldValue, newValue, status });

            var a = previous.Coverage;
            var b = current.Coverage;
            bool Partial(ClashZoneCoverage c) => c != null && (c.Truncated || c.MissingPoints > 0);
            bool Unknown(ClashZoneCoverage c) => c?.TestGuids == null || c.TestGuids.Contains(Guid.Empty) ||
                c.TestGuids.Distinct().Count() != c.TestGuids.Count;
            var partial = Partial(a) || Partial(b);
            var unknown = Unknown(a) || Unknown(b) || previous.Tests == null ||
                a.TestGuids.Count != previous.Tests.Count || b.TestGuids.Count != current.Tests.Count;
            var before = new HashSet<string>(previous.Tests ?? Array.Empty<string>(), StringComparer.Ordinal);
            var now = new HashSet<string>(current.Tests, StringComparer.Ordinal);
            var sourceChanged = !string.Equals(previous.DocumentPath, current.DocumentPath, StringComparison.OrdinalIgnoreCase);
            var changed = (unknown && !before.SetEquals(now)) || current.Warnings.Count != 0 || sourceChanged ||
                (a != null && b != null && a.IncludeIgnored != b.IncludeIgnored);
            var idsKnown = !unknown;
            var idsChanged = idsKnown && !new HashSet<Guid>(a.TestGuids).SetEquals(b.TestGuids);
            var missing = new HashSet<string>(StringComparer.Ordinal);
            if (!unknown)
            {
                var names = b.TestGuids.Zip(current.Tests, (id, name) => new { id, name }).ToDictionary(t => t.id, t => t.name);
                for (int i = 0; i < a.TestGuids.Count; i++)
                {
                    var id = a.TestGuids[i];
                    var oldName = previous.Tests[i];
                    if (!names.TryGetValue(id, out var newName)) missing.Add(oldName);
                    Add(id.ToString("D"), oldName, newName, newName == null ? "testMissing" : oldName == newName ? "selectedBoth" : "testRenamed");
                    names.Remove(id);
                }
                foreach (var entry in names.OrderBy(t => t.Key)) Add(entry.Key.ToString("D"), null, entry.Value, "testAdded");
            }
            else
            {
                missing.UnionWith(before.Except(now));
                foreach (var name in before.Union(now).OrderBy(n => n, StringComparer.Ordinal))
                    Add(name, before.Contains(name), now.Contains(name),
                        previous.Tests == null ? "unknown" : !now.Contains(name) ? "testNameMissing" : !before.Contains(name) ? "testNameAdded" : "nameInBoth");
            }
            changed |= idsChanged;
            Add("testGuids", a?.TestGuids?.Count, b?.TestGuids?.Count, unknown ? "unknown" : idsChanged ? "changed" : "same");
            Add("documentPath", previous.DocumentPath, current.DocumentPath, sourceChanged ? "changed" :
                string.IsNullOrWhiteSpace(current.DocumentPath) ? "unknown" : "same");
            unknown |= string.IsNullOrWhiteSpace(current.DocumentPath) || string.IsNullOrWhiteSpace(previous.DocumentPath);
            Add("includeIgnored", a?.IncludeIgnored, b?.IncludeIgnored,
                a == null || b == null ? "unknown" : a.IncludeIgnored == b.IncludeIgnored ? "same" : "changed");
            var observed = a == null || b == null ? "unknown" : "observed";
            Add("truncated", a?.Truncated, b?.Truncated, a?.Truncated == true || b?.Truncated == true ? "partial" : observed);
            Add("missingPoints", a?.MissingPoints, b?.MissingPoints, a?.MissingPoints > 0 || b?.MissingPoints > 0 ? "partial" : observed);
            foreach (var difference in current.Warnings) Add(difference, null, null, "changed");

            var state = partial ? "partial" : changed ? "scopeChanged" : unknown ? "unknown" : "sameRecordedScope";
            if (partial || changed || unknown || current.Disappeared.Count > 0)
                current.Warnings.Add("Comparison coverage: " + state + ". Absence does not prove resolution. See Coverage.");
            var summary = plan.ComparisonWorkbook.Single(s => s.Name == "Summary");
            summary.Rows.Add(new object[] { "coverage", state });
            summary.Rows.Add(new object[] { "resolutionVerified", false });
            var gone = plan.ComparisonWorkbook.Single(s => s.Name == "Disappeared");
            gone.Columns = gone.Columns.Concat(new[] { "review" }).ToList();
            for (var i = 0; i < current.Disappeared.Count; i++)
            {
                var tests = current.Disappeared[i].Tests;
                var reason = tests.Count == 0 ? "unknown" : tests.Any(missing.Contains) ? (idsKnown ? "testMissing" : "testNameMissing") :
                    state == "sameRecordedScope" ? "verifyResult" : state;
                gone.Rows[i] = gone.Rows[i].Concat(new object[] { reason }).ToArray();
            }
        }
    }
}
