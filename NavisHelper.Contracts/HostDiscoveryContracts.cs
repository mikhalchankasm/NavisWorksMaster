using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public sealed class InstanceDiscoveryRecord
    {
        public string ProtocolVersion { get; set; }
        public string InstanceId { get; set; }
        public string PipeName { get; set; }
        public int Pid { get; set; }
        public string NavisworksVersion { get; set; }
        public string DocumentTitle { get; set; }
        public string DocumentPath { get; set; }
        public DateTime StartedAtUtc { get; set; }
        public DateTime? ProcessStartedAtUtc { get; set; }
        public string PluginVersion { get; set; }
        public string PluginAssemblyPath { get; set; }
        public DateTime? PluginAssemblyLastWriteUtc { get; set; }
        public long? PluginAssemblyLength { get; set; }
        public string HostLogFilePath { get; set; }
    }

    public sealed class ListNavisworksHostsResponse
    {
        public List<NavisworksHostInfo> Hosts { get; set; } = new List<NavisworksHostInfo>();
    }

    public sealed class NavisworksHostInfo
    {
        public string ProtocolVersion { get; set; }
        public string InstanceId { get; set; }
        public string PipeName { get; set; }
        public int Pid { get; set; }
        public string NavisworksVersion { get; set; }
        public string DocumentTitle { get; set; }
        public DateTime StartedAtUtc { get; set; }
        public DateTime? ProcessStartedAtUtc { get; set; }
        public string PluginVersion { get; set; }
        public string PluginAssemblyPath { get; set; }
        public DateTime? PluginAssemblyLastWriteUtc { get; set; }
        public long? PluginAssemblyLength { get; set; }
        public string HostLogFilePath { get; set; }
    }

    public sealed class McpDiagnosticsResponse
    {
        public string McpServerVersion { get; set; }
        public string ProtocolVersion { get; set; }
        public string LogFilePath { get; set; }
        public string InstancesDirectory { get; set; }
        public List<NavisworksHostInfo> Hosts { get; set; } = new List<NavisworksHostInfo>();
    }

    public sealed class McpRecentCallsResponse
    {
        public string LogFilePath { get; set; }
        public int RequestedLineCount { get; set; }
        public int ReturnedLineCount { get; set; }
        public List<string> Lines { get; set; } = new List<string>();
    }

    public sealed class McpErrorContractResponse
    {
        public List<McpErrorContractItem> Errors { get; set; } = new List<McpErrorContractItem>();
    }

    public sealed class McpErrorContractItem
    {
        public string ErrorCode { get; set; }
        public string Meaning { get; set; }
        public string RecommendedAction { get; set; }
        public bool Retryable { get; set; }
    }

    public sealed class NavisworksRecentFilesResponse
    {
        public string RequestedNavisworksVersion { get; set; }
        public int ReturnedFileCount { get; set; }
        public List<NavisworksRecentFileInfo> Files { get; set; } = new List<NavisworksRecentFileInfo>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class NavisworksRecentFileInfo
    {
        public string NavisworksVersion { get; set; }
        public string RegistryVersion { get; set; }
        public int Slot { get; set; }
        public string DisplayName { get; set; }
        public string Path { get; set; }
        public DateTime? LastOpenedUtc { get; set; }
        public DateTime? LastOpenedLocal { get; set; }
        public bool Exists { get; set; }
    }

    public sealed class StartNavisworksResponse
    {
        public bool Started { get; set; }
        public bool ProcessCreated { get; set; }
        public bool ProcessExited { get; set; }
        public int? ExitCode { get; set; }
        public int? ProcessId { get; set; }
        public string NavisworksVersion { get; set; }
        public string RoamerPath { get; set; }
        public string FilePath { get; set; }
        public bool? CloudStubDetected { get; set; }
        public bool OpenedRecentFile { get; set; }
        public NavisworksRecentFileInfo RecentFile { get; set; }
        public bool WaitedForHost { get; set; }
        public bool HostReady { get; set; }
        public NavisworksHostInfo Host { get; set; }
        public string Outcome { get; set; }
        public string FailureReason { get; set; }
        public long StartupElapsedMs { get; set; }
        public long ElapsedMs { get; set; }
        public string ElapsedHuman { get; set; }
        public string Message { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public static class StartNavisworksOutcomes
    {
        public const string ProcessCreated = "process_created";
        public const string HostReady = "host_ready";
        public const string ProcessExited = "process_exited";
        public const string HostTimeout = "host_timeout";

        /// <summary>
        /// No process was started: a ready host of the requested version already had
        /// the requested document open. ProcessCreated is false and ProcessId is that
        /// host's pid.
        /// </summary>
        public const string AttachedToExistingHost = "attached_to_existing_host";
    }

    public sealed class McpTaskTimerStartResponse
    {
        public string TimerId { get; set; }
        public string TaskName { get; set; }
        public DateTime StartedAtUtc { get; set; }
        public string Message { get; set; }
    }

    public sealed class McpTaskTimerFinishResponse
    {
        public string TimerId { get; set; }
        public string TaskName { get; set; }
        public DateTime StartedAtUtc { get; set; }
        public DateTime CompletedAtUtc { get; set; }
        public long ElapsedMs { get; set; }
        public string ElapsedHuman { get; set; }
        public bool ShouldReportToUser { get; set; }
        public string UserMessage { get; set; }
    }

    public sealed class ActiveModelContextResponse
    {
        public HostStatusResponse HostStatus { get; set; }
        public ListRootItemsResponse RootItems { get; set; }
        public List<string> RootItemNames { get; set; } = new List<string>();
        public int? SavedViewpointTotalItemCount { get; set; }
        public int? SavedViewpointReturnedItemCount { get; set; }
        public int? SelectionSetTotalItemCount { get; set; }
        public int? SelectionSetReturnedItemCount { get; set; }
        public List<string> SearchGuidance { get; set; } = new List<string>();
        public List<string> RecommendedWorkflow { get; set; } = new List<string>();
    }

    public static class ActiveModelContextRootFormats
    {
        public const string Full = "full";
        public const string Names = "names";

        public static bool TryNormalize(string value, out string normalized)
        {
            normalized = null;
            var format = string.IsNullOrWhiteSpace(value) ? Full : value.Trim();
            if (string.Equals(format, Full, StringComparison.OrdinalIgnoreCase))
                normalized = Full;
            else if (string.Equals(format, Names, StringComparison.OrdinalIgnoreCase))
                normalized = Names;
            return normalized != null;
        }
    }

    public static class RootItemNames
    {
        public static List<string> From(ListRootItemsResponse rootItems)
        {
            var names = new List<string>();
            if (rootItems == null || rootItems.Items == null)
                return names;

            foreach (var item in rootItems.Items)
            {
                if (item == null)
                    continue;
                var name = string.IsNullOrWhiteSpace(item.DisplayName) ? item.FileName : item.DisplayName;
                if (!string.IsNullOrWhiteSpace(name))
                    names.Add(name);
            }

            return names;
        }
    }

    public sealed class McpHealthCheckResponse
    {
        public bool Ok { get; set; }
        public bool ReadOnlyMode { get; set; }
        public string Verdict { get; set; }
        public string ProtocolVersion { get; set; }
        public string InstanceId { get; set; }
        public int? Pid { get; set; }
        public string NavisworksVersion { get; set; }
        public string DocumentTitle { get; set; }
        public string McpServerVersion { get; set; }
        public string PluginVersion { get; set; }
        public string PluginAssemblyPath { get; set; }
        public DateTime? PluginAssemblyLastWriteUtc { get; set; }
        public long? PluginAssemblyLength { get; set; }
        public string HostLogFilePath { get; set; }
        public double? WorkingSetMb { get; set; }
        public int? RootItemCount { get; set; }
        public string LogFilePath { get; set; }
        public List<McpHealthCheckStep> Checks { get; set; } = new List<McpHealthCheckStep>();
        public List<string> RecommendedActions { get; set; } = new List<string>();
    }

    public sealed class McpHealthCheckStep
    {
        public string Name { get; set; }
        public bool Ok { get; set; }
        public long ElapsedMs { get; set; }
        public string ErrorCode { get; set; }
        public string ErrorMessage { get; set; }
    }
}
