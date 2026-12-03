using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using NavisHelper.Core;
using Newtonsoft.Json;
using Application = Autodesk.Navisworks.Api.Application;

namespace NavisHelper
{
    [Plugin("NavisHelper.TransferExport", "CBC", DisplayName = "NavisHelper Transfer Export")]
    [AddInPlugin(AddInLocation.None)]
    public sealed class TransferExportAddIn : AddInPlugin
    {
        public override int Execute(params string[] parameters)
        {
            string outputPath = null;
            try
            {
                if (parameters == null || parameters.Length < 2)
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "TransferExport requires <requestJsonPath> <outputJsonPath>.");

                var requestPath = parameters[0]?.Trim();
                outputPath = parameters[1]?.Trim();
                var overwrite = parameters.Length >= 3 &&
                    string.Equals(parameters[2]?.Trim(), "overwrite", StringComparison.OrdinalIgnoreCase);
                if (string.IsNullOrWhiteSpace(requestPath) || !Path.IsPathRooted(requestPath) || !File.Exists(requestPath))
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "TransferExport request file was not found: " + requestPath);
                if (string.IsNullOrWhiteSpace(outputPath) || !Path.IsPathRooted(outputPath))
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "TransferExport output path must be absolute.");

                var document = Application.ActiveDocument;
                if (document == null)
                    throw new AgentCommandException(ErrorCodes.NoActiveDocument, "No active Navisworks document is open in the hidden export session.");

                var requestJson = File.ReadAllText(requestPath, Encoding.UTF8);
                var request = JsonConvert.DeserializeObject<HiddenTransferExportRequest>(requestJson);
                var validationError = HiddenTransferExportHelper.ValidateRequest(request);
                if (!string.IsNullOrEmpty(validationError))
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, validationError);

                var bundle = new HiddenTransferExportBundle
                {
                    SourceDocument = document.FileName ?? string.Empty,
                };

                if (request.ExportSelectionSets)
                {
                    var service = new SelectionSetTransferService();
                    bundle.SelectionSets = service.ExportSnapshot(document, request.SelectionSetsRequest ?? new SelectionSetsSnapshotExportRequest());
                }

                if (request.ExportClashTests)
                {
                    var clashService = new ClashTestTransferSnapshotService();
                    bundle.ClashTests = clashService.ExportSnapshot(document, request.ClashTestsRequest ?? new ClashTestsSnapshotExportRequest());

                    if (request.AutoExportReferencedSets &&
                        !request.ExportSelectionSets &&
                        bundle.ClashTests?.Package != null &&
                        bundle.ClashTests.ReferencedSetPaths != null &&
                        bundle.ClashTests.ReferencedSetPaths.Count > 0)
                    {
                        bundle.ClashTests.Package.ReferencedSetsPackage = ExportReferencedSetsWithClosure(
                            document,
                            bundle.ClashTests.ReferencedSetPaths,
                            request.ReferencedSetsIncludeComments,
                            bundle.Warnings);
                    }
                }

                if (request.ExportViewpoints)
                {
                    var vpService = new SavedViewpointTransferService();
                    bundle.Viewpoints = vpService.ExportSnapshot(document, request.ViewpointsRequest ?? new SavedViewpointsSnapshotExportRequest());
                }

                WriteAtomicJson(outputPath, bundle, overwrite);
                return 0;
            }
            catch (Exception ex)
            {
                Logger.Error(ex.Message, "NavisHelper.TransferExport");
                TryWriteErrorFile(outputPath, ex.Message);
                return 1;
            }
        }

        private static SelectionSetTransferPackage ExportReferencedSetsWithClosure(
            Document document,
            List<string> initialPaths,
            bool includeComments,
            List<string> warnings)
        {
            var setService = new SelectionSetTransferService();
            var needed = new HashSet<string>(
                initialPaths
                    .Select(SavedViewpointTransferHelper.NormalizeRelativePath)
                    .Where(p => !string.IsNullOrEmpty(p)),
                StringComparer.OrdinalIgnoreCase);

            SelectionSetTransferPackage latest = null;
            var missingTransitive = new List<string>();
            for (var pass = 0; pass < HiddenTransferExportConstants.MaxTransitiveSetPasses && needed.Count > 0; pass++)
            {
                var exported = setService.ExportSnapshot(document, new SelectionSetsSnapshotExportRequest
                {
                    SetNames = needed.ToList(),
                    IncludeSearchSets = true,
                    IncludeSelectionSets = true,
                    IncludeComments = includeComments,
                    DetectIdConditions = true,
                });
                latest = exported.Package;
                if (exported.Warnings != null)
                {
                    foreach (var w in exported.Warnings)
                    {
                        if (!string.IsNullOrWhiteSpace(w) && !warnings.Contains(w))
                            warnings.Add(w);
                    }
                }

                missingTransitive.Clear();
                if (latest?.Nodes != null)
                {
                    foreach (var node in latest.Nodes)
                    {
                        var scopePaths = node?.Search?.ScopeSetPaths;
                        if (scopePaths == null) continue;
                        foreach (var raw in scopePaths)
                        {
                            var norm = SavedViewpointTransferHelper.NormalizeRelativePath(raw);
                            if (!string.IsNullOrEmpty(norm) && needed.Add(norm))
                                missingTransitive.Add(norm);
                        }
                    }
                }
                if (missingTransitive.Count == 0)
                    break;
            }

            if (missingTransitive.Count > 0)
            {
                warnings.Add(
                    "Transitive referenced Selection Set dependency chain exceeded " +
                    HiddenTransferExportConstants.MaxTransitiveSetPasses +
                    " passes; " + missingTransitive.Count + " scope set(s) were not auto-exported (first: '" + missingTransitive[0] + "').");
            }
            return latest;
        }

        private static void WriteAtomicJson(string outputPath, HiddenTransferExportBundle bundle, bool overwrite)
        {
            var dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            var json = JsonConvert.SerializeObject(bundle, Formatting.None, new JsonSerializerSettings
            {
                NullValueHandling = NullValueHandling.Ignore,
            });
            var bytes = new UTF8Encoding(false).GetBytes(json);
            var tempPath = outputPath + ".partial." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(tempPath, bytes);
                if (overwrite && File.Exists(outputPath))
                    File.Replace(tempPath, outputPath, null);
                else
                    File.Move(tempPath, outputPath);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); }
                    catch (Exception ex) { Logger.Warn("TransferExportAddIn: failed to clean temp file: " + ex.Message); }
                }
            }
        }

        private static void TryWriteErrorFile(string outputPath, string errorMessage)
        {
            if (string.IsNullOrWhiteSpace(outputPath) || !Path.IsPathRooted(outputPath))
                return;
            try
            {
                var dir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrWhiteSpace(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(outputPath + ".error.txt", errorMessage ?? "Unknown transfer export error.", new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Logger.Warn("TransferExportAddIn: failed to write error sidecar: " + ex.Message);
            }
        }
    }
}
