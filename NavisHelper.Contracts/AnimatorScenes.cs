using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace NavisHelper.Agent.Contracts
{
    public sealed class AnimatorScenesRequest
    {
        public int Offset { get; set; }
        public int Limit { get; set; } = 50;
    }

    public sealed class AnimatorScenesResponse
    {
        public string Status { get; set; }
        public string Message { get; set; }
        public int Total { get; set; }
        public int? NextOffset { get; set; }
        public bool HasMore { get; set; }
        public List<AnimatorSceneRow> Scenes { get; set; } = new List<AnimatorSceneRow>();
    }

    public sealed class AnimatorSceneRow
    {
        public int Index { get; set; }
        public string SceneId { get; set; }
        public string Name { get; set; }
        public string Kind { get; set; }
        public int SelectionCount { get; set; }
        public int CameraCount { get; set; }
        public int SectionCount { get; set; }
        public int UnknownCount { get; set; }
        public string Warning { get; set; }
    }

    public static class AnimatorSceneClassifier
    {
        public static string Classify(int selectionCount, int cameraCount, int sectionCount, int unknownCount)
        {
            if (selectionCount < 0) throw new ArgumentOutOfRangeException(nameof(selectionCount));
            if (cameraCount < 0) throw new ArgumentOutOfRangeException(nameof(cameraCount));
            if (sectionCount < 0) throw new ArgumentOutOfRangeException(nameof(sectionCount));
            if (unknownCount < 0) throw new ArgumentOutOfRangeException(nameof(unknownCount));
            if (unknownCount > 0) return "unknown";
            var kinds = (selectionCount > 0 ? 1 : 0) + (cameraCount > 0 ? 1 : 0) + (sectionCount > 0 ? 1 : 0);
            return kinds > 1 ? "mixed" : selectionCount > 0 ? "object" : cameraCount > 0 ? "camera" : sectionCount > 0 ? "section" : "unknown";
        }
    }

    public static class AnimatorSceneSnapshot
    {
        // Equality must identify the SDK saved item, never its display name or managed wrapper address.
        public static List<AnimatorSceneRow> Read<T>(IList<T> items, IList<T>[] tracks, List<AnimatorSceneRow> rows,
            Func<T, T> parent, Func<T, IEnumerable<T>> children, Func<T, bool> isFolder) where T : class
        {
            if (items.Count > 1000 || rows.Count != items.Count || tracks.Length != 3) throw new InvalidDataException();
            var scenes = new Dictionary<T, AnimatorSceneRow>();
            var known = new HashSet<T>();
            var budget = 20000;
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i] == null || scenes.ContainsKey(items[i])) throw new InvalidDataException();
                scenes.Add(items[i], rows[i]);
            }
            for (var kind = 0; kind < tracks.Length; kind++)
            {
                if (tracks[kind].Count > 10000) throw new InvalidDataException();
                foreach (var track in tracks[kind])
                {
                    Step(ref budget);
                    if (track == null || !known.Add(track)) throw new InvalidDataException();
                    var item = parent(track);
                    var owned = false;
                    for (var depth = 0; item != null; depth++, item = parent(item))
                    {
                        Step(ref budget);
                        if (depth == 128) throw new InvalidDataException();
                        AnimatorSceneRow owner;
                        if (!scenes.TryGetValue(item, out owner)) continue;
                        owned = true;
                        if (kind == 0) owner.SelectionCount++;
                        else if (kind == 1) owner.CameraCount++;
                        else owner.SectionCount++;
                        break;
                    }
                    if (!owned) throw new InvalidDataException();
                }
            }
            foreach (var scene in scenes)
            {
                var pending = new Stack<T>();
                pending.Push(scene.Key);
                while (pending.Count > 0)
                {
                    Step(ref budget);
                    var item = pending.Pop();
                    var root = EqualityComparer<T>.Default.Equals(item, scene.Key);
                    if (!root && (scenes.ContainsKey(item) || known.Contains(item))) continue;
                    var descendants = children(item);
                    if (descendants == null) { scene.Value.UnknownCount++; continue; }
                    if (!root && !isFolder(item)) scene.Value.UnknownCount++;
                    foreach (var child in descendants) { Step(ref budget); pending.Push(child); }
                }
            }
            return rows;
        }
        private static void Step(ref int budget)
        {
            AnimatorSceneQuery.CheckDeadline();
            if (--budget < 0) throw new InvalidDataException();
        }
    }

    public static class AnimatorSceneQuery
    {
        public static void Validate(AnimatorScenesRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.Offset < 0 || request.Limit < 1 || request.Limit > 100) throw new ArgumentOutOfRangeException(nameof(request));
        }

        // Publish only a complete snapshot. Offsets and identities are document-local, not durable handles.
        public static AnimatorScenesResponse List(AnimatorScenesRequest request, Func<List<AnimatorSceneRow>> read)
        {
            Validate(request);
            try
            {
                var rows = read();
                CheckDeadline();
                if (rows == null || rows.Count > 1000) throw new InvalidDataException();
                for (var i = 0; i < rows.Count; i++)
                {
                    CheckDeadline();
                    var row = rows[i];
                    if (row == null || string.IsNullOrEmpty(row.SceneId) || row.SceneId.Length > 128) throw new InvalidDataException();
                    row.Index = i;
                    row.Kind = AnimatorSceneClassifier.Classify(row.SelectionCount, row.CameraCount, row.SectionCount, row.UnknownCount);
                    row.Warning = row.Kind == "unknown" ? "Scene contains unclassified or no verified tracks." : null;
                    if (row.Name?.Length > 512) row.Warning = "Scene name shortened; inspect track counts.";
                    if (row.Name?.Length > 512) row.Name = row.Name.Substring(0, char.IsHighSurrogate(row.Name[511]) ? 511 : 512);
                }
                var start = Math.Min(request.Offset, rows.Count);
                var end = start + Math.Min(request.Limit, rows.Count - start);
                return new AnimatorScenesResponse { Status = rows.Count == 0 ? "empty" : "ok", Total = rows.Count,
                    Scenes = rows.GetRange(start, end - start), HasMore = end < rows.Count, NextOffset = end < rows.Count ? (int?)end : null };
            }
            catch (Exception ex) when (ex is ArgumentException || ex is MissingMemberException || ex is InvalidOperationException || ex is NotSupportedException || ex is InvalidDataException
                || ex is ExternalException || ex is TypeLoadException || ex is TypeInitializationException || ex is DllNotFoundException
                || ex is EntryPointNotFoundException || ex is BadImageFormatException || ex is FileNotFoundException || ex is FileLoadException)
            {
                CheckDeadline();
                return new AnimatorScenesResponse { Status = "unavailable", Message = "Animator scenes could not be read completely: " + ex.GetType().Name };
            }
        }

        public static void CheckDeadline()
        {
            if (HostRequestDeadline.Current?.ShouldStop == true) throw new OperationCanceledException();
        }
    }
}
