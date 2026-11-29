using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public sealed class MeasureMinDistanceRequest
    {
        public string MatchHandleA { get; set; }
        public string PathA { get; set; }
        public string SelectionSetA { get; set; }
        public string MatchHandleB { get; set; }
        public string PathB { get; set; }
        public string SelectionSetB { get; set; }
        public bool? UseCenterlines { get; set; }
    }

    public sealed class MeasureMinDistanceResponse
    {
        public bool Found { get; set; }
        public double? DistanceDocUnits { get; set; }
        public double? DistanceMm { get; set; }
        public double? DeltaXDocUnits { get; set; }
        public double? DeltaYDocUnits { get; set; }
        public double? DeltaZDocUnits { get; set; }
        public double? DeltaXMm { get; set; }
        public double? DeltaYMm { get; set; }
        public double? DeltaZMm { get; set; }
        public double? HorizontalDistanceMm { get; set; }
        public double? VerticalDistanceMm { get; set; }
        public double? BboxMinDistanceDocUnits { get; set; }
        public double? BboxMinDistanceMm { get; set; }
        public string DocumentUnits { get; set; }
        public bool UseCenterlines { get; set; }
        public Point3Info PointOnA { get; set; }
        public Point3Info PointOnB { get; set; }
        public bool PointAOnCenterline { get; set; }
        public bool PointBOnCenterline { get; set; }
        public string SideALabel { get; set; }
        public string SideBLabel { get; set; }
        public int SideACount { get; set; }
        public int SideBCount { get; set; }
        public string Message { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public enum MeasureSideSelectorKind
    {
        None = 0,
        MatchHandle = 1,
        Path = 2,
        SelectionSet = 3,
    }

    public sealed class MeasureDistanceMetrics
    {
        public double DistanceDocUnits { get; set; }
        public double DistanceMm { get; set; }
        public double DeltaXDocUnits { get; set; }
        public double DeltaYDocUnits { get; set; }
        public double DeltaZDocUnits { get; set; }
        public double DeltaXMm { get; set; }
        public double DeltaYMm { get; set; }
        public double DeltaZMm { get; set; }
        public double HorizontalDistanceMm { get; set; }
        public double VerticalDistanceMm { get; set; }
    }

    public static class MeasureMinDistanceRules
    {
        public static string Validate(MeasureMinDistanceRequest request)
        {
            if (request == null)
                return "Request is required.";

            MeasureSideSelectorKind sideA;
            var errorA = ValidateSide("A", request.MatchHandleA, request.PathA, request.SelectionSetA, out sideA);
            if (errorA != null)
                return errorA;

            MeasureSideSelectorKind sideB;
            var errorB = ValidateSide("B", request.MatchHandleB, request.PathB, request.SelectionSetB, out sideB);
            if (errorB != null)
                return errorB;

            return null;
        }

        public static string ValidateSide(
            string sideLabel,
            string matchHandle,
            string path,
            string selectionSet,
            out MeasureSideSelectorKind kind)
        {
            kind = MeasureSideSelectorKind.None;
            var count = 0;

            if (!string.IsNullOrWhiteSpace(matchHandle))
            {
                kind = MeasureSideSelectorKind.MatchHandle;
                count++;
            }

            if (!string.IsNullOrWhiteSpace(path))
            {
                kind = MeasureSideSelectorKind.Path;
                count++;
            }

            if (!string.IsNullOrWhiteSpace(selectionSet))
            {
                kind = MeasureSideSelectorKind.SelectionSet;
                count++;
            }

            if (count == 0)
                return "Side " + sideLabel + " requires exactly one of matchHandle" + sideLabel + ", path" + sideLabel + ", or selectionSet" + sideLabel + ".";

            if (count > 1)
                return "Side " + sideLabel + " must specify only one of matchHandle" + sideLabel + ", path" + sideLabel + ", or selectionSet" + sideLabel + ".";

            return null;
        }

        public static MeasureDistanceMetrics ComputeMetrics(Point3Info pointA, Point3Info pointB, double docUnitsToMm)
        {
            if (pointA == null)
                throw new ArgumentNullException(nameof(pointA));
            if (pointB == null)
                throw new ArgumentNullException(nameof(pointB));
            if (double.IsNaN(docUnitsToMm) || double.IsInfinity(docUnitsToMm) || docUnitsToMm <= 0)
                throw new ArgumentOutOfRangeException(nameof(docUnitsToMm), "docUnitsToMm must be a positive finite number.");

            var dx = pointB.X - pointA.X;
            var dy = pointB.Y - pointA.Y;
            var dz = pointB.Z - pointA.Z;
            var distDoc = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            var horizDoc = Math.Sqrt(dx * dx + dy * dy);
            var vertDoc = Math.Abs(dz);

            return new MeasureDistanceMetrics
            {
                DistanceDocUnits = distDoc,
                DistanceMm = distDoc * docUnitsToMm,
                DeltaXDocUnits = dx,
                DeltaYDocUnits = dy,
                DeltaZDocUnits = dz,
                DeltaXMm = dx * docUnitsToMm,
                DeltaYMm = dy * docUnitsToMm,
                DeltaZMm = dz * docUnitsToMm,
                HorizontalDistanceMm = horizDoc * docUnitsToMm,
                VerticalDistanceMm = vertDoc * docUnitsToMm,
            };
        }

        public static double? ComputeBboxMinDistanceDocUnits(BoundingBoxInfo boxA, BoundingBoxInfo boxB)
        {
            if (boxA == null || boxA.Min == null || boxA.Max == null ||
                boxB == null || boxB.Min == null || boxB.Max == null)
                return null;

            var dx = AxisGap(boxA.Min.X, boxA.Max.X, boxB.Min.X, boxB.Max.X);
            var dy = AxisGap(boxA.Min.Y, boxA.Max.Y, boxB.Min.Y, boxB.Max.Y);
            var dz = AxisGap(boxA.Min.Z, boxA.Max.Z, boxB.Min.Z, boxB.Max.Z);

            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private static double AxisGap(double minA, double maxA, double minB, double maxB)
        {
            if (maxA < minB)
                return minB - maxA;
            if (maxB < minA)
                return minA - maxB;
            return 0.0;
        }
    }
}
