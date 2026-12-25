using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using NavisHelper.Agent.Contracts;
using Newtonsoft.Json;

namespace NavisHelper.Agent.Services
{
    // Only stored objects enter this reader; it has no document, active view, or model access.
    internal static class SavedViewpointAuditReader
    {
        internal static ListSavedViewpointsResponse Page(IList<SavedViewpointItemInfo> rows,
            ListSavedViewpointsRequest request, Func<int, SavedViewpointAuditInfo> readAudit,
            Func<int, SavedViewpointCommentsInfo> readComments = null)
        {
            ValidateCommentFilters(request);
            var audit = request.IncludeAudit == true;
            var filtered = request.CommentContains != null || request.CommentId != null;
            var includeComments = filtered || request.IncludeComments == true;
            if (includeComments && readComments == null) throw new InvalidOperationException("Stored comment reader is unavailable.");
            var offset = Math.Max(0, request.Offset.GetValueOrDefault());
            var limit = Math.Max(1, Math.Min(audit || includeComments ? 100 : 1000, request.Limit.GetValueOrDefault(200)));
            var indices = new List<int>();
            var comments = new Dictionary<int, SavedViewpointCommentsInfo>();
            if (filtered)
            {
                for (var i = 0; i < rows.Count; i++)
                {
                    var review = readComments(i);
                    if (review.MatchedCount == 0) continue;
                    if (indices.Count >= offset && indices.Count - offset < limit) comments.Add(i, review);
                    indices.Add(i);
                }
            }
            var count = filtered ? indices.Count : rows.Count;
            var items = new List<SavedViewpointItemInfo>();
            var bytes = 0;
            for (var i = offset; i < count && items.Count < limit; i++)
            {
                var index = filtered ? indices[i] : i;
                var row = rows[index];
                row.Audit = audit && row.Type == "SavedViewpoint" ? readAudit(index) : null;
                row.Comments = includeComments ? (filtered ? comments[index] : readComments(index)) : null;
                if (request.IncludeItemIds == false) row.ItemId = null;
                // Leave headroom below the 4 MiB pipe frame, including JSON escaping overhead.
                var size = Encoding.UTF8.GetByteCount(JsonConvert.SerializeObject(row));
                if (bytes + size > 512 * 1024)
                {
                    if (items.Count == 0) throw new InvalidOperationException("Saved viewpoint row exceeds response size limit.");
                    break;
                }
                bytes += size;
                items.Add(row);
            }
            var next = Math.Min(offset, count) + items.Count;
            return new ListSavedViewpointsResponse
            {
                TotalItemCount = rows.Count, ReturnedItemCount = items.Count, Items = items,
                MatchedItemCount = filtered ? (int?)indices.Count : null,
                Truncated = next < count,
                Offset = audit || includeComments || request.Offset.HasValue ? (int?)offset : null,
                NextOffset = next < count ? (int?)next : null,
            };
        }

        internal static void ValidateCommentFilters(ListSavedViewpointsRequest request)
        {
            if (request.CommentContains != null &&
                (string.IsNullOrWhiteSpace(request.CommentContains) || request.CommentContains.Length > 256))
                throw new ArgumentException("commentContains must contain 1..256 nonblank characters.");
            if (request.CommentId != null &&
                (!ulong.TryParse(request.CommentId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
                 id.ToString(CultureInfo.InvariantCulture) != request.CommentId))
                throw new ArgumentException("commentId must be a canonical unsigned decimal SDK Comment.Id (UInt64).");
        }

        internal static SavedViewpointCommentsInfo ReadComments(object saved, ListSavedViewpointsRequest request)
        {
            var result = new SavedViewpointCommentsInfo();
            try
            {
                var stored = CommentField(saved, "Comments") as IEnumerable;
                if (stored == null) throw new InvalidOperationException("Stored comment collection is unavailable.");
                foreach (var comment in stored)
                {
                    if (comment == null) throw new InvalidOperationException("Stored comment is unavailable.");
                    var body = (string)CommentField(comment, "Body") ?? string.Empty;
                    if (body.StartsWith(ClashIgnoreRulePayloadRules.PayloadPrefix, StringComparison.OrdinalIgnoreCase) ||
                        body.StartsWith("[NavisHelper Ignore] ", StringComparison.OrdinalIgnoreCase)) continue;
                    result.TotalCount++;
                    var id = Convert.ToUInt64(CommentField(comment, "Id") ??
                        throw new InvalidOperationException("Stored comment ID is unavailable.")).ToString(CultureInfo.InvariantCulture);
                    var match = request.CommentContains == null ? 0 : body.IndexOf(request.CommentContains, StringComparison.OrdinalIgnoreCase);
                    if (match < 0 || (request.CommentId != null && request.CommentId != id)) continue;
                    result.MatchedCount++;
                    var author = CommentField(comment, "Author");
                    var display = author?.GetType().GetProperty("DisplayName");
                    var authorText = author as string ?? (display?.GetValue(author, null) as string) ?? author?.ToString() ?? string.Empty;
                    var status = CommentField(comment, "Status")?.ToString() ?? string.Empty;
                    if (result.Items.Count == 20) { result.Truncated = true; continue; }
                    var start = Math.Max(0, match - 100);
                    if (start > 0 && char.IsLowSurrogate(body[start])) start++;
                    var excerpt = Bound(body, 1000, start);
                    var truncated = start > 0 || body.Length > excerpt.Length || authorText.Length > 256 || status.Length > 128;
                    result.Items.Add(new SavedViewpointCommentInfo
                    {
                        Id = id, Author = Bound(authorText, 256), Status = Bound(status, 128), Body = excerpt, Truncated = truncated,
                    });
                    result.Truncated |= truncated;
                }
                result.ReturnedCount = result.Items.Count;
                return result;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Could not read stored saved viewpoint comments: " + ex.GetBaseException().Message, ex);
            }
        }

        private static string Bound(string text, int length, int start = 0)
        {
            if (text.Length - start <= length) return text.Substring(start);
            if (char.IsHighSurrogate(text[start + length - 1])) length--;
            return text.Substring(start, length);
        }

        private static object CommentField(object instance, string name)
        {
            var property = instance?.GetType().GetProperty(name);
            if (property == null) throw new InvalidOperationException("Stored comment member is unavailable: " + name);
            return property.GetValue(instance, null);
        }

        internal static SavedViewpointAuditInfo Read(object saved)
        {
            var camera = Get(saved, "Viewpoint");
            var position = Get(camera, "Position");
            var clipping = Get(camera, "ClipPlanes");
            using (camera as IDisposable)
            using (position as IDisposable)
            using (clipping as IDisposable)
                return ReadStoredFields(saved, camera, position, clipping);
        }

        private static SavedViewpointAuditInfo ReadStoredFields(object saved, object camera, object position, object clipping)
        {
            var x = Number(Get(position, "X"));
            var y = Number(Get(position, "Y"));
            var z = Number(Get(position, "Z"));
            var result = new SavedViewpointAuditInfo
            {
                Position = x.HasValue && y.HasValue && z.HasValue ? new Point3Info { X = x.Value, Y = y.Value, Z = z.Value } : null,
                Projection = Get(camera, "Projection")?.ToString(), HeightField = Number(Get(camera, "HeightField")),
                ClippingEnabled = Get(clipping, "Enabled") as bool?, ClippingMode = Get(clipping, "Mode")?.ToString(),
            };
            // Some SDKs do not expose stored redlines at all. Never probe the active view instead.
            var stored = Get(saved, "Redlines");
            if (stored != null && !(stored is string))
                using (stored as IDisposable) ReadList(stored, result);
            return result;
        }

        // Manage 2026 exposes an interop list, not a JSON string. Never activate the view.
        private static void ReadList(object stored, SavedViewpointAuditInfo result)
        {
            try
            {
                var count = Convert.ToInt32(stored.GetType().GetMethod("Size", Type.EmptyTypes).Invoke(stored, null));
                if (count < 0 || count > 10000) return;
                var at = stored.GetType().GetMethod("ItemAt");
                var lines = new List<double[]>();
                int arrows = 0, rectangles = 0, other = 0;
                for (int i = 0; i < count; i++)
                {
                    var item = at.Invoke(stored, new[] { Convert.ChangeType(i, at.GetParameters()[0].ParameterType) });
                    if (item == null) return;
                    using (item as IDisposable)
                    {
                        var type = item.GetType().GetMethod("GetRedlineType")?.Invoke(item, null)?.ToString() ?? item.GetType().Name;
                        if (type.EndsWith("Line", StringComparison.OrdinalIgnoreCase))
                        {
                            var start = item.GetType().GetMethod("GetStart")?.Invoke(item, null);
                            var end = item.GetType().GetMethod("GetEnd")?.Invoke(item, null);
                            using (start as IDisposable)
                            using (end as IDisposable)
                                lines.Add(new[] { (double)Get(start, "X"), (double)Get(start, "Y"), (double)Get(end, "X"), (double)Get(end, "Y") });
                            continue;
                        }
                        CountLines(lines, ref arrows, ref rectangles, ref other);
                        if (type.EndsWith("Arrow", StringComparison.OrdinalIgnoreCase)) arrows++;
                        else if (type.EndsWith("Rectangle", StringComparison.OrdinalIgnoreCase)) rectangles++;
                        else other++;
                    }
                }
                CountLines(lines, ref arrows, ref rectangles, ref other);
                result.MarkupStatus = "available";
                result.ArrowCount = arrows;
                result.RectangleCount = rectangles;
                result.OtherMarkupCount = other;
            }
            catch (Exception) { return; } // Optional SDK members differ between versions. Leave all counts unknown.
        }

        // Recognize only the ordered geometry emitted by MarkupRedlineJsonBuilder.
        internal static void CountLines(List<double[]> lines, ref int arrows, ref int rectangles, ref int other)
        {
            bool Matches(int i, double x, double y, double u, double v) => i < lines.Count &&
                Math.Abs(lines[i][0] - x) < 1e-8 && Math.Abs(lines[i][1] - y) < 1e-8 &&
                Math.Abs(lines[i][2] - u) < 1e-8 && Math.Abs(lines[i][3] - v) < 1e-8;
            for (int i = 0; i < lines.Count; i++)
            {
                var s = lines[i];
                if (i + 3 < lines.Count && s[1] == s[3] && s[0] != s[2])
                {
                    var y = lines[i + 1][3];
                    if (y != s[1] && Matches(i + 1, s[2], s[1], s[2], y) &&
                        Matches(i + 2, s[2], y, s[0], y) && Matches(i + 3, s[0], y, s[0], s[1]))
                    {
                        rectangles++;
                        i += 3;
                        continue;
                    }
                }
                var arrow = ArrowLineGeometryHelper.Build(s[0], s[1], s[2], s[3]);
                if (arrow.Count == 3 && Matches(i + 1, s[2], s[3], arrow[1].EndX, arrow[1].EndY) &&
                    Matches(i + 2, s[2], s[3], arrow[2].EndX, arrow[2].EndY))
                {
                    arrows++;
                    i += 2;
                }
                else other++;
            }
            lines.Clear();
        }

        private static object Get(object instance, string name)
        {
            try { return instance?.GetType().GetProperty(name)?.GetValue(instance, null); }
            catch { return null; }
        }

        private static double? Number(object value)
        {
            var number = value as double?;
            return number.HasValue && !double.IsNaN(number.Value) && !double.IsInfinity(number.Value) ? number : null;
        }
    }
}
