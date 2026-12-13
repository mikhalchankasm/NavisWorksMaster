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
        public bool? AllowHeavy { get; set; }
        public double? MaxSearchRadiusMm { get; set; }
        public bool? PreferInnerCylinder { get; set; }
        public int? MaxSeconds { get; set; }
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
        public string ContactKind { get; set; }
        public double? BboxOverlapDepthMm { get; set; }
        public string DocumentUnits { get; set; }
        public bool UseCenterlines { get; set; }
        public Point3Info PointOnA { get; set; }
        public Point3Info PointOnB { get; set; }
        public bool PointAOnCenterline { get; set; }
        public bool PointBOnCenterline { get; set; }
        public string SideALabel { get; set; }
        public string SideBLabel { get; set; }
        public string MeasuredLeafPathA { get; set; }
        public string MeasuredLeafPathB { get; set; }
        public bool InnerCylinderSelectedA { get; set; }
        public bool InnerCylinderSelectedB { get; set; }
        public BoundingBoxInfo MeasuredLeafBoundsA { get; set; }
        public BoundingBoxInfo MeasuredLeafBoundsB { get; set; }
        public int SideACount { get; set; }
        public int SideBCount { get; set; }
        public int TotalGeometrySideA { get; set; }
        public int TotalGeometrySideB { get; set; }
        public int PrefilteredSideACount { get; set; }
        public int PrefilteredSideBCount { get; set; }
        public string Message { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class MeasurePathCandidate
    {
        public string MatchHandle { get; set; }
        public BoundingBoxInfo Bounds { get; set; }
    }

    public sealed class MeasurePathAmbiguity
    {
        public string Side { get; set; }
        public string DocumentUnits { get; set; }
        public int CandidateCount { get; set; }
        public bool CandidatesTruncated => Candidates.Count < CandidateCount;
        public List<MeasurePathCandidate> Candidates { get; } = new List<MeasurePathCandidate>();

        public static MeasurePathAmbiguity Preview<T>(string side, string units, IList<T> distinctItems,
            Func<IList<T>, string> addHandle, Func<T, BoundingBoxInfo> readBounds)
        {
            var result = new MeasurePathAmbiguity { Side = side, DocumentUnits = units, CandidateCount = distinctItems.Count };
            for (int i = 0; i < Math.Min(10, distinctItems.Count); i++)
            {
                var item = distinctItems[i];
                result.Candidates.Add(new MeasurePathCandidate
                {
                    MatchHandle = addHandle(new[] { item }),
                    Bounds = readBounds(item),
                });
            }
            return result;
        }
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
        public const int DefaultMaxGeometryPerSide = 2000;
        public const long DefaultMaxGeometryPairs = 50000;
        public const int HardMaxGeometryPerSide = 25000;
        public const int BboxPrefilterActivationPairs = 200;
        public const int SeedCandidateCount = 32;
        public const int MaxAllowedSeconds = 180;

        public static bool CanIdentifyMeasuredLeaf(int nativeInputCount, bool hasGeometry, bool hasChildren)
        {
            return nativeInputCount == 1 && hasGeometry && !hasChildren;
        }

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

            if (request.MaxSearchRadiusMm.HasValue &&
                (double.IsNaN(request.MaxSearchRadiusMm.Value) || double.IsInfinity(request.MaxSearchRadiusMm.Value) || request.MaxSearchRadiusMm.Value <= 0))
            {
                return "maxSearchRadiusMm must be a positive finite number.";
            }

            if (request.MaxSeconds.HasValue && (request.MaxSeconds.Value < 1 || request.MaxSeconds.Value > MaxAllowedSeconds))
                return "maxSeconds must be between 1 and " + MaxAllowedSeconds + ".";

            return null;
        }

        public static string DescribeComplexityError(int geometryCountA, int geometryCountB, bool allowHeavy)
        {
            if (geometryCountA > HardMaxGeometryPerSide || geometryCountB > HardMaxGeometryPerSide)
            {
                return "measure_min_distance exceeds the hard " + HardMaxGeometryPerSide +
                       " geometry-item limit per side (side A=" + geometryCountA + ", side B=" + geometryCountB +
                       "). Narrow the selection, use find_items_by_bbox / export_subtree_bounding_boxes and measure 1:1, or run a Clash Detective clearance test.";
            }

            if (!allowHeavy)
            {
                var pairs = (long)geometryCountA * geometryCountB;
                if (geometryCountA > DefaultMaxGeometryPerSide ||
                    geometryCountB > DefaultMaxGeometryPerSide ||
                    pairs > DefaultMaxGeometryPairs)
                {
                    return "measure_min_distance candidate set is too heavy after bbox pre-filtering (side A=" + geometryCountA +
                           ", side B=" + geometryCountB + ", pairs=" + pairs +
                           "; default limits: " + DefaultMaxGeometryPerSide + "/side, " + DefaultMaxGeometryPairs +
                           " pairs). Narrow side A/B, pass maxSearchRadiusMm, use export_subtree_bounding_boxes / find_items_by_bbox to measure 1:1, or pass allowHeavy=true.";
                }
            }

            return null;
        }

        public static double? ComputeBboxOverlapDepthDocUnits(BoundingBoxInfo boxA, BoundingBoxInfo boxB)
        {
            if (boxA == null || boxA.Min == null || boxA.Max == null ||
                boxB == null || boxB.Min == null || boxB.Max == null)
                return null;

            var overlapX = Math.Min(boxA.Max.X, boxB.Max.X) - Math.Max(boxA.Min.X, boxB.Min.X);
            var overlapY = Math.Min(boxA.Max.Y, boxB.Max.Y) - Math.Max(boxA.Min.Y, boxB.Min.Y);
            var overlapZ = Math.Min(boxA.Max.Z, boxB.Max.Z) - Math.Max(boxA.Min.Z, boxB.Min.Z);
            if (overlapX <= 1e-9 || overlapY <= 1e-9 || overlapZ <= 1e-9)
                return null;

            return Math.Min(overlapX, Math.Min(overlapY, overlapZ));
        }

        public static string ClassifyContact(double distanceMm, double? bboxOverlapDepthMm)
        {
            if (distanceMm > 1e-3)
                return "separated";
            if (bboxOverlapDepthMm.HasValue && bboxOverlapDepthMm.Value > 1e-3)
                return "penetrating_or_touching";
            return "touching";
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
