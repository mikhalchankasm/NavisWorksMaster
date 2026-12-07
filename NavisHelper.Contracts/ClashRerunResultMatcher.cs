using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public readonly struct RerunPoint
    {
        public RerunPoint(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double X { get; }
        public double Y { get; }
        public double Z { get; }
    }

    public static class ClashRerunResultMatcher
    {
        public static int[] Match(IReadOnlyList<RerunPoint?> olds, IReadOnlyList<RerunPoint?> news, double maxDistance)
        {
            if (olds == null) throw new ArgumentNullException(nameof(olds));
            if (news == null) throw new ArgumentNullException(nameof(news));
            if (double.IsNaN(maxDistance) || double.IsInfinity(maxDistance) || maxDistance < 0)
                throw new ArgumentOutOfRangeException(nameof(maxDistance));

            var matches = new int[news.Count];
            for (var i = 0; i < matches.Length; i++) matches[i] = -1;
            if (olds.Count == 0 || news.Count == 0) return matches;

            // Only results with at least one partner inside the tolerance take part; the rest stay -1.
            var rows = new List<int>();
            var columnsUsed = new HashSet<int>();
            for (var i = 0; i < news.Count; i++)
            {
                var feasible = false;
                for (var j = 0; j < olds.Count; j++)
                {
                    if (Distance(news[i], olds[j]) <= maxDistance)
                    {
                        feasible = true;
                        columnsUsed.Add(j);
                    }
                }
                if (feasible) rows.Add(i);
            }
            if (rows.Count == 0) return matches;
            var cols = new List<int>(columnsUsed);
            cols.Sort();

            if (rows.Count > ExactLimit || cols.Count > ExactLimit)
            {
                AssignGreedy(news, olds, rows, cols, maxDistance, matches);
                return matches;
            }

            var costs = new double[rows.Count, cols.Count];
            for (var i = 0; i < rows.Count; i++)
            {
                for (var j = 0; j < cols.Count; j++)
                {
                    var distance = Distance(news[rows[i]], olds[cols[j]]);
                    costs[i, j] = distance <= maxDistance
                        ? (maxDistance == 0 ? 0 : distance / maxDistance)
                        : double.PositiveInfinity;
                }
            }

            var assigned = Assign(costs, rows.Count, cols.Count);
            for (var j = 0; j < cols.Count; j++)
                if (assigned[j] >= 0) matches[rows[assigned[j]]] = cols[j];
            return matches;
        }

        // Exact matching is cubic; above this many candidates per item pair the greedy pass is used.
        private const int ExactLimit = 64;

        // Large groups only: each new result takes its nearest unused old one, with O(old) memory, as before #823.
        private static void AssignGreedy(IReadOnlyList<RerunPoint?> news, IReadOnlyList<RerunPoint?> olds,
            List<int> rows, List<int> cols, double maxDistance, int[] matches)
        {
            var taken = new bool[olds.Count];
            foreach (var i in rows)
            {
                var best = -1;
                var bestDistance = double.PositiveInfinity;
                foreach (var j in cols)
                {
                    if (taken[j]) continue;
                    var distance = Distance(news[i], olds[j]);
                    if (distance <= maxDistance && distance < bestDistance)
                    {
                        best = j;
                        bestDistance = distance;
                    }
                }
                if (best < 0) continue;
                matches[i] = best;
                taken[best] = true;
            }
        }

        // Rectangular Hungarian assignment with a dummy column for each row. Real costs are in [0, 1];
        // one unmatched penalty exceeds every possible total real cost, so cardinality comes first.
        // Returns, per real column, the row assigned to it or -1.
        private static int[] Assign(double[,] costs, int rowCount, int columnCount)
        {
            var columns = columnCount + rowCount;
            var unmatchedCost = rowCount + 1.0;
            var rowPotential = new double[rowCount + 1];
            var columnPotential = new double[columns + 1];
            var assignedRow = new int[columns + 1];
            var predecessor = new int[columns + 1];
            for (var row = 1; row <= rowCount; row++)
            {
                assignedRow[0] = row;
                var column = 0;
                var minimum = new double[columns + 1];
                var visited = new bool[columns + 1];
                for (var j = 1; j <= columns; j++) minimum[j] = double.PositiveInfinity;
                do
                {
                    visited[column] = true;
                    var currentRow = assignedRow[column];
                    var delta = double.PositiveInfinity;
                    var nextColumn = 0;
                    for (var j = 1; j <= columns; j++)
                    {
                        if (visited[j]) continue;
                        var cost = j <= columnCount ? costs[currentRow - 1, j - 1] : unmatchedCost;
                        var reduced = cost - rowPotential[currentRow] - columnPotential[j];
                        if (reduced < minimum[j])
                        {
                            minimum[j] = reduced;
                            predecessor[j] = column;
                        }
                        if (minimum[j] < delta)
                        {
                            delta = minimum[j];
                            nextColumn = j;
                        }
                    }
                    for (var j = 0; j <= columns; j++)
                    {
                        if (visited[j])
                        {
                            rowPotential[assignedRow[j]] += delta;
                            columnPotential[j] -= delta;
                        }
                        else minimum[j] -= delta;
                    }
                    column = nextColumn;
                }
                while (assignedRow[column] != 0);

                do
                {
                    var previousColumn = predecessor[column];
                    assignedRow[column] = assignedRow[previousColumn];
                    column = previousColumn;
                }
                while (column != 0);
            }

            var result = new int[columnCount];
            for (var j = 1; j <= columnCount; j++)
                result[j - 1] = assignedRow[j] - 1;
            return result;
        }

        private static double Distance(RerunPoint? first, RerunPoint? second)
        {
            if (!first.HasValue || !second.HasValue)
                return first.HasValue == second.HasValue ? 0 : double.PositiveInfinity;
            var x = first.Value.X - second.Value.X;
            var y = first.Value.Y - second.Value.Y;
            var z = first.Value.Z - second.Value.Z;
            // Scaling avoids overflow when squaring otherwise representable distances.
            var scale = Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z)));
            if (scale == 0) return 0;
            x /= scale;
            y /= scale;
            z /= scale;
            return scale * Math.Sqrt(x * x + y * y + z * z);
        }
    }
}
