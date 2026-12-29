using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.ApplicationParts;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using NavisHelper.Agent.Session;
using NavisHelper.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace NavisHelper.Agent.Host
{
    internal sealed partial class AgentHostService : IDisposable
    {
        private const int ListenerSlots = 2;
        private const int MaxFrameLengthBytes = ProtocolConstants.MaxFrameLengthBytes;
        private const int ConnectionIdleTimeoutMs = 10000;
        private const int DeferredGateReleaseGraceMs = 5000;
        private const int MaxOperationHistoryCount = 128;
        private static readonly JsonSerializerSettings JsonSettings = CreateJsonSettings();
        private static readonly JsonSerializer JsonDeserializer = JsonSerializer.Create(JsonSettings);

        private readonly object _listenerSync = new object();
        private readonly List<NamedPipeServerStream> _listeners = new List<NamedPipeServerStream>();
        private readonly SemaphoreSlim _requestGate = new SemaphoreSlim(1, 1);
        private readonly ActiveOperationTracker _activeOperations = new ActiveOperationTracker();
        private readonly SearchService _searchService = new SearchService();
        private readonly DocumentCommandService _commandService = new DocumentCommandService();
        private readonly DocumentRefreshService _documentRefreshService = new DocumentRefreshService();
        private readonly ViewpointCameraCommandService _viewpointCameraService;
        private readonly WorldMarkerOverlayService _worldMarkerOverlayService = new WorldMarkerOverlayService();
        private readonly ClashIsolationService _clashIsolationService = new ClashIsolationService();
        private readonly ModelColorSchemeService _modelColorSchemeService = new ModelColorSchemeService();
        private readonly AppearanceProfileService _appearanceProfileService = new AppearanceProfileService();
        private readonly ItemTextureMappingService _itemTextureMappingService = new ItemTextureMappingService();
        private readonly ItemAppearanceService _itemAppearanceService = new ItemAppearanceService();
        private readonly SetAppearanceService _setAppearanceService = new SetAppearanceService();
        private readonly DuplicateGeometryService _duplicateGeometryService = new DuplicateGeometryService();
        private readonly ItemViewpointsService _itemViewpointsService = new ItemViewpointsService();
        private readonly ViewpointBatchService _viewpointBatchService;
        private readonly SelectionBoundingBoxExportService _selectionBoundingBoxExportService = new SelectionBoundingBoxExportService();
        private readonly ViewpointAnimationService _viewpointAnimationService = new ViewpointAnimationService();
        private readonly ViewpointAnimationExportService _viewpointAnimationExportService = new ViewpointAnimationExportService();
        private readonly SectionPlanesService _sectionPlanesService = new SectionPlanesService();
        private readonly SectionBoxService _sectionBoxService = new SectionBoxService();
        private readonly SectionBoxCaptureService _sectionBoxCaptureService = new SectionBoxCaptureService();
        private readonly BoxIsolationService _boxIsolationService = new BoxIsolationService();
        private readonly ClashTestsFromSetsService _clashTestsFromSetsService = new ClashTestsFromSetsService();
        private readonly ClashRuleGroupingService _clashRuleGroupingService = new ClashRuleGroupingService();
        private readonly ClashBatchRunService _clashBatchRunService;
        private readonly SaveDocumentJobService _saveDocumentJobService;
        private readonly FbxLevelExportJobService _fbxLevelExportJobService;
        private readonly FindItemsJobService _findItemsJobService;
        internal FbxLevelExportJobService FbxLevelExportJobs => _fbxLevelExportJobService;
        private readonly NavisworksApplicationCloseService _applicationCloseService;
        private readonly MatchSessionStore _matchSessionStore = new MatchSessionStore();
        private readonly MatchHandleItemsService _matchHandleItemsService;
        private readonly PathSelectionSetService _pathSelectionSetService;
        private readonly SubtreeBoundingBoxExportService _subtreeBoundingBoxExportService;
        private readonly MeasureMinDistanceService _measureMinDistanceService;
        private readonly SavedViewpointTransferService _savedViewpointTransferService = new SavedViewpointTransferService();
        private readonly SelectionSetTransferService _selectionSetTransferService = new SelectionSetTransferService();
        private readonly CommandRouter _commandRouter;
        private readonly object _operationHistorySync = new object();
        private readonly Dictionary<string, OperationRecord> _operationHistory = new Dictionary<string, OperationRecord>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> _operationHistoryOrder = new Queue<string>();

        private SynchronizationContext _uiContext;
        private Control _uiControl;
        private CancellationTokenSource _shutdownCts;
        private string _instanceId;
        private string _pipeName;
        private string _discoveryFilePath;
        private DateTime _startedAtUtc;
        private DateTime? _processStartedAtUtc;
        private bool _isStarted;
        private Document _trackedDocument;
        private string _lastDocumentFileName = string.Empty;
        private string _lastDiscoveryDocumentTitle = string.Empty;
        private string _lastDiscoveryDocumentPath = string.Empty;
        private volatile int _lastKnownModelCount;
        private volatile int _lastKnownRootItemCount;

        internal AgentHostService()
        {
            _viewpointCameraService = new ViewpointCameraCommandService(_commandService);
            _viewpointBatchService = new ViewpointBatchService(_commandService);
            _matchHandleItemsService = new MatchHandleItemsService(_matchSessionStore);
            _pathSelectionSetService = new PathSelectionSetService(_searchService);
            _subtreeBoundingBoxExportService = new SubtreeBoundingBoxExportService(_searchService);
            _measureMinDistanceService = new MeasureMinDistanceService(_searchService, _matchSessionStore);
            _applicationCloseService = new NavisworksApplicationCloseService(_commandService);
            _clashBatchRunService = new ClashBatchRunService(PostToUi);
            _saveDocumentJobService = new SaveDocumentJobService(PostToUi);
            _fbxLevelExportJobService = new FbxLevelExportJobService(PostToUi);
            _findItemsJobService = new FindItemsJobService(PostToUi, _searchService, _matchSessionStore);
            _commandRouter = CreateCommandRouter();
        }
    }
}
