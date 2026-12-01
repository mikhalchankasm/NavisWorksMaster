using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Session;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    /// <summary>
    /// Computes exact 3D minimum clearance between two model item selections using
    /// Navisworks's native <see cref="DocumentClash.TryCalculateMinimumClearance"/> API.
    /// Read-only: does not mutate the document, selection, or Clash Detective tests.
    /// </summary>
    internal sealed class MeasureMinDistanceService
    {
        private const int MaxGeometryDescendantsPerSide = 25000;
        private readonly SearchService _searchService;
        private readonly MatchSessionStore _sessionStore;

        internal MeasureMinDistanceService(SearchService searchService, MatchSessionStore sessionStore)
        {
            _searchService = searchService ?? throw new ArgumentNullException(nameof(searchService));
            _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));
        }

        public MeasureMinDistanceResponse Execute(Document document, MeasureMinDistanceRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            request = request ?? new MeasureMinDistanceRequest();
            var validationError = MeasureMinDistanceRules.Validate(request);
            if (validationError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, validationError);

            var clash = document.GetClash();
            if (clash == null)
                throw new AgentCommandException(ErrorCodes.NoActiveDocument, "Clash Detective API is not available on the active document.");

            string sideALabel;
            var itemsA = ResolveSide(document, "A", request.MatchHandleA, request.PathA, request.SelectionSetA, out sideALabel);
            string sideBLabel;
            var itemsB = ResolveSide(document, "B", request.MatchHandleB, request.PathB, request.SelectionSetB, out sideBLabel);

            var useCenterlines = request.UseCenterlines == true;
            var docUnitsToMm = UnitConversion.ScaleFactor(document.Units, Units.Millimeters);
            if (double.IsNaN(docUnitsToMm) || double.IsInfinity(docUnitsToMm) || docUnitsToMm <= 0)
                docUnitsToMm = 1000.0;

            var response = new MeasureMinDistanceResponse
            {
                DocumentUnits = document.Units.ToString(),
                UseCenterlines = useCenterlines,
                SideALabel = sideALabel,
                SideBLabel = sideBLabel,
                SideACount = itemsA.Count,
                SideBCount = itemsB.Count,
            };

            var boxA = ReadBoundingBoxInfo(itemsA, "side A", response.Warnings);
            var boxB = ReadBoundingBoxInfo(itemsB, "side B", response.Warnings);
            var bboxDistDoc = MeasureMinDistanceRules.ComputeBboxMinDistanceDocUnits(boxA, boxB);
            if (bboxDistDoc.HasValue)
            {
                response.BboxMinDistanceDocUnits = bboxDistDoc.Value;
                response.BboxMinDistanceMm = bboxDistDoc.Value * docUnitsToMm;
            }

            if (itemsA.Count == 0 || itemsB.Count == 0)
            {
                response.Found = false;
                response.Message = itemsA.Count == 0
                    ? "Side A resolved to zero items; cannot measure minimum distance."
                    : "Side B resolved to zero items; cannot measure minimum distance.";
                response.Warnings.Add(response.Message);
                return response;
            }

            EnsureSideComplexityWithinLimit(itemsA, "side A");
            EnsureSideComplexityWithinLimit(itemsB, "side B");

            MinimumClearanceResult clearanceResult;
            var found = clash.TryCalculateMinimumClearance(itemsA, itemsB, useCenterlines, out clearanceResult);
            if (!found || clearanceResult == null ||
                clearanceResult.ClosestPointOnSelection1 == null ||
                clearanceResult.ClosestPointOnSelection2 == null)
            {
                response.Found = false;
                response.Message = "No measurable geometry clearance found between side A and side B.";
                response.Warnings.Add("TryCalculateMinimumClearance returned false (one or both sides may contain no measurable geometry or only hidden/non-solid items).");
                return response;
            }

            var ptA = ToPoint3Info(clearanceResult.ClosestPointOnSelection1);
            var ptB = ToPoint3Info(clearanceResult.ClosestPointOnSelection2);
            var metrics = MeasureMinDistanceRules.ComputeMetrics(ptA, ptB, docUnitsToMm);

            response.Found = true;
            response.PointOnA = ptA;
            response.PointOnB = ptB;
            response.PointAOnCenterline = clearanceResult.Point1OnCenterline;
            response.PointBOnCenterline = clearanceResult.Point2OnCenterline;
            response.DistanceDocUnits = metrics.DistanceDocUnits;
            response.DistanceMm = metrics.DistanceMm;
            response.DeltaXDocUnits = metrics.DeltaXDocUnits;
            response.DeltaYDocUnits = metrics.DeltaYDocUnits;
            response.DeltaZDocUnits = metrics.DeltaZDocUnits;
            response.DeltaXMm = metrics.DeltaXMm;
            response.DeltaYMm = metrics.DeltaYMm;
            response.DeltaZMm = metrics.DeltaZMm;
            response.HorizontalDistanceMm = metrics.HorizontalDistanceMm;
            response.VerticalDistanceMm = metrics.VerticalDistanceMm;
            response.Message = string.Format(
                CultureInfo.InvariantCulture,
                "Minimum 3D distance is {0:F2} mm ({1:F6} {2}); horizontal {3:F2} mm, vertical {4:F2} mm.",
                metrics.DistanceMm,
                metrics.DistanceDocUnits,
                response.DocumentUnits,
                metrics.HorizontalDistanceMm,
                metrics.VerticalDistanceMm);
            return response;
        }

        private ModelItemCollection ResolveSide(
            Document document,
            string sideLabel,
            string matchHandle,
            string path,
            string selectionSet,
            out string resolvedLabel)
        {
            MeasureSideSelectorKind kind;
            var error = MeasureMinDistanceRules.ValidateSide(sideLabel, matchHandle, path, selectionSet, out kind);
            if (error != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, error);

            var collection = new ModelItemCollection();
            switch (kind)
            {
                case MeasureSideSelectorKind.MatchHandle:
                {
                    var trimmed = matchHandle.Trim();
                    IList<ModelItem> items;
                    string reason;
                    if (!_sessionStore.TryGet(trimmed, out items, out reason) || items == null)
                    {
                        if (string.IsNullOrEmpty(reason))
                            reason = "This match handle is no longer in the session store.";
                        throw new AgentCommandException(
                            ErrorCodes.StaleMatchReference,
                            "matchHandle" + sideLabel + " is stale or not found. " + reason + " Re-run find_items and retry.");
                    }

                    foreach (var item in items.Where(i => i != null))
                        collection.Add(item);
                    resolvedLabel = trimmed;
                    return collection;
                }

                case MeasureSideSelectorKind.Path:
                {
                    var trimmed = path.Trim();
                    var resolved = _searchService.ResolveSingleItem(document, string.Empty, trimmed, null);
                    collection.Add(resolved);
                    resolvedLabel = SearchService.PrintItemPath(resolved);
                    return collection;
                }

                case MeasureSideSelectorKind.SelectionSet:
                {
                    var trimmed = selectionSet.Trim();
                    ResolvedSelectionSetReference resolvedSet;
                    if (trimmed.IndexOf('/') >= 0 || trimmed.IndexOf('\\') >= 0)
                    {
                        resolvedSet = SelectionSetReferenceResolver.Resolve(document, new SelectionSetReference { Path = trimmed });
                    }
                    else
                    {
                        try
                        {
                            resolvedSet = SelectionSetReferenceResolver.Resolve(document, new SelectionSetReference { Path = trimmed });
                        }
                        catch (AgentCommandException ex) when (string.Equals(ex.ErrorCode, ErrorCodes.SelectionSetNotFound, StringComparison.OrdinalIgnoreCase))
                        {
                            resolvedSet = SelectionSetReferenceResolver.Resolve(document, new SelectionSetReference { Name = trimmed });
                        }
                    }

                    if (resolvedSet.ExplicitItems != null)
                    {
                        collection.CopyFrom(resolvedSet.ExplicitItems);
                    }
                    else if (resolvedSet.Item != null)
                    {
                        var selected = resolvedSet.Item.GetSelectedItems(document);
                        if (selected != null)
                            collection.CopyFrom(selected);
                    }

                    resolvedLabel = resolvedSet.Path ?? resolvedSet.Name ?? trimmed;
                    return collection;
                }

                default:
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "Side " + sideLabel + " selector is required.");
            }
        }

        private static BoundingBoxInfo ReadBoundingBoxInfo(ModelItemCollection items, string label, IList<string> warnings)
        {
            if (items == null || items.Count == 0)
                return null;

            try
            {
                var box = items.BoundingBox();
                if (box == null || box.IsEmpty)
                    return null;
                return new BoundingBoxInfo
                {
                    Min = ToPoint3Info(box.Min),
                    Max = ToPoint3Info(box.Max),
                };
            }
            catch (Exception ex)
            {
                Logger.Warn("MeasureMinDistanceService: failed to compute bounding box for " + label + ": " + ex.Message);
                warnings.Add("Could not read bounding box for " + label + ": " + ex.Message);
                return null;
            }
        }

        private static void EnsureSideComplexityWithinLimit(ModelItemCollection items, string sideLabel)
        {
            if (items == null || items.Count == 0)
                return;

            var visited = new HashSet<ModelItem>();
            var geometryCount = 0;
            foreach (ModelItem item in items)
            {
                if (item == null)
                    continue;
                if (visited.Add(item) && item.HasGeometry && ++geometryCount > MaxGeometryDescendantsPerSide)
                    ThrowSideTooComplex(sideLabel);

                foreach (ModelItem descendant in item.Descendants)
                {
                    if (descendant != null && visited.Add(descendant) && descendant.HasGeometry && ++geometryCount > MaxGeometryDescendantsPerSide)
                        ThrowSideTooComplex(sideLabel);
                }
            }
        }

        private static void ThrowSideTooComplex(string sideLabel)
        {
            throw new AgentCommandException(
                ErrorCodes.SchemaViolation,
                "measure_min_distance " + sideLabel + " exceeds the " + MaxGeometryDescendantsPerSide +
                " geometry-item safety limit. Narrow the selection to specific elements/sub-groups, or run a Clash Detective clearance test (clash_pair_tests_create + clash_run_batch) for large models.");
        }

        private static Point3Info ToPoint3Info(Point3D point)
        {
            return new Point3Info
            {
                X = point.X,
                Y = point.Y,
                Z = point.Z,
            };
        }
    }
}
