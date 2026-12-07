using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksSubtreeBoundingBoxTools : NavisworksToolBase
{
    private const int BackgroundHostTimeoutMs = ProtocolConstants.MaximumHostRequestTimeoutMilliseconds;
    private readonly HostBackgroundJobStore _jobs;

    public NavisworksSubtreeBoundingBoxTools(NavisworksToolContext context, HostBackgroundJobStore jobs)
        : base(context)
    {
        _jobs = jobs;
    }

    [McpServerTool]
    [Description("Exports axis-aligned bounding boxes of subtree elements under rootMatchHandle, rootPath, or all model roots at exact depth or penultimate (leaf-parent) level into an atomically verified UTF-8 BOM CSV file. Defaults to dry-run; supports background=true for large subtrees.")]
    [ToolCapabilities(ToolEffects.Files, RequiresHost = true, RequiresDocument = true)]
    public Task<ExportSubtreeBoundingBoxesResponse> ExportSubtreeBoundingBoxes(
        [Description("Required absolute output CSV file path ending in .csv.")] string outputPath,
        [Description("Optional match handle resolving to one subtree root node; pass rootMatchHandle or rootPath, not both. Omit both to walk all model roots.")] string rootMatchHandle = "",
        [Description("Optional exact model-tree path to one subtree root node; pass rootMatchHandle or rootPath, not both.")] string rootPath = "",
        [Description("Level selection mode: penultimate (default, leaf-parent elements) or fixed_depth (relative depth N).")] string levelMode = SubtreeBoundingBoxExportRules.LevelModePenultimate,
        [Description("Target depth relative to root when levelMode=fixed_depth (0=root, 1=children, ..., up to 20). Default is 1.")] int depth = 1,
        [Description("Include hidden items/subtrees. Default is true.")] bool includeHidden = true,
        [Description("Maximum exported rows, clamped to 1..250000. Default is 50000.")] int maxItems = SubtreeBoundingBoxExportRules.DefaultMaxItems,
        [Description("Replace an existing file when apply=true. Default is false.")] bool overwrite = false,
        [Description("False previews and validates without writing, true walks and writes the CSV. Default is false/dry-run.")] bool apply = false,
        [Description("Run in background and poll background_job_status; useful for large subtrees. Default is false.")] bool background = false,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        var request = new ExportSubtreeBoundingBoxesRequest
        {
            OutputPath = outputPath,
            RootMatchHandle = rootMatchHandle,
            RootPath = rootPath,
            LevelMode = levelMode,
            Depth = depth,
            IncludeHidden = includeHidden,
            MaxItems = maxItems,
            Overwrite = overwrite,
            Apply = apply,
        };
        var target = CreateTarget(instanceId, navisworksVersion);
        if (background)
        {
            var started = _jobs.Start("export_subtree_bounding_boxes", async token =>
                (object)await _hostBridgeClient.ExportSubtreeBoundingBoxesAsync(request, token, target, BackgroundHostTimeoutMs));
            return Task.FromResult(new ExportSubtreeBoundingBoxesResponse
            {
                BackgroundOperationId = started.OperationId,
                Applied = false,
                OutputPath = outputPath,
                LevelMode = SubtreeBoundingBoxExportRules.NormalizeLevelMode(levelMode) ?? levelMode,
                Depth = depth,
                Message = BackgroundStartReply.Message(started.OperationId),
                Warnings = { BackgroundStartReply.Message(started.OperationId) },
            });
        }

        return _hostBridgeClient.ExportSubtreeBoundingBoxesAsync(request, cancellationToken, target);
    }
}
