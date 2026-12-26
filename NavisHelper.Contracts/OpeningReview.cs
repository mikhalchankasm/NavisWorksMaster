using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class OpeningEvidence
    {
        public string SourceId { get; set; }
        public string WallKey { get; set; }
        public string OpeningKey { get; set; }
        public string EvidenceKind { get; set; }
        public double[] MinMm { get; set; }
        public double[] MaxMm { get; set; }
    }

    public sealed class OpeningInventory
    {
        public string SourceId { get; set; }
        public string FilterId { get; set; }
        public bool Complete { get; set; }
        public bool UnambiguousWalls { get; set; }
        public string[] WallKeys { get; set; } = Array.Empty<string>();
        public OpeningEvidence[] Openings { get; set; } = Array.Empty<OpeningEvidence>();
    }

    public sealed class OpeningReviewRequest
    {
        public OpeningInventory Left { get; set; }
        public OpeningInventory Right { get; set; }
        public string AlignmentId { get; set; }
        public string Units { get; set; } = "mm";
        public double ToleranceMm { get; set; } = 10;
    }

    public sealed class OpeningReviewRow
    {
        public OpeningEvidence[] Left { get; set; }
        public OpeningEvidence[] Right { get; set; }
        public bool Confirmed { get; set; }
        public string Reason { get; set; }
        public double[] ViewMinMm { get; set; }
        public double[] ViewMaxMm { get; set; }
    }

    public static class OpeningReview
    {
        public static OpeningReviewRow[] Execute(OpeningReviewRequest request)
        {
            if (request == null || request.Units != "mm") throw new ArgumentException("Opening review requires mm inventories.");
            foreach (var side in new[] { request.Left, request.Right })
                if (side == null || string.IsNullOrWhiteSpace(side.SourceId) || string.IsNullOrWhiteSpace(side.FilterId) ||
                    side.Openings == null || side.WallKeys == null)
                    throw new ArgumentException("Provide two independently filtered source inventories with stable identities.");
            if (request.Left.SourceId == request.Right.SourceId)
                throw new ArgumentException("Opening review requires distinct sources.");
            return Compare(request.Left.Openings, request.Right.Openings, request.ToleranceMm, request);
        }

        public static OpeningReviewRow[] Compare(OpeningEvidence[] left, OpeningEvidence[] right, double toleranceMm) =>
            Compare(left, right, toleranceMm, null);

        private static OpeningReviewRow[] Compare(OpeningEvidence[] left, OpeningEvidence[] right, double toleranceMm,
            OpeningReviewRequest context)
        {
            if (left == null || right == null || left.Concat(right).Any(x => x == null) ||
                !Finite(toleranceMm) || toleranceMm < 0 || left.Length + (long)right.Length > 5000)
                throw new ArgumentException("Provide at most 5000 non-null evidence rows and a finite nonnegative tolerance.");
            var sides = context == null ? Array.Empty<OpeningInventory>() : new[] { context.Left, context.Right };
            bool aligned = context != null && !string.IsNullOrWhiteSpace(context.AlignmentId);
            bool complete = aligned && sides.All(s => s.Complete && s.UnambiguousWalls &&
                s.WallKeys.All(k => !string.IsNullOrWhiteSpace(k)) && s.WallKeys.Distinct().Count() == s.WallKeys.Length &&
                s.Openings.All(x => Proven(x) && s.WallKeys.Contains(x.WallKey)) &&
                s.Openings.GroupBy(x => new { x.WallKey, x.OpeningKey }).All(g => g.Count() == 1));
            var leftKeys = left.ToLookup(x => new { x.WallKey, x.OpeningKey });
            var rightKeys = right.ToLookup(x => new { x.WallKey, x.OpeningKey });
            var renamedWalls = new HashSet<string>(leftKeys.Where(g => !rightKeys.Contains(g.Key)).Select(g => g.Key.WallKey)
                .Intersect(rightKeys.Where(g => !leftKeys.Contains(g.Key)).Select(g => g.Key.WallKey)));
            var rows = new List<OpeningReviewRow>();
            foreach (var group in left.Concat(right).GroupBy(x => new { x.WallKey, x.OpeningKey })
                .OrderBy(g => g.Key.WallKey, StringComparer.Ordinal).ThenBy(g => g.Key.OpeningKey, StringComparer.Ordinal))
            {
                var a = leftKeys[group.Key].ToArray();
                var b = rightKeys[group.Key].ToArray();
                var row = new OpeningReviewRow { Left = a, Right = b, Reason = "unresolved: explicit opening evidence and alignment required" };
                bool pair = a.Length == 1 && b.Length == 1;
                bool covered = aligned && sides.All(s => s.UnambiguousWalls && s.WallKeys.Count(k => k == group.Key.WallKey) == 1);
                if (covered && a.Length <= 1 && b.Length <= 1 && group.All(Proven) &&
                    (pair || (complete && !renamedWalls.Contains(group.Key.WallKey))))
                {
                    row.Confirmed = true;
                    row.Reason = !pair ? (a.Length == 0 ? "missing_left" : "missing_right") :
                        Enumerable.Range(0, 3).All(i => Math.Abs(a[0].MinMm[i] - b[0].MinMm[i]) <= toleranceMm &&
                            Math.Abs(a[0].MaxMm[i] - b[0].MaxMm[i]) <= toleranceMm) ? "identical_extents" : "changed_extents";
                }
                else if (aligned) row.Reason = "unresolved: incomplete inventory, ambiguous wall/record keys or unproven opening";
                if (aligned && group.All(Bounds))
                {
                    row.ViewMinMm = Enumerable.Range(0, 3).Select(i => group.Min(x => x.MinMm[i]) - 100).ToArray();
                    row.ViewMaxMm = Enumerable.Range(0, 3).Select(i => group.Max(x => x.MaxMm[i]) + 100).ToArray();
                }
                rows.Add(row);
            }
            if (rows.Count == 0) rows.Add(new OpeningReviewRow { Left = left, Right = right,
                Reason = "unresolved: no opening records to review" });
            return rows.ToArray();
        }

        private static bool Proven(OpeningEvidence x) => !string.IsNullOrWhiteSpace(x.SourceId) &&
            !string.IsNullOrWhiteSpace(x.WallKey) && !string.IsNullOrWhiteSpace(x.OpeningKey) &&
            (x.EvidenceKind == "explicit_opening" || x.EvidenceKind == "geometry_void") && Bounds(x);
        private static bool Bounds(OpeningEvidence x) => x.MinMm?.Length == 3 && x.MaxMm?.Length == 3 &&
            Enumerable.Range(0, 3).All(i => Finite(x.MinMm[i]) && Finite(x.MaxMm[i]) &&
                Math.Abs(x.MinMm[i]) <= 1e12 && Math.Abs(x.MaxMm[i]) <= 1e12 && x.MinMm[i] < x.MaxMm[i]);
        private static bool Finite(double x) => !double.IsNaN(x) && !double.IsInfinity(x);
    }
}
