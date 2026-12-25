using System;
using System.Collections.Generic;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    internal sealed class ViewCheckpointService
    {
        private Snapshot _slot;
        private string _id;

        public ViewpointSetCameraResponse Execute(Document document, ViewpointSetCameraRequest request, string operation)
        {
            try
            {
                ViewCheckpointRules.Validate(request, operation);
                if (operation == "restore_view") ViewCheckpointRules.RequireToken(request.CheckpointId, _id, _slot != null && _slot.Matches(document));
            }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }
            var response = new ViewpointSetCameraResponse
            {
                Operation = operation, Apply = request.Apply == true, CheckpointId = operation == "restore_view" ? _id : null,
                Warnings = new List<string>(),
            };
            if (operation == "capture_view")
            {
                if (!response.Apply) return response;
                var captured = Snapshot.Capture(document);
                _slot?.Dispose();
                _slot = captured;
                response.CheckpointId = _id = Guid.NewGuid().ToString("N");
                response.Applied = true;
                return response;
            }
            response.Position = _slot.Camera.Position;
            response.Direction = _slot.Camera.Direction;
            response.Up = _slot.Camera.Up;
            response.Projection = _slot.Camera.Projection;
            response.HeightField = _slot.Camera.HeightField;
            response.FocalDistance = _slot.Camera.FocalDistance;
            if (!response.Apply) return response;
            using (var original = Snapshot.Capture(document))
            using (var checkpoint = _slot)
            {
                _slot = null;
                _id = null;
                try
                {
                    Apply(document, checkpoint);
                    using (var observed = Snapshot.Capture(document))
                    {
                        response.EffectivePosition = observed.Camera.Position;
                        response.ObservedProjection = observed.Camera.Projection;
                        response.ObservedDirection = observed.Camera.Direction;
                        response.ObservedUp = observed.Camera.Up;
                        response.ProjectionMatches = ViewpointCameraPresetPlanHelper.ProjectionMatches(checkpoint.Camera, observed.Camera.Projection);
                        response.OrientationMatches = ViewpointCameraPresetPlanHelper.OrientationMatches(
                            checkpoint.Camera, observed.Camera.Direction, observed.Camera.Up);
                        response.CameraMatches = ViewCheckpointRules.CameraMatches(checkpoint.Camera, observed.Camera);
                        response.ClippingMatches = SectionMatches(checkpoint, observed);
                        if (response.CameraMatches != true || response.ClippingMatches != true)
                            throw new InvalidOperationException("Checkpoint readback mismatch: camera=" + response.CameraMatches + ", clipping=" + response.ClippingMatches);
                    }
                    response.Applied = true;
                    return response;
                }
                catch (Exception applyError)
                {
                    try
                    {
                        Apply(document, original);
                        using (var observed = Snapshot.Capture(document))
                            if (!ViewCheckpointRules.CameraMatches(original.Camera, observed.Camera) || !SectionMatches(original, observed))
                                throw new InvalidOperationException("Rollback camera/clipping readback mismatch.");
                    }
                    catch (Exception rollbackError)
                    {
                        throw new AgentCommandException(ErrorCodes.CameraStateRestoreFailed,
                            "Checkpoint restore failed: " + applyError.Message + " Rollback failed: " + rollbackError.Message);
                    }
                    throw new AgentCommandException(ErrorCodes.CommandFailed,
                        "Checkpoint restore failed; pre-restore camera and clipping restored. Token consumed. " + applyError.Message);
                }
            }
        }

        private static bool SectionMatches(Snapshot a, Snapshot b) =>
            ViewCheckpointRules.ClippingMatches(a.Mode, a.SectionValues, b.Mode, b.SectionValues);

        private static void Apply(Document document, Snapshot snapshot)
        {
            document.CurrentViewpoint.CopyFrom(snapshot.Viewpoint);
            if (!document.ActiveView.TrySetClippingPlanes(snapshot.Clipping)) document.ActiveView.SetClippingPlanes(snapshot.Clipping);
            document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
        }

        private sealed class Snapshot : IDisposable
        {
            public Viewpoint Viewpoint;
            public ViewpointCameraPlan Camera;
            public string Clipping, Mode;
            public double[] SectionValues;
            private ClashIsolationDocumentIdentity _identity;
            private View _view;

            public bool Matches(Document document) => _identity.Matches(document) && Equals(_view, document.ActiveView);

            public static Snapshot Capture(Document document)
            {
                var snapshot = new Snapshot();
                try
                {
                    snapshot.Viewpoint = document.CurrentViewpoint.CreateCopy();
                    snapshot.Camera = ViewpointCameraCommandService.ReadCamera(snapshot.Viewpoint);
                    snapshot.Clipping = document.ActiveView.GetClippingPlanes();
                    if (string.IsNullOrWhiteSpace(snapshot.Clipping))
                        snapshot.Clipping = "{\"Type\":\"ClipPlaneSet\",\"Version\":1,\"Enabled\":false}";
                    if (snapshot.Clipping.Length > 65536) throw new InvalidOperationException("Checkpoint clipping exceeds 64K characters.");
                    var section = SectionPlaneClippingJson.Read(snapshot.Clipping);
                    if (!section.Readable || section.Planes.Count > 6 || (section.Enabled && section.Mode == "off"))
                        throw new InvalidOperationException("Checkpoint clipping mode is unsupported or unreadable.");
                    snapshot.Mode = section.Mode;
                    var values = new List<double>();
                    if (section.Mode == "planes")
                    {
                        values.Add(section.Linked ? 1 : 0);
                        foreach (var plane in section.Planes)
                            values.AddRange(new[] { plane.Enabled ? 1d : 0d, plane.Normal.X, plane.Normal.Y, plane.Normal.Z, plane.Distance });
                    }
                    if (section.Mode == "box")
                    {
                        var box = SectionBoxClippingParser.Parse(snapshot.Clipping);
                        values.AddRange(new[] { box.Minimum.X, box.Minimum.Y, box.Minimum.Z, box.Maximum.X, box.Maximum.Y, box.Maximum.Z });
                        using (var rotation = Rotation3D.CreateFromEulerAngles(box.EulerRadians.X, box.EulerRadians.Y, box.EulerRadians.Z))
                            foreach (var axis in SectionBoxGeometryRules.AxesFromQuaternion(rotation.A, rotation.B, rotation.C, rotation.D))
                                values.AddRange(new[] { axis.X, axis.Y, axis.Z });
                    }
                    snapshot.SectionValues = values.ToArray();
                    snapshot._identity = ClashIsolationDocumentIdentity.Capture(document);
                    snapshot._view = document.ActiveView;
                    if (!snapshot.Matches(document)) throw new InvalidOperationException("Checkpoint document/model/view identity is unavailable.");
                    return snapshot;
                }
                catch { snapshot.Dispose(); throw; }
            }

            public void Dispose()
            {
                try { Viewpoint?.Dispose(); }
                catch (Exception ex) { Logger.Warn("Could not dispose camera checkpoint: " + ex.Message, "ViewCheckpoint"); }
                Viewpoint = null;
            }
        }
    }
}
