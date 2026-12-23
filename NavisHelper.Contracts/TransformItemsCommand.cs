using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class TransformItemsRequest
    {
        public string Operation { get; set; }
        public double[] Values { get; set; }
        public string Axis { get; set; }
        public double[] PivotMm { get; set; }
        public bool Apply { get; set; }
    }

    public sealed class TransformItemsResponse
    {
        public string Operation { get; set; }
        public int SelectedCount { get; set; }
        public int TargetCount { get; set; }
        public double[] Linear { get; set; }
        public double[] TranslationMm { get; set; }
        public bool Applied { get; set; }
    }

    public static class TransformItemsCommand
    {
        private static bool Valid(double[] x, int n) => x != null && x.Length == n &&
            x.All(v => !double.IsNaN(v) && !double.IsInfinity(v));

        public static TransformItemsResponse Plan(TransformItemsRequest request)
        {
            var op = request?.Operation?.Trim().ToLowerInvariant();
            if (op != "translate" && op != "scale" && op != "rotate" && op != "snap")
                throw new ArgumentException("Expected translate, rotate, scale or snap.");
            var values = request.Values;
            var pivot = request.PivotMm;
            if (!Valid(values, op == "rotate" ? 1 : 3))
                throw new ArgumentException("Use three finite values for translate, snap or scale, one angle in degrees for rotate.");
            if (op != "rotate" && op != "snap" && !string.IsNullOrEmpty(request.Axis))
                throw new ArgumentException("Only rotate and snap accept axis.");
            if (op == "translate" ? pivot != null : !Valid(pivot, 3))
                throw new ArgumentException("Provide a world pivot in millimetres only for rotate, scale or snap.");

            var m = new double[] { 1,0,0, 0,1,0, 0,0,1 };
            var delta = new double[3];
            if (op == "translate")
                values.CopyTo(delta, 0);
            else if (op == "snap")
            {
                var axis = request.Axis?.ToLowerInvariant();
                if (!string.IsNullOrEmpty(axis) && axis != "x" && axis != "y" && axis != "z")
                    throw new ArgumentException("Snap accepts x, y, z or no lock.");
                for (int i = 0; i < 3; i++)
                    if (string.IsNullOrEmpty(axis) || "xyz"[i] == axis[0])
                        delta[i] = values[i] - pivot[i];
                if (!Valid(delta, 3)) throw new ArgumentException("Snap offset overflow.");
            }
            else
            {
                if (op == "scale")
                {
                    if (values.Any(v => v <= 0))
                        throw new ArgumentException("Each scale factor must be positive.");
                    m[0] = values[0];
                    m[4] = values[1];
                    m[8] = values[2];
                }
                else
                {
                    var k = Array.IndexOf(new[] { "x", "y", "z" }, request.Axis?.ToLowerInvariant());
                    if (k < 0) throw new ArgumentException("Choose a world rotation axis x, y or z.");
                    double angle = (values[0] % 360) * Math.PI / 180;
                    int a = (k + 1) % 3, b = (k + 2) % 3;
                    m[a * 3 + a] = m[b * 3 + b] = Math.Cos(angle);
                    m[a * 3 + b] = -Math.Sin(angle);
                    m[b * 3 + a] = Math.Sin(angle);
                }
                // World-space affine offset for a fixed pivot: p - M p.
                for (int i = 0; i < 3; i++)
                {
                    delta[i] = pivot[i];
                    for (int j = 0; j < 3; j++) delta[i] -= m[i * 3 + j] * pivot[j];
                }
                if (!Valid(delta, 3)) throw new ArgumentException("Transform overflow.");
            }
            return new TransformItemsResponse { Operation = op, Linear = m, TranslationMm = delta };
        }

        public static List<T> Roots<T>(IEnumerable<T> selection, Func<T, T> parent, Func<bool> stop, TransformItemsResponse plan) where T : class
        {
            var selected = new HashSet<T>();
            foreach (var item in selection)
            {
                if (stop()) throw new OperationCanceledException();
                if (item == null || (selected.Count >= 5000 && !selected.Contains(item))) throw new ArgumentException("Select 1 to 5000 valid items.");
                selected.Add(item);
            }
            if (selected.Count == 0) throw new ArgumentException("Select items to transform.");
            var result = new List<T>();
            foreach (var item in selected)
            {
                if (stop()) throw new OperationCanceledException();
                var ancestor = parent(item);
                while (ancestor != null && !selected.Contains(ancestor))
                {
                    if (stop()) throw new OperationCanceledException();
                    ancestor = parent(ancestor);
                }
                if (ancestor == null) result.Add(item);
            }
            plan.SelectedCount = selected.Count;
            plan.TargetCount = result.Count;
            return result;
        }

        public static void Execute(TransformItemsResponse plan, bool apply, Func<bool> stop, Action<Action> transaction, Action write)
        {
            if (stop()) throw new OperationCanceledException();
            if (!apply) return;
            transaction(() =>
            {
                if (stop()) throw new OperationCanceledException();
                write();
                if (stop()) throw new OperationCanceledException();
            });
            plan.Applied = true;
        }
    }
}
