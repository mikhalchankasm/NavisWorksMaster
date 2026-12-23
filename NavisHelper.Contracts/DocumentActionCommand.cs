using System;
using System.IO;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class DocumentActionRequest
    {
        public string Operation { get; set; }
        public string Path { get; set; }
        public string PreviewId { get; set; }
        public bool Apply { get; set; }
    }

    public sealed class DocumentActionResponse
    {
        public string Operation { get; set; }
        public string DocumentBefore { get; set; }
        public string Path { get; set; }
        public string HistoryEntry { get; set; }
        public string PreviewId { get; set; }
        public string Status { get; set; }
        public string Warning { get; set; }
    }

    public sealed class DocumentActionCommand
    {
        private string _id;
        private string[] _snapshot;
        private DateTime _expires;

        public void Invalidate() => _id = null;

        public DocumentActionResponse Run(DocumentActionRequest request, string document, bool modified, string undo, string redo,
            Func<bool> stop, Func<bool> tryUndo, Func<bool> tryRedo, Action clear, Func<string, bool> open, Action invalidate)
        {
            var op = request?.Operation?.Trim().ToLowerInvariant();
            if (op != "undo" && op != "redo" && op != "new" && op != "open")
                throw new ArgumentException("Choose undo, redo, new or open.");
            if (!request.Apply && !string.IsNullOrEmpty(request.PreviewId))
                throw new ArgumentException("Supply previewId only for apply.");
            var id = _id;
            if (request.Apply)
            {
                if (id == null || request.PreviewId != id)
                    throw new ArgumentException("Provide the latest previewId.");
                Invalidate();
            }
            if (stop()) throw new OperationCanceledException();
            if (modified && (op == "new" || op == "open"))
                throw new ArgumentException("Unsaved work. Save the document before replacing it.");
            var entry = op == "undo" ? undo : op == "redo" ? redo : null;
            if ((op == "undo" || op == "redo") && string.IsNullOrWhiteSpace(entry))
                throw new ArgumentException("No available history entry for " + op + ".");

            var path = request.Path ?? "";
            var version = "";
            if (op == "open")
            {
                if (string.IsNullOrWhiteSpace(path) || path != path.Trim() || path.Length < 3 || path.Length > 32767 ||
                    (Path.DirectorySeparatorChar != '/' && (!char.IsLetter(path[0]) || path[1] != ':' ||
                        path[2] != '\\' || path.IndexOf(':', 2) >= 0)) ||
                    !Path.IsPathRooted(path) || !string.Equals(Path.GetFullPath(path), path, StringComparison.Ordinal))
                    throw new ArgumentException("Provide a normalized absolute model path on a drive.");
                var file = new FileInfo(path);
                if (!file.Exists) throw new ArgumentException("Input file missing or inaccessible.");
                version = file.Length + "/" + file.LastWriteTimeUtc.Ticks;
            }
            else if (path.Length != 0) throw new ArgumentException("Only open accepts a path.");

            var snapshot = new[] { document, modified.ToString(), undo, redo, op, path, version };
            var result = new DocumentActionResponse
            {
                DocumentBefore = document, Operation = op, HistoryEntry = entry, Path = path, Status = "preview"
            };
            if (stop()) throw new OperationCanceledException();
            if (!request.Apply)
            {
                _snapshot = snapshot;
                _expires = DateTime.UtcNow.AddMinutes(2);
                result.PreviewId = _id = Guid.NewGuid().ToString("N");
                return result;
            }
            if (DateTime.UtcNow >= _expires || !_snapshot.SequenceEqual(snapshot))
                throw new ArgumentException("Preview missing, consumed, expired or stale. Preview the action again.");
            try
            {
                bool ok;
                switch (op)
                {
                    case "undo": ok = tryUndo(); break;
                    case "redo": ok = tryRedo(); break;
                    case "new": clear(); ok = true; break;
                    default: ok = open(path); break;
                }
                result.Status = ok ? "completed" : "uncertain";
            }
            catch (Exception) { result.Status = "uncertain"; }
            finally
            {
                try { invalidate(); }
                catch (Exception) { result.Status = "uncertain"; }
            }
            if (result.Status == "uncertain")
                result.Warning = "Inspect the active document and history before taking further action. Do not retry automatically.";
            return result;
        }
    }
}
