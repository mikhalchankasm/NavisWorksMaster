using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisHelper.Agent.Contracts;
using NavisHelper.Core;
using static NavisHelper.Agent.Services.ClashReportService;
using static NavisHelper.Agent.Services.DocumentCommandService;

namespace NavisHelper.Agent.Services
{
    internal sealed class ClashPanelBcfExportResult
    {
        public int TopicCount { get; set; }
        public List<string> Warnings { get; } = new List<string>();
    }

    internal static class ClashPanelBcfExportService
    {
        internal static ClashPanelBcfExportResult Export(Document document, IEnumerable<ClashResult> results, string bcfPath)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            if (results == null) throw new ArgumentNullException(nameof(results));
            var exported = new ClashPanelBcfExportResult();
            var report = new ClashGenerateReportResponse { MetresPerModelUnit = DocUnitsToMm(document, 1.0) / 1000.0 };
            var seen = new HashSet<Guid>();
            foreach (var result in results)
            {
                if (result == null) continue;
                var name = "clash";
                try
                {
                    name = result.DisplayName ?? name;
                    var guid = result.Guid;
                    if (!seen.Add(guid)) continue;
                    var groups = new Stack<string>();
                    var testName = string.Empty;
                    for (var parent = result.Parent; parent != null; parent = parent.Parent)
                    {
                        if (parent is ClashTest test)
                        {
                            testName = test.DisplayName ?? string.Empty;
                            break;
                        }
                        if (parent is ClashResultGroup group)
                            groups.Push(group.DisplayName ?? string.Empty);
                    }
                    using (var box = BuildClashResultBox(result, 1500, ClashBoxModePoint))
                    using (var viewpoint = box == null ? null : ViewpointCameraHelper.BuildIsoViewpoint(document, box, result.Center, false))
                    {
                        report.Items.Add(new ClashReportItem
                        {
                            ResultGuid = guid.ToString("D"),
                            ResultName = name,
                            TestName = testName,
                            GroupPath = string.Join(" / ", groups),
                            Status = result.Status.ToString(),
                            AssignedTo = GetClashAssignee(result.AssignedTo),
                            Description = result.Description,
                            Distance = TryGetClashDistance(result),
                            Item1Name = GetClashItemNames(result.Selection1, result.Item1, 1).FirstOrDefault() ?? string.Empty,
                            Item2Name = GetClashItemNames(result.Selection2, result.Item2, 1).FirstOrDefault() ?? string.Empty,
                            Item1Path = BuildItemPath(result.Item1),
                            Item2Path = BuildItemPath(result.Item2),
                            CreatedUtc = ReadClashCreatedUtc(result),
                            ClashPoint = result.Center == null ? null : ToPoint3Info(result.Center),
                            ClashBox = ToBoundingBoxInfo(box),
                            Camera = SavedViewpointTransferService.ReadCamera(viewpoint),
                        });
                    }
                }
                catch (Exception ex)
                {
                    exported.Warnings.Add(name + ": " + ex.Message);
                }
            }
            exported.Warnings.AddRange(ClashReportBcfExport.Write(report, bcfPath, Environment.UserName, DateTimeOffset.Now, null));
            var failure = exported.Warnings.FirstOrDefault(warning => warning.StartsWith("BCF export failed:", StringComparison.Ordinal));
            if (failure != null) throw new IOException(failure);
            exported.TopicCount = report.Items.Count;
            return exported;
        }
    }
}
