using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NavisHelper.Agent.Contracts;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace NavisHelper.Agent.Services
{
    // Durable evidence only. Restoring this file must never enqueue a native test or mark a document saved.
    internal sealed class ClashRunCheckpoint
    {
        private const int MaximumBytes = 32 * 1024 * 1024;
        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            TypeNameHandling = TypeNameHandling.None,
            MaxDepth = 16,
        };

        internal sealed class Record
        {
            public int Version { get; set; }
            public string Host { get; set; }
            public string Document { get; set; }
            public string Fingerprint { get; set; }
            public ClashRunBatchResponse Run { get; set; }
        }

        private readonly string _root;
        private readonly Record _record;
        private readonly Lazy<string> _fingerprint;
        private readonly List<string> _catalog;
        public int Interval { get; }
        public int? Saved { get; private set; }
        public string FileName { get; private set; }

        internal static string ModelIdentity(string document, Guid id, string source)
        {
            var key = id.ToString("N") + source;
            if (!string.Equals(Path.GetExtension(document), ".nwf", StringComparison.OrdinalIgnoreCase)) return key;
            if (string.IsNullOrWhiteSpace(source)) throw new InvalidDataException("Missing NWF source path.");
            using (var hash = SHA256.Create())
            using (var input = File.OpenRead(Path.Combine(Path.GetDirectoryName(document), source)))
                return key + "/" + Convert.ToBase64String(hash.ComputeHash(input));
        }

        internal ClashRunCheckpoint(string root, int interval, string document, IEnumerable<string> models, List<string> catalog)
        {
            if (string.IsNullOrWhiteSpace(document) || !Path.IsPathRooted(document))
                throw new InvalidDataException("Checkpoints require a saved document.");
            Interval = interval;
            _root = root;
            _catalog = catalog;
            _fingerprint = new Lazy<string>(() =>
            {
                using (var sha = SHA256.Create())
                using (var file = new FileStream(document, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 128, FileOptions.SequentialScan))
                {
                    var digest = Convert.ToBase64String(sha.ComputeHash(file));
                    var identities = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new { models, catalog }));
                    return digest + "/" + Convert.ToBase64String(sha.ComputeHash(identities));
                }
            });
            _record = new Record
            {
                Version = 1,
                Host = Environment.MachineName + "/" + Process.GetCurrentProcess().Id,
                Document = Path.GetFullPath(document),
            };
        }

        private string Resolve(string id)
        {
            const string prefix = "clash-run-";
            Guid parsed;
            if (id == null || id.Length != prefix.Length + 32 || !id.StartsWith(prefix, StringComparison.Ordinal)
                || !Guid.TryParseExact(id.Substring(prefix.Length), "N", out parsed))
                throw new InvalidDataException("Expected a checkpointId from clash_run_batch.");
            return Path.Combine(_root, id + ".json");
        }

        public bool Due(int processed) => Interval > 0 && processed % Interval == 0;

        public void Save(ClashRunBatchResponse snapshot)
        {
            var path = Resolve(snapshot.OperationId);
            _record.Fingerprint = _fingerprint.Value;
            snapshot.CheckpointId = snapshot.OperationId;
            snapshot.CheckpointFile = path;
            snapshot.CheckpointProcessedCount = snapshot.ProcessedTestCount;
            snapshot.CheckpointEveryNTests = Interval;
            _record.Run = snapshot;
            var json = JsonConvert.SerializeObject(_record, Settings);
            _record.Run = null;
            if (Encoding.UTF8.GetByteCount(json) + 3 > MaximumBytes)
                throw new InvalidDataException("Checkpoint would exceed 32 MiB.");
            Directory.CreateDirectory(_root);
            AtomicExport.WriteText(path, Saved.HasValue, json);
            Saved = snapshot.ProcessedTestCount;
            FileName = path;
        }

        public ClashRunBatchResponse Read(string id)
        {
            var path = Resolve(id);
            Record old;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (stream.Length > MaximumBytes) throw new InvalidDataException("Checkpoint exceeds 32 MiB.");
                using (var reader = new StreamReader(stream))
                    old = JsonConvert.DeserializeObject<Record>(reader.ReadToEnd(), Settings);
            }
            if (old == null || old.Version != 1 || old.Run == null || old.Run.OperationId != id || old.Run.CheckpointId != id)
                throw new InvalidDataException("Invalid checkpoint identity or format.");
            if (!string.Equals(old.Document, _record.Document, StringComparison.OrdinalIgnoreCase) ||
                old.Fingerprint != _fingerprint.Value)
                throw new InvalidDataException("The document, appended models or ordered clash test list changed. Recovery refused.");
            var run = old.Run;
            if (run.Tests == null || run.Tests.Count == 0 || run.Tests.Count != run.TotalTestCount || run.TestsTruncated ||
                run.CheckpointProcessedCount != run.ProcessedTestCount || run.ProcessedTestCount != run.SucceededTestCount + run.FailedTestCount ||
                run.SucceededTestCount != run.Tests.Count(t => t?.Status == "completed") || run.FailedTestCount != run.Tests.Count(t => t?.Status == "failed") ||
                run.ProcessedTestCount + run.RemainingTestCount != run.TotalTestCount ||
                run.RemainingTestCount != run.Tests.Count(t => t?.Status == "pending"))
                throw new InvalidDataException("Invalid checkpoint counts.");
            var handles = new HashSet<int>();
            foreach (var row in run.Tests)
            {
                int index;
                if (row == null || row.Index != handles.Count + 1 || !ClashHandleHelper.TryParseTestHandle(row.TestHandle, out index) || index < 1 || index > _catalog.Count ||
                    !handles.Add(index) || _catalog[index - 1].Substring(32) != row.TestName)
                    throw new InvalidDataException("Invalid checkpoint test identity.");
            }
            run.Applied = false;
            run.OperationId = null;
            run.State = "checkpoint";
            run.IsRunning = false;
            run.CheckpointFile = path;
            run.EtaSeconds = null;
            run.Message = "Historical progress only. Verify saved model results before explicitly starting a new run. No tests were scheduled.";
            run.Warnings = new List<string> { "Completed tests may have unsaved results. Checkpoint recovery never restores model changes." };
            return run;
        }
    }
}
