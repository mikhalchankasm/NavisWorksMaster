using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public sealed class ViewpointSetCameraResponse
    {
        public string Operation { get; set; }
        public string CheckpointId { get; set; }
        public bool? CameraMatches { get; set; }
        public bool? ClippingMatches { get; set; }
        public string ObservedProjection { get; set; }
        public Point3Info ObservedDirection { get; set; }
        public Point3Info ObservedUp { get; set; }
        public bool? ProjectionMatches { get; set; }
        public bool? OrientationMatches { get; set; }
        public bool Apply { get; set; }
        public bool Applied { get; set; }
        public Point3Info Position { get; set; }
        public Point3Info EffectivePosition { get; set; }
        public Point3Info Target { get; set; }
        public Point3Info Direction { get; set; }
        public Point3Info Up { get; set; }
        public double FocalDistance { get; set; }
        public string Projection { get; set; }
        public double? HeightField { get; set; }
        public BoundingBoxInfo ZoomBox { get; set; }
        public string SaveName { get; set; }
        public string SaveFolderPath { get; set; }
        public bool SaveRequested { get; set; }
        public bool SaveNameConflict { get; set; }
        public bool Saved { get; set; }
        public int? CreatedFolderCount { get; set; }
        public List<string> Warnings { get; set; }
    }
}
