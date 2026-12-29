using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class ViewpointBatchView
    {
        public string Name { get; set; }
        public string FolderPath { get; set; }
        public Point3Info Position { get; set; }
        public Point3Info Target { get; set; }
        public Point3Info Direction { get; set; }
        public Point3Info Up { get; set; }
        public string Projection { get; set; }
        public double? HeightField { get; set; }
        public List<string> IsolateHandles { get; set; }
    }

    public sealed class CreateViewpointsBatchRequest
    {
        public List<ViewpointBatchView> Views { get; set; } = new List<ViewpointBatchView>();
        public string FolderPath { get; set; }
        public string Projection { get; set; }
        public bool? Apply { get; set; }
    }

    public sealed class ViewpointBatchResult
    {
        public int Index { get; set; }
        public string Name { get; set; }
        public string FolderPath { get; set; }
        public bool NameConflict { get; set; }
        public int? IsolatedItemCount { get; set; }
        public bool Created { get; set; }
        public string Error { get; set; }
    }

    public sealed class CreateViewpointsBatchResponse
    {
        public bool Apply { get; set; }
        public bool Applied { get; set; }
        public int ViewCount { get; set; }
        public int CreatedCount { get; set; }
        public int ConflictCount { get; set; }
        public bool Partial { get; set; }
        public List<ViewpointBatchResult> Views { get; set; } = new List<ViewpointBatchResult>();
        public string Message { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class ViewpointBatchPlanItem
    {
        public string Name { get; set; }
        public string FolderPath { get; set; }
        public ViewpointCameraPlan Camera { get; set; }
        public List<string> IsolateHandles { get; set; }
    }

    /// <summary>Checks a whole batch before anything is saved, so a typo in view 40 does not leave 39 views behind (#1249).</summary>
    public static class ViewpointBatchRules
    {
        public const int MaxViews = 200;
        private const int MaxShownErrors = 5;

        /// <param name="normalizeFolderPath">The host's own folder rule, so duplicates are found among the real target folders.</param>
        public static List<ViewpointBatchPlanItem> Plan(CreateViewpointsBatchRequest request, Func<string, string> normalizeFolderPath)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            if (normalizeFolderPath == null)
                throw new ArgumentNullException(nameof(normalizeFolderPath));
            var count = request.Views == null ? 0 : request.Views.Count;
            if (count == 0)
                throw new ArgumentException("views must contain at least one view.");
            if (count > MaxViews)
                throw new ArgumentException("views holds " + count + " views; the limit is " + MaxViews + " per call.");

            var errors = new List<string>();
            var plan = new List<ViewpointBatchPlanItem>();
            var firstIndexByTarget = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < count; index++)
            {
                try
                {
                    var item = PlanView(request, request.Views[index], normalizeFolderPath);
                    // The length keeps the border between folder and name.
                    var target = item.FolderPath.Length + ":" + item.FolderPath + item.Name;
                    if (firstIndexByTarget.TryGetValue(target, out var firstIndex))
                        throw new ArgumentException("the same name and folder as views[" + firstIndex + "].");
                    firstIndexByTarget.Add(target, index);
                    plan.Add(item);
                }
                catch (ArgumentException exception)
                {
                    errors.Add("views[" + index + "]: " + ArgumentExceptionMessageHelper.StripParameterNameSuffix(exception.Message));
                }
            }

            // One name for a view and for a folder of another view would fail halfway through the save.
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in plan.Select(item => item.FolderPath).Where(folder => folder.Length > 0))
                for (var end = folder.Length; end > 0; end = folder.LastIndexOf('/', end - 1))
                    folders.Add(folder.Substring(0, end));
            foreach (var item in plan.Where(item => folders.Contains((item.FolderPath.Length == 0 ? string.Empty : item.FolderPath + "/") + item.Name)))
                errors.Add("'" + item.Name + "' is also a folder of another view in this batch.");

            if (errors.Count > 0)
                throw new ArgumentException(string.Join(" ", errors.Take(MaxShownErrors)) +
                    (errors.Count > MaxShownErrors ? " And " + (errors.Count - MaxShownErrors) + " more." : string.Empty));
            return plan;
        }

        /// <summary>
        /// The field of view is an angle in perspective and a length in orthographic. A view that changes the
        /// projection without its own heightField gets the converted value, never the raw number.
        /// </summary>
        public static double? ResolveHeightField(ViewpointCameraPlan planned, ViewpointCameraPlan current)
        {
            if (planned.HeightField.HasValue || planned.Projection == current.Projection)
                return planned.HeightField;
            try
            {
                return ViewpointCameraPresetPlanHelper.ConvertHeight(
                    current.Projection, planned.Projection, current.HeightField ?? 0, current.FocalDistance);
            }
            catch (ArgumentException)
            {
                throw new ArgumentException("heightField is required: the field of view of the current " + current.Projection +
                    " view cannot be converted to " + planned.Projection + ".");
            }
        }

        private static ViewpointBatchPlanItem PlanView(
            CreateViewpointsBatchRequest request, ViewpointBatchView view, Func<string, string> normalizeFolderPath)
        {
            if (view == null)
                throw new ArgumentException("the view is empty.");
            var name = (view.Name ?? string.Empty).Trim();
            if (name.Length == 0)
                throw new ArgumentException("name is required.");
            var handles = view.IsolateHandles ?? new List<string>();
            if (handles.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("isolateHandles must not contain blank handles.");

            var projection = string.IsNullOrWhiteSpace(view.Projection) ? request.Projection : view.Projection;
            var camera = ViewpointCameraPlanHelper.Build(new ViewpointSetCameraRequest
            {
                Position = view.Position,
                Target = view.Target,
                Direction = view.Direction,
                Up = view.Up ?? new Point3Info { Z = 1 },
                Projection = string.IsNullOrWhiteSpace(projection) ? ViewpointCameraPlanHelper.Perspective : projection,
                HeightField = view.HeightField,
            });
            return new ViewpointBatchPlanItem
            {
                Name = name,
                FolderPath = normalizeFolderPath(view.FolderPath ?? request.FolderPath) ?? string.Empty,
                Camera = camera,
                IsolateHandles = handles,
            };
        }
    }
}
