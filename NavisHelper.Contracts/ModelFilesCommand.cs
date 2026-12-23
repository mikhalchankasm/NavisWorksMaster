using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class ModelFilesRequest
    {
        public string Operation { get; set; }
        public List<string> Paths { get; set; }
        public bool Apply { get; set; }
        public string PreviewId { get; set; }
    }

    public sealed class ModelFilesResponse
    {
        public string Operation { get; set; }
        public string DocumentPath { get; set; }
        public string[] Paths { get; set; }
        public int ModelCountBefore { get; set; }
        public int? ModelCountAfter { get; set; }
        public string PreviewId { get; set; }
        public string Status { get; set; }
        public string Warning { get; set; }
    }

    public sealed class ModelFilesCommand
    {
        private string _id;
        private string[] _snapshot;
        private DateTime _expires;

        public void Invalidate() => _id = null;

        public ModelFilesResponse Run(ModelFilesRequest request, string document, Func<int> modelCount,
            Func<string, string> inspect, Func<bool> stop, Func<string[], bool> append, Func<string[], bool> merge, Action invalidate)
        {
            var operation = request?.Operation?.Trim().ToLowerInvariant();
            if (operation != "append" && operation != "merge")
                throw new ArgumentException("Choose append or merge.");
            if (request.Paths == null || request.Paths.Count < 1 || request.Paths.Count > 64)
                throw new ArgumentException("Provide 1 to 64 absolute file paths.");
            if (!request.Apply && !string.IsNullOrEmpty(request.PreviewId))
                throw new ArgumentException("Use previewId only with apply=true.");

            if (request.Apply && (_id == null || request.PreviewId != _id || DateTime.UtcNow >= _expires))
                throw new ArgumentException("Missing or expired preview. Preview the batch again.");
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new List<string>();
            int before = modelCount();
            var snapshot = new List<string> { document, operation, before.ToString() };
            if (stop()) throw new OperationCanceledException();
            var identities = new HashSet<string>();
            if (!string.IsNullOrWhiteSpace(document) && Path.IsPathRooted(document))
            {
                var active = inspect(document);
                snapshot[0] = document + "\0" + active;
                if (active != null) identities.Add(active.Split('/')[0]);
            }
            foreach (var value in request.Paths)
            {
                if (stop()) throw new OperationCanceledException();
                if (!IsAbsoluteFile(value)) throw new ArgumentException("Each input must be an absolute file path.");
                var path = Path.GetFullPath(value);
                if (string.Equals(path, document, StringComparison.OrdinalIgnoreCase) || !paths.Add(path))
                    throw new ArgumentException("Cannot import the active file or a repeated path.");
                var version = inspect(path);
                if (string.IsNullOrEmpty(version))
                    throw new ArgumentException("File is missing or inaccessible: " + path);
                if (!identities.Add(version.Split('/')[0]))
                    throw new ArgumentException("Cannot import aliases of the active file or repeated files.");
                files.Add(path);
                snapshot.Add(path);
                snapshot.Add(version);
            }

            if (stop()) throw new OperationCanceledException();
            var response = new ModelFilesResponse
            {
                Operation = operation, Paths = files.ToArray(), DocumentPath = document,
                ModelCountBefore = before, ModelCountAfter = before, Status = "preview"
            };
            if (!request.Apply)
            {
                _snapshot = snapshot.ToArray();
                _expires = DateTime.UtcNow.AddMinutes(5);
                response.PreviewId = _id = Guid.NewGuid().ToString("N");
                return response;
            }

            for (int i = 0; i < files.Count; i++)
            {
                if (stop()) throw new OperationCanceledException();
                if (inspect(files[i]) != snapshot[4 + i * 2])
                    throw new ArgumentException("An input changed during validation.");
            }
            if (_id == null || request.PreviewId != _id || DateTime.UtcNow >= _expires || !_snapshot.SequenceEqual(snapshot))
                throw new ArgumentException("Preview missing, consumed, expired or stale. Preview the batch again.");
            if (stop()) throw new OperationCanceledException();
            Invalidate();
            try
            {
                bool ok = operation == "append" ? append(response.Paths) : merge(response.Paths);
                response.Status = ok ? "completed" : "uncertain";
            }
            catch (Exception)
            {
                response.Status = "uncertain";
            }
            finally
            {
                try { invalidate(); }
                catch (Exception) { response.Status = "uncertain"; }
            }
            try { response.ModelCountAfter = modelCount(); }
            catch (Exception)
            {
                response.Status = "uncertain";
                response.ModelCountAfter = null;
            }
            if (response.Status == "uncertain")
                response.Warning = "The batch may have partially changed the document. Inspect loaded models before retrying.";
            return response;
        }

        private static bool IsAbsoluteFile(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value != value.Trim() || value.Length < 3 || value.Length > 32767)
                return false;
            if (Path.DirectorySeparatorChar == '/')
                return value.StartsWith("/", StringComparison.Ordinal);
            var path = value.Replace('/', '\\');
            return char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\' && path.IndexOf(':', 2) < 0;
        }
    }
}
