using System;
using System.Collections.Generic;
using System.Text;
using NavisHelper.Agent.Contracts;
using NavisHelper.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace NavisHelper.Agent.Services
{
    // Only stored objects enter this reader; it has no document, active view, or model access.
    internal static class SavedViewpointAuditReader
    {
        internal static ListSavedViewpointsResponse Page(IList<SavedViewpointItemInfo> rows,
            ListSavedViewpointsRequest request, Func<int, SavedViewpointAuditInfo> readAudit)
        {
            var audit = request.IncludeAudit == true;
            var offset = Math.Max(0, request.Offset.GetValueOrDefault());
            var limit = Math.Max(1, Math.Min(audit ? 100 : 1000, request.Limit.GetValueOrDefault(200)));
            var items = new List<SavedViewpointItemInfo>();
            var bytes = 0;
            for (var i = offset; i < rows.Count && items.Count < limit; i++)
            {
                var row = rows[i];
                row.Audit = audit && row.Type == "SavedViewpoint" ? readAudit(i) : null;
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
            var next = Math.Min(offset, rows.Count) + items.Count;
            return new ListSavedViewpointsResponse
            {
                TotalItemCount = rows.Count, ReturnedItemCount = items.Count, Items = items,
                Truncated = next < rows.Count,
                Offset = audit || request.Offset.HasValue ? (int?)offset : null,
                NextOffset = next < rows.Count ? (int?)next : null,
            };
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
            var json = Get(saved, "Redlines") as string;
            if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json) > 512 * 1024) return result;
            try
            {
                var values = RedlineCollectionJsonParser.Parse(json, audit: true)["Values"] as JArray;
                var arrows = 0;
                var rectangles = 0;
                var other = 0;
                foreach (var value in values)
                {
                    var type = (value as JObject)?["Type"];
                    if (type == null || type.Type != JTokenType.String) return result;
                    if ((string)type == "RedlineArrow") arrows++;
                    else if ((string)type == "RedlineRectangle") rectangles++;
                    else other++;
                }
                result.MarkupStatus = "available";
                result.ArrowCount = arrows; result.RectangleCount = rectangles; result.OtherMarkupCount = other;
            }
            catch (JsonException) { }
            catch (ArgumentException) { }
            return result;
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
