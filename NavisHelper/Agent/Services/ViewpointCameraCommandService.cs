using System;
using System.Collections.Generic;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.Agent.Services
{
    internal sealed class ViewpointCameraCommandService
    {
        private const string OrthographicPlacementWarning =
            "Navisworks holds the camera at effectivePosition instead of the requested position. " +
            "In orthographic projection Navisworks chooses the camera's place on its line of sight; " +
            "inspect projectionMatches and orientationMatches for camera readback.";

        private readonly DocumentCommandService _viewpointCommands;
        private readonly ViewCheckpointService _checkpoints = new ViewCheckpointService();

        public ViewpointCameraCommandService(DocumentCommandService viewpointCommands)
        {
            _viewpointCommands = viewpointCommands ?? throw new ArgumentNullException(nameof(viewpointCommands));
        }

        public ViewpointSetCameraResponse SetCamera(Document document, ViewpointSetCameraRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (document.ActiveView == null || document.CurrentViewpoint == null)
                throw new AgentCommandException(ErrorCodes.NoActiveView, "There is no active view.");

            var operation = (request?.Operation ?? "exact").Trim().ToLowerInvariant();
            if (operation == "capture_view" || operation == "restore_view")
                return _checkpoints.Execute(document, request, operation);
            if (request?.CheckpointId != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "checkpointId requires restore_view.");

            ViewpointCameraPlan plan;
            try
            {
                plan = ViewpointCameraPresetPlanHelper.Build(request,
                    ViewpointCameraPresetPlanHelper.Operation(request) == "exact" || request.ZoomTo != null ? null : ReadCamera(document.CurrentViewpoint.Value));
            }
            catch (ArgumentException exception)
            {
                throw new AgentCommandException(ErrorCodes.SchemaViolation, exception.Message);
            }

            var apply = request.Apply == true;
            var savePreview = PreviewSave(document, plan, request);
            var response = BuildResponse(plan, apply, savePreview);
            response.Operation = ViewpointCameraPresetPlanHelper.Operation(request);
            if (!apply)
                return response;
            if (savePreview != null && savePreview.NameConflict)
                throw new AgentCommandException(ErrorCodes.ViewpointNameConflict, "Viewpoint with the same name already exists in the target folder.");

            var original = document.CurrentViewpoint.CreateCopy();
            try
            {
                var candidate = original.CreateCopy();
                ApplyPlan(candidate, plan, response.Operation);
                document.CurrentViewpoint.CopyFrom(candidate);
                document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);

                var applied = document.CurrentViewpoint.CreateCopy();
                response.EffectivePosition = ToPointInfo(applied.Position);
                var observed = ReadCamera(applied);
                response.ObservedProjection = observed.Projection;
                response.ObservedDirection = observed.Direction;
                response.ObservedUp = observed.Up;
                response.ProjectionMatches = ViewpointCameraPresetPlanHelper.ProjectionMatches(plan, observed.Projection);
                response.OrientationMatches = ViewpointCameraPresetPlanHelper.OrientationMatches(plan, observed.Direction, observed.Up);
                if (response.ProjectionMatches != true || response.OrientationMatches != true)
                    response.Warnings.Add("Camera readback does not match the requested projection or orientation.");
                if (!ViewpointCameraPlanHelper.PointsNearlyEqual(response.EffectivePosition, plan.Position))
                    response.Warnings.Add(OrthographicPlacementWarning);

                response.Applied = true;
                if (plan.SaveRequested)
                {
                    var saved = _viewpointCommands.CreateViewpoint(document, new CreateViewpointRequest
                    {
                        Name = plan.SaveName,
                        FolderPath = plan.SaveFolderPath,
                        SaveAppearanceOverrides = request.SaveAppearanceOverrides,
                        HighlightSelection = request.HighlightSelection,
                        HighlightColor = request.HighlightColor,
                        Apply = true,
                    });
                    response.Saved = saved.Created == true;
                    response.CreatedFolderCount = saved.CreatedFolderCount;
                    response.SaveFolderPath = saved.FolderPath;
                    if (saved.Warnings != null)
                        response.Warnings.AddRange(saved.Warnings);
                }

                return response;
            }
            catch (Exception applyException)
            {
                try
                {
                    document.CurrentViewpoint.CopyFrom(original);
                    document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
                }
                catch (Exception restoreException)
                {
                    throw new AgentCommandException(
                        ErrorCodes.CameraStateRestoreFailed,
                        "Camera apply failed and the original viewpoint could not be restored. Apply error: " +
                        applyException.Message + " Restore error: " + restoreException.Message);
                }

                throw;
            }
        }

        private CreateViewpointResponse PreviewSave(Document document, ViewpointCameraPlan plan, ViewpointSetCameraRequest request)
        {
            if (!plan.SaveRequested)
                return null;
            return _viewpointCommands.CreateViewpoint(document, new CreateViewpointRequest
            {
                Name = plan.SaveName,
                FolderPath = plan.SaveFolderPath,
                SaveAppearanceOverrides = request.SaveAppearanceOverrides,
                HighlightSelection = request.HighlightSelection,
                HighlightColor = request.HighlightColor,
                Apply = false,
            });
        }

        private static ViewpointSetCameraResponse BuildResponse(
            ViewpointCameraPlan plan,
            bool apply,
            CreateViewpointResponse savePreview)
        {
            return new ViewpointSetCameraResponse
            {
                Apply = apply,
                Applied = false,
                Position = plan.Position,
                Target = plan.Target,
                Direction = plan.Direction,
                Up = plan.Up,
                FocalDistance = plan.FocalDistance,
                Projection = plan.Projection,
                HeightField = plan.HeightField,
                ZoomBox = plan.ZoomBox,
                SaveName = plan.SaveName,
                SaveFolderPath = savePreview == null ? plan.SaveFolderPath : savePreview.FolderPath,
                SaveRequested = plan.SaveRequested,
                SaveNameConflict = savePreview != null && savePreview.NameConflict,
                Saved = false,
                Warnings = new List<string>(),
            };
        }

        internal static ViewpointCameraPlan ReadCamera(Viewpoint viewpoint)
        {
            using (var rotation = viewpoint.Rotation)
            {
                Point3Info direction, up;
                ViewpointCameraPresetPlanHelper.Orientation(rotation.A, rotation.B, rotation.C, rotation.D, out direction, out up);
                return new ViewpointCameraPlan
                {
                    Position = ToPointInfo(viewpoint.Position), Direction = direction, Up = up,
                    FocalDistance = viewpoint.HasFocalDistance ? viewpoint.FocalDistance : 0, HeightField = viewpoint.HeightField,
                    Projection = viewpoint.Projection == ViewpointProjection.Orthographic ? "orthographic" : "perspective",
                };
            }
        }

        internal static void ApplyPlan(Viewpoint viewpoint, ViewpointCameraPlan plan, string operation)
        {
            var position = ToPoint(plan.Position);
            var up = ToVector(plan.Up);

            if (operation == "straighten")
            {
                viewpoint.AlignUp(up);
                return;
            }
            if (operation != "projection") viewpoint.Position = position;
            viewpoint.Projection = plan.Projection == ViewpointCameraPlanHelper.Orthographic
                ? ViewpointProjection.Orthographic
                : ViewpointProjection.Perspective;
            if (operation == "projection")
            {
                viewpoint.HeightField = plan.HeightField.Value;
                return;
            }
            var target = ToPoint(plan.Target);
            PointAndAlign(viewpoint, target, up, plan.FocalDistance);

            if (plan.ZoomBox != null)
            {
                viewpoint.ZoomBox(new BoundingBox3D(ToPoint(plan.ZoomBox.Min), ToPoint(plan.ZoomBox.Max)));
                var zoomHeightField = viewpoint.HeightField;
                viewpoint.Position = position;
                PointAndAlign(viewpoint, target, up, plan.FocalDistance);
                viewpoint.HeightField = zoomHeightField;
            }

            if (plan.HeightField.HasValue)
                viewpoint.HeightField = plan.HeightField.Value;
        }

        private static void PointAndAlign(Viewpoint viewpoint, Point3D target, Vector3D up, double focalDistance)
        {
            viewpoint.FocalDistance = focalDistance;
            viewpoint.RightOffsetAtFocalDistance = 0;
            viewpoint.UpOffsetAtFocalDistance = 0;
            viewpoint.RightOffsetFactor = 0;
            viewpoint.UpOffsetFactor = 0;
            viewpoint.PointAt(target);
            viewpoint.AlignUp(up);
        }

        private static Point3Info ToPointInfo(Point3D point)
        {
            return new Point3Info { X = point.X, Y = point.Y, Z = point.Z };
        }

        private static Point3D ToPoint(Point3Info point)
        {
            return new Point3D(point.X, point.Y, point.Z);
        }

        private static Vector3D ToVector(Point3Info point)
        {
            return new Vector3D(point.X, point.Y, point.Z);
        }
    }
}
