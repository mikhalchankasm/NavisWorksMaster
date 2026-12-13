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
        private const int MaxGeometryDescendantsPerSide = MeasureMinDistanceRules.HardMaxGeometryPerSide;
        private readonly SearchService _searchService;
        private readonly MatchSessionStore _sessionStore;
        private readonly AutomationClearanceGuard _guard = new AutomationClearanceGuard();
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

        private static bool GuardRequired => AutomationClearanceGuard.Applies(
            typeof(Document).Assembly.GetName().Version.Major, Application.IsAutomated);

        internal void ResetCapture() => _guard.Reset();

        internal CaptureCurrentViewResponse ObserveCapture(Document document, Func<CaptureCurrentViewResponse> capture)
        {
            if (!GuardRequired)
                return capture();
            var generation = _guard.Generation;
            var view = ActiveView(document);
            var result = capture();
            _guard.ObserveCapture(generation, view, result, _clock.ElapsedMilliseconds);
            return result;
        }

        private static View ActiveView(Document document)
        {
            var view = document?.ActiveView;
            // Hidden Automation windows can report 5 x 0 even after a successful
            // 1280 x 720 scene render. ObserveCapture checks the actual image.
            return view == null || view.IsDisposed ? null : view;
        }

        private static void RequireLeaves(ModelItemCollection items, string side)
        {
            foreach (ModelItem item in items)
            {
                CheckStopRequested("measure_min_distance Automation preflight");
                var error = AutomationClearanceGuard.CheckItem(side, item.HasGeometry, item.Children.Any());
                if (error != null)
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, error);
            }
        }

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

            using (request.MaxSeconds.HasValue ? HostRequestDeadline.BeginWithCap(request.MaxSeconds.Value * 1000L) : null)
            {
                return ExecuteCore(document, request);
            }
        }

        private MeasureMinDistanceResponse ExecuteCore(Document document, MeasureMinDistanceRequest request)
        {
            var guarded = GuardRequired;
            if (guarded)
            {
                var error = _guard.Check(ActiveView(document), _clock.ElapsedMilliseconds);
                if (error != null)
                    throw new AgentCommandException(ErrorCodes.CommandFailed, error);
            }
            var clash = document.GetClash();
            if (clash == null)
                throw new AgentCommandException(ErrorCodes.NoActiveDocument, "Clash Detective API is not available on the active document.");

            string sideALabel;
            var itemsA = ResolveSide(document, "A", request.MatchHandleA, request.PathA, request.SelectionSetA, out sideALabel);
            string sideBLabel;
            var itemsB = ResolveSide(document, "B", request.MatchHandleB, request.PathB, request.SelectionSetB, out sideBLabel);

            if (guarded)
            {
                RequireLeaves(itemsA, "A");
                RequireLeaves(itemsB, "B");
            }

            var useCenterlines = request.UseCenterlines == true;
            var allowHeavy = request.AllowHeavy == true;
            var docUnitsToMm = MillimetersPerDocUnit(document);

            var response = new MeasureMinDistanceResponse
            {
                DocumentUnits = document.Units.ToString(),
                UseCenterlines = useCenterlines,
                SideALabel = sideALabel,
                SideBLabel = sideBLabel,
                SideACount = itemsA.Count,
                SideBCount = itemsB.Count,
            };

            List<GeometryCandidate> geomA = null, geomB = null;
            if (request.PreferInnerCylinder == true && itemsA.Count > 0 && itemsB.Count > 0)
            {
                geomA = CollectGeometryCandidates(itemsA, "side A");
                geomB = CollectGeometryCandidates(itemsB, "side B");
                response.TotalGeometrySideA = geomA.Count;
                response.TotalGeometrySideB = geomB.Count;
                response.InnerCylinderSelectedA = Narrow(geomA, "A", response.Warnings);
                response.InnerCylinderSelectedB = Narrow(geomB, "B", response.Warnings);
                if (response.InnerCylinderSelectedA) itemsA = ToCollection(geomA);
                if (response.InnerCylinderSelectedB) itemsB = ToCollection(geomB);
                if (!response.InnerCylinderSelectedA && !response.InnerCylinderSelectedB)
                    response.Warnings.Add("No multi-geometry side. No inner cylinder selected.");
            }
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

            if (geomA == null)
            {
                geomA = CollectGeometryCandidates(itemsA, "side A");
                geomB = CollectGeometryCandidates(itemsB, "side B");
                response.TotalGeometrySideA = geomA.Count;
                response.TotalGeometrySideB = geomB.Count;
            }

            if (geomA.Count == 0 || geomB.Count == 0)
            {
                response.Found = false;
                response.Message = "No measurable geometry clearance found between side A and side B.";
                response.Warnings.Add("One or both sides contain zero geometry-bearing items.");
                return response;
            }

            var activeA = geomA;
            var activeB = geomB;
            if (request.MaxSearchRadiusMm.HasValue && boxA != null && boxB != null)
            {
                var radiusDoc = request.MaxSearchRadiusMm.Value / docUnitsToMm;
                activeA = FilterByBboxDistance(activeA, boxB, radiusDoc);
                activeB = FilterByBboxDistance(activeB, boxA, radiusDoc);
                if (activeA.Count == 0 || activeB.Count == 0)
                {
                    response.PrefilteredSideACount = activeA.Count;
                    response.PrefilteredSideBCount = activeB.Count;
                    response.Found = false;
                    response.Message = string.Format(
                        CultureInfo.InvariantCulture,
                        "No geometry items within maxSearchRadiusMm={0:F1} mm (AABB distance {1:F1} mm).",
                        request.MaxSearchRadiusMm.Value,
                        response.BboxMinDistanceMm.GetValueOrDefault(0));
                    return response;
                }
            }

            MinimumClearanceResult clearanceResult = null;
            ModelItemCollection measuredA = null, measuredB = null;
            var found = false;
            var solvedByPrefilter = false;

            // A seed and a second exact pass would be two back-to-back native calls.
            if (!guarded && (long)activeA.Count * activeB.Count > MeasureMinDistanceRules.BboxPrefilterActivationPairs &&
                boxA != null && boxB != null)
            {
                CheckStopRequested("measure_min_distance pre-filter");
                var rankedA = RankByBboxDistance(activeA, boxB);
                var rankedB = RankByBboxDistance(activeB, boxA);
                var seedA = rankedA.Take(MeasureMinDistanceRules.SeedCandidateCount).ToList();
                var seedB = rankedB.Take(MeasureMinDistanceRules.SeedCandidateCount).ToList();

                MinimumClearanceResult seedResult;
                measuredA = ToCollection(seedA);
                measuredB = ToCollection(seedB);
                var seedFound = clash.TryCalculateMinimumClearance(measuredA, measuredB, useCenterlines, out seedResult);
                CheckStopRequested("measure_min_distance seed clearance");
                if (seedFound &&
                    seedResult != null &&
                    seedResult.ClosestPointOnSelection1 != null &&
                    seedResult.ClosestPointOnSelection2 != null)
                {
                    var seedDistDoc = MeasureMinDistanceRules.ComputeMetrics(
                        ToPoint3Info(seedResult.ClosestPointOnSelection1),
                        ToPoint3Info(seedResult.ClosestPointOnSelection2),
                        docUnitsToMm).DistanceDocUnits;
                    var cutoff = seedDistDoc + 1e-6;
                    var prunedA = rankedA.Where(entry => entry.BboxDistanceToOpposite <= cutoff).Select(entry => entry.Candidate).ToList();
                    var prunedB = rankedB.Where(entry => entry.BboxDistanceToOpposite <= cutoff).Select(entry => entry.Candidate).ToList();

                    if (prunedA.Count > 0 && prunedB.Count > 0)
                    {
                        activeA = prunedA;
                        activeB = prunedB;
                        if (seedDistDoc <= 1e-9 || (prunedA.Count <= seedA.Count && prunedB.Count <= seedB.Count))
                        {
                            clearanceResult = seedResult;
                            found = true;
                            solvedByPrefilter = true;
                        }
                    }
                }
            }

            response.PrefilteredSideACount = activeA.Count;
            response.PrefilteredSideBCount = activeB.Count;

            if (!solvedByPrefilter)
            {
                var complexityError = MeasureMinDistanceRules.DescribeComplexityError(activeA.Count, activeB.Count, allowHeavy);
                if (complexityError != null)
                    throw new AgentCommandException(ErrorCodes.TooHeavy, complexityError);

                CheckStopRequested("measure_min_distance clearance");
                measuredA = activeA.Count == geomA.Count && !request.MaxSearchRadiusMm.HasValue ? itemsA : ToCollection(activeA);
                measuredB = activeB.Count == geomB.Count && !request.MaxSearchRadiusMm.HasValue ? itemsB : ToCollection(activeB);
                if (guarded)
                {
                    var error = _guard.TryBegin(ActiveView(document), _clock.ElapsedMilliseconds);
                    if (error != null)
                        throw new AgentCommandException(ErrorCodes.CommandFailed, error);
                }
                try
                {
                    found = clash.TryCalculateMinimumClearance(measuredA, measuredB, useCenterlines, out clearanceResult);
                }
                finally
                {
                    if (guarded)
                        _guard.Finish(_clock.ElapsedMilliseconds);
                }
                CheckStopRequested("measure_min_distance clearance");
            }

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

            double? bboxOverlapDepthMm = null;
            if (metrics.DistanceMm <= 1e-3)
            {
                var nearestBoxA = FindClosestCandidateBox(activeA, ptA) ?? boxA;
                var nearestBoxB = FindClosestCandidateBox(activeB, ptB) ?? boxB;
                var overlapDoc = MeasureMinDistanceRules.ComputeBboxOverlapDepthDocUnits(nearestBoxA, nearestBoxB);
                if (overlapDoc.HasValue)
                    bboxOverlapDepthMm = overlapDoc.Value * docUnitsToMm;
            }

            var contactKind = MeasureMinDistanceRules.ClassifyContact(metrics.DistanceMm, bboxOverlapDepthMm);
            if (string.Equals(contactKind, "penetrating_or_touching", StringComparison.Ordinal))
            {
                response.Warnings.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "Measured clearance is 0 mm and closest bounding boxes overlap by {0:F2} mm (contactKind=penetrating_or_touching). Run a Clash Detective hard test if exact mesh penetration depth is required.",
                    bboxOverlapDepthMm.GetValueOrDefault(0)));
            }

            response.Found = true;
            BoundingBoxInfo boundsA, boundsB;
            response.MeasuredLeafPathA = MeasuredLeaf(measuredA, "A", response.Warnings, out boundsA);
            response.MeasuredLeafPathB = MeasuredLeaf(measuredB, "B", response.Warnings, out boundsB);
            response.MeasuredLeafBoundsA = boundsA;
            response.MeasuredLeafBoundsB = boundsB;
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
            response.ContactKind = contactKind;
            response.BboxOverlapDepthMm = bboxOverlapDepthMm;
            response.Message = string.Format(
                CultureInfo.InvariantCulture,
                "Minimum 3D distance is {0:F2} mm ({1:F6} {2}); horizontal {3:F2} mm, vertical {4:F2} mm ({5}).",
                metrics.DistanceMm,
                metrics.DistanceDocUnits,
                response.DocumentUnits,
                metrics.HorizontalDistanceMm,
                metrics.VerticalDistanceMm,
                contactKind);
            return response;
        }

        // The native result exposes points only. Inspect exactly the inputs that produced them,
        // including a successful seed pass, never a smaller list derived from its distance.
        private static string MeasuredLeaf(ModelItemCollection input, string side, IList<string> warnings, out BoundingBoxInfo bounds)
        {
            bounds = null;
            try
            {
                var item = input.Count == 1 ? input.First() : null;
                if (item != null && MeasureMinDistanceRules.CanIdentifyMeasuredLeaf(input.Count, item.HasGeometry, item.Children.Any()))
                {
                    var path = SearchService.PrintItemPath(item);
                    bounds = ReadBoundingBoxInfo(input, "measured leaf " + side, warnings);
                    return path;
                }
                warnings.Add("Side " + side + " is an aggregate. The native result does not identify its closest leaf. Retry with a single geometry leaf.");
            }
            catch (Exception ex)
            {
                Logger.Warn("MeasureMinDistanceService: failed to read measured leaf " + side + ": " + ex.Message);
                warnings.Add("Could not read measured leaf details for side " + side + ".");
            }
            return null;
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
                    var matches = _searchService.ResolveExactPathCandidates(document, trimmed);
                    if (matches.Count == 0)
                        throw new AgentCommandException(ErrorCodes.CommandFailed, "path" + sideLabel
                            + " was not found. Use the exact printed path or replace it with matchHandle" + sideLabel + " from find_items.");
                    if (matches.Count > 1)
                    {
                        var preview = MeasurePathAmbiguity.Preview(sideLabel, document.Units.ToString(), matches,
                            _sessionStore.Add, ReadCandidateBounds);
                        var json = Newtonsoft.Json.JsonConvert.SerializeObject(preview, new Newtonsoft.Json.JsonSerializerSettings
                        {
                            ContractResolver = new Newtonsoft.Json.Serialization.CamelCasePropertyNamesContractResolver(),
                            NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore,
                        });
                        throw new AgentCommandException(ErrorCodes.CommandFailed,
                            "Ambiguous path" + sideLabel + ". Inspect candidates and replace path" + sideLabel
                            + " with one matchHandle" + sideLabel + ". No measurement performed. " + json);
                    }
                    collection.Add(matches[0]);
                    resolvedLabel = SearchService.PrintItemPath(matches[0]);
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

        private static BoundingBoxInfo ReadCandidateBounds(ModelItem item)
        {
            using (var items = new ModelItemCollection { item })
                return ReadBoundingBoxInfo(items, "path candidate", new List<string>());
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

        private static bool Narrow(List<GeometryCandidate> leaves, string side, List<string> warnings)
        {
            if (leaves.Count < 2) return false;
            var parent = leaves[0].Item.Parent;
            if (leaves.Count == 2 && parent != null && parent.Equals(leaves[1].Item.Parent))
            {
                CheckStopRequested("measure_min_distance cylinder check");
                var first = CylinderMeshReader.Read(leaves[0].Item);
                CheckStopRequested("measure_min_distance cylinder check");
                var second = first == null ? null : CylinderMeshReader.Read(leaves[1].Item);
                double r1, r2;
                var index = InnerCylinderPair.Select(first, second, out r1, out r2);
                CheckStopRequested("measure_min_distance cylinder check");
                if (index >= 0)
                {
                    leaves.RemoveAt(1 - index);
                    warnings.Add(string.Format(CultureInfo.InvariantCulture,
                        "Side {0}: selected inner of two nested coaxial sibling cylinders (radii {1:G6} and {2:G6} document units). Material unknown.",
                        side, Math.Min(r1, r2), Math.Max(r1, r2)));
                    return true;
                }
            }
            throw new AgentCommandException(ErrorCodes.SchemaViolation, "Side " + side +
                " is ambiguous. Cannot verify exactly two nested coaxial sibling cylinders. Pass a single-leaf handle or disable preferInnerCylinder.");
        }

        private static List<GeometryCandidate> CollectGeometryCandidates(ModelItemCollection items, string sideLabel)
        {
            var result = new List<GeometryCandidate>();
            if (items == null || items.Count == 0)
                return result;

            var visited = new HashSet<ModelItem>();
            var checkedCount = 0;
            foreach (ModelItem item in items)
            {
                if (item == null)
                    continue;
                TryCollectGeometryCandidate(item, sideLabel, visited, result, ref checkedCount);

                foreach (ModelItem descendant in item.Descendants)
                {
                    if (descendant == null)
                        continue;
                    TryCollectGeometryCandidate(descendant, sideLabel, visited, result, ref checkedCount);
                }
            }

            return result;
        }

        private static void TryCollectGeometryCandidate(
            ModelItem node,
            string sideLabel,
            HashSet<ModelItem> visited,
            List<GeometryCandidate> result,
            ref int checkedCount)
        {
            if (++checkedCount % 256 == 0)
            {
                var deadline = HostRequestDeadline.Current;
                if (deadline != null)
                {
                    deadline.ReportProgress(result.Count, 0);
                    CheckStopRequested("measure_min_distance geometry scan (" + sideLabel + ")");
                }
            }

            if (!visited.Add(node) || !node.HasGeometry)
                return;

            if (result.Count >= MaxGeometryDescendantsPerSide)
            {
                throw new AgentCommandException(
                    ErrorCodes.TooHeavy,
                    "measure_min_distance " + sideLabel + " exceeds the hard " + MaxGeometryDescendantsPerSide +
                    " geometry-item limit. Narrow the selection, use export_subtree_bounding_boxes / find_items_by_bbox and measure 1:1, or run a Clash Detective clearance test.");
            }

            result.Add(new GeometryCandidate(node));
        }

        private static List<GeometryCandidate> FilterByBboxDistance(
            List<GeometryCandidate> candidates,
            BoundingBoxInfo oppositeBox,
            double maxRadiusDoc)
        {
            var kept = new List<GeometryCandidate>();
            foreach (var candidate in candidates)
            {
                var dist = MeasureMinDistanceRules.ComputeBboxMinDistanceDocUnits(candidate.GetBox(), oppositeBox);
                if (!dist.HasValue || dist.Value <= maxRadiusDoc + 1e-6)
                    kept.Add(candidate);
            }
            return kept;
        }

        private static List<RankedGeometryCandidate> RankByBboxDistance(
            List<GeometryCandidate> candidates,
            BoundingBoxInfo oppositeBox)
        {
            var ranked = new List<RankedGeometryCandidate>(candidates.Count);
            foreach (var candidate in candidates)
            {
                var dist = MeasureMinDistanceRules.ComputeBboxMinDistanceDocUnits(candidate.GetBox(), oppositeBox);
                ranked.Add(new RankedGeometryCandidate(candidate, dist.GetValueOrDefault(0.0)));
            }
            ranked.Sort((left, right) => left.BboxDistanceToOpposite.CompareTo(right.BboxDistanceToOpposite));
            return ranked;
        }

        private static BoundingBoxInfo FindClosestCandidateBox(List<GeometryCandidate> candidates, Point3Info point)
        {
            if (candidates == null || candidates.Count == 0 || point == null)
                return null;

            var pointBox = new BoundingBoxInfo { Min = point, Max = point };
            BoundingBoxInfo bestBox = null;
            var bestDist = double.PositiveInfinity;
            var bestVolume = double.PositiveInfinity;
            foreach (var candidate in candidates)
            {
                var box = candidate.GetBox();
                var dist = MeasureMinDistanceRules.ComputeBboxMinDistanceDocUnits(box, pointBox);
                if (!dist.HasValue)
                    continue;
                var volume = ComputeBoxVolume(box);
                if (dist.Value < bestDist - 1e-9 ||
                    (Math.Abs(dist.Value - bestDist) <= 1e-9 && volume < bestVolume))
                {
                    bestDist = dist.Value;
                    bestVolume = volume;
                    bestBox = box;
                }
            }
            return bestBox;
        }

        private static double ComputeBoxVolume(BoundingBoxInfo box)
        {
            if (box == null || box.Min == null || box.Max == null)
                return double.PositiveInfinity;
            return Math.Max(0, box.Max.X - box.Min.X) *
                   Math.Max(0, box.Max.Y - box.Min.Y) *
                   Math.Max(0, box.Max.Z - box.Min.Z);
        }

        private static ModelItemCollection ToCollection(IEnumerable<GeometryCandidate> candidates)
        {
            var collection = new ModelItemCollection();
            foreach (var candidate in candidates)
                collection.Add(candidate.Item);
            return collection;
        }

        private static ModelItemCollection ToCollection(IEnumerable<RankedGeometryCandidate> candidates)
        {
            var collection = new ModelItemCollection();
            foreach (var entry in candidates)
                collection.Add(entry.Candidate.Item);
            return collection;
        }

        // One conversion table for every mm <-> document-units path (#629): an unknown unit is an
        // error, never a silent metre assumption that would scale every distance by up to 1000x.
        private static double MillimetersPerDocUnit(Document document)
        {
            var units = document.Units.ToString();
            try
            {
                return ClashToleranceUnitConverter.ToMillimeters(1.0, units);
            }
            catch (ArgumentOutOfRangeException)
            {
                throw new AgentCommandException(ErrorCodes.CommandFailed,
                    "Unsupported Navisworks document units: " + units + ". Distances cannot be converted to millimetres.");
            }
        }

        private static void CheckStopRequested(string stage)
        {
            var deadline = HostRequestDeadline.Current;
            if (deadline == null || !deadline.ShouldStop)
                return;

            if (deadline.IsCancelled)
                throw new AgentCommandException(ErrorCodes.OperationCancelled, stage + " was cancelled.");

            throw new AgentCommandException(ErrorCodes.RequestTimeout, stage + " exceeded the configured time budget (maxSeconds / host deadline). Narrow the selection or use maxSearchRadiusMm.");
        }

        private sealed class GeometryCandidate
        {
            private bool _boxLoaded;
            private BoundingBoxInfo _box;

            public GeometryCandidate(ModelItem item)
            {
                Item = item;
            }

            public ModelItem Item { get; }

            public BoundingBoxInfo GetBox()
            {
                if (_boxLoaded)
                    return _box;
                _boxLoaded = true;
                try
                {
                    var box = Item.BoundingBox();
                    if (box != null && !box.IsEmpty)
                    {
                        _box = new BoundingBoxInfo
                        {
                            Min = ToPoint3Info(box.Min),
                            Max = ToPoint3Info(box.Max),
                        };
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn("MeasureMinDistanceService: failed to read leaf bbox: " + ex.Message);
                }
                return _box;
            }
        }

        private sealed class RankedGeometryCandidate
        {
            public RankedGeometryCandidate(GeometryCandidate candidate, double bboxDistanceToOpposite)
            {
                Candidate = candidate;
                BboxDistanceToOpposite = bboxDistanceToOpposite;
            }

            public GeometryCandidate Candidate { get; }
            public double BboxDistanceToOpposite { get; }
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
